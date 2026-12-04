using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using Assets.Scripts;
using Assets.Scripts.Craft.Parts.Modifiers.Weapons;
using Assets.Scripts.Flight;
using HarmonyLib;
using UnityEngine;

namespace SP2MissileOptimization
{
    [HarmonyPatch(typeof(MissileFlightPhysicsLegacy), nameof(MissileFlightPhysicsLegacy.UpdatePhysics))]
    internal static class MissileGuidancePatch
    {
        private static readonly AccessTools.FieldRef<MissileFlightPhysicsLegacy, MissileScript> Missile =
            AccessTools.FieldRefAccess<MissileFlightPhysicsLegacy, MissileScript>("_missile");
        private static readonly AccessTools.FieldRef<MissileFlightPhysicsLegacy, Transform> CenterOfThrust =
            AccessTools.FieldRefAccess<MissileFlightPhysicsLegacy, Transform>("_centerOfThrust");
        private static readonly AccessTools.FieldRef<MissileFlightPhysicsLegacy, bool> MaxSpeedReached =
            AccessTools.FieldRefAccess<MissileFlightPhysicsLegacy, bool>("_maxSpeedReached");
        private static readonly AccessTools.FieldRef<MissileScript, bool> Lofting =
            AccessTools.FieldRefAccess<MissileScript, bool>("_lofting");
        private static readonly AccessTools.FieldRef<MissileScript, float> LoftLaunchAsl =
            AccessTools.FieldRefAccess<MissileScript, float>("_loftingInitialLaunchAsl");
        private static readonly AccessTools.FieldRef<MissileScript, float> LoftInitialDistance =
            AccessTools.FieldRefAccess<MissileScript, float>("_loftingInitialTargetDistance");

        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var codes = new List<CodeInstruction>(instructions);
            MethodInfo angles = AccessTools.PropertyGetter(typeof(MissileScript.FrameStats), "AdjustedTargetAngles");
            MethodInfo rotateNose = AccessTools.Method(typeof(Quaternion), "RotateTowards",
                new[] { typeof(Quaternion), typeof(Quaternion), typeof(float) });
            MethodInfo rotateVelocity = AccessTools.Method(typeof(Vector3), "RotateTowards",
                new[] { typeof(Vector3), typeof(Vector3), typeof(float), typeof(float) });
            int start = -1, end = -1, matches = 0;
            Label destination = default(Label);
            for (int i = 0; i + 3 < codes.Count; i++)
            {
                if (codes[i].opcode != OpCodes.Ldarg_1 ||
                    (codes[i + 1].opcode != OpCodes.Brfalse && codes[i + 1].opcode != OpCodes.Brfalse_S) ||
                    codes[i + 2].opcode != OpCodes.Ldarg_3 || !codes[i + 3].Calls(angles)) continue;
                matches++;
                start = i + 2;
                destination = (Label)codes[i + 1].operand;
                for (int j = start; j < codes.Count; j++)
                    if (codes[j].labels.Contains(destination)) { end = j; break; }
            }
            int noseCalls = 0, velocityCalls = 0;
            if (matches == 1 && end > start)
                for (int i = start; i < end; i++)
                {
                    if (codes[i].Calls(rotateNose)) noseCalls++;
                    if (codes[i].Calls(rotateVelocity)) velocityCalls++;
                }
            if (matches != 1 || end <= start || noseCalls != 1 || velocityCalls != 1 || codes[start].blocks.Count != 0)
                throw new InvalidOperationException("Missile native locked-steering block changed; live PN switch cannot be safely installed.");

            // Enter only AFTER the native Fired/delay/locked gates. Resume BEFORE
            // native engine force and LimitVelocity, preserving all native state.
            var entry = new CodeInstruction(OpCodes.Ldarg_0);
            entry.labels.AddRange(codes[start].labels);
            codes[start].labels.Clear();
            codes.InsertRange(start, new[] {
                entry,
                new CodeInstruction(OpCodes.Ldarg_2),
                new CodeInstruction(OpCodes.Ldarg_S, (byte)5),
                new CodeInstruction(OpCodes.Call, AccessTools.Method(typeof(MissileGuidancePatch), nameof(TryApplyProportionalGuidance))),
                new CodeInstruction(OpCodes.Brtrue, destination)
            });
            return codes;
        }

        private static bool TryApplyProportionalGuidance(MissileFlightPhysicsLegacy physics, Rigidbody body, float deltaTime)
        {
            // Read the setting every tick: already airborne missiles switch on the
            // very next fixed update, with no new physics instance or timer reset.
            if (Plugin.MissileGuidance == null || Plugin.MissileGuidance.Value != MissileGuidanceMode.ProportionalNavigation)
                return false;
            MissileScript missile = Missile(physics);
            if (missile == null || body == null || missile.Modifier.Seeker == SeekerType.Unguided ||
                missile.PartScript == null || missile.PartScript.Aircraft == null || missile.PartScript.Aircraft.RemoteAircraft)
                return false;
            Transform thrust = CenterOfThrust(physics);
            var target = missile.CurrentTarget?.Target;
            if (thrust == null || target == null || target.IsDead) return false;
            if (!MissileGuidanceMath.IsFinite(deltaTime) || deltaTime <= 0f) return true;

            Vector3 velocity = body.linearVelocity;
            Vector3 targetPosition = target.Position;
            Vector3 missilePosition, thrustForward;
            if (!MissilePhysicsPose.TryGet(body, thrust, out missilePosition, out thrustForward)) return true;
            if (!MissileGuidanceMath.IsFinite(velocity) || !MissileGuidanceMath.IsFinite(targetPosition) ||
                !MissileGuidanceMath.IsFinite(target.Velocity)) return true;
            MissileData data = missile.Modifier;
            float speed = velocity.magnitude;
            var limits = MissileGuidanceMath.GetLimits(speed, data.MaxSpeed, data.MaxHeadingAngleAdjustmentRate,
                data.MaxVelocityAngleAdjustmentRate, data.MaxThrustVectoringRate, !missile.OutOfFuel);
            Vector3 gravity = body.useGravity ? Physics.gravity : Vector3.zero;
            Vector3 coastGravitySupport = missile.OutOfFuel ? -gravity : Vector3.zero;
            Vector3 bias = missile.OutOfFuel ? Vector3.zero : -gravity;
            bool lofting = Lofting(missile);
            if (lofting)
            {
                float seaLevel = GameWorld.Instance != null ? GameWorld.Instance.FloatingOriginSeaLevel.GetValueOrDefault() : 0f;
                bias += MissileGuidanceMath.LoftBias(missilePosition, targetPosition, velocity,
                    LoftInitialDistance(missile), LoftLaunchAsl(missile) + seaLevel, data.LoftPercentage);
            }
            Vector3 relativePosition = targetPosition - missilePosition;
            Vector3 desired = MissileGuidanceMath.DesiredDirection(velocity, relativePosition,
                target.Velocity, bias, deltaTime, limits, coastGravitySupport);
            if (desired.sqrMagnitude < 0.000001f || !MissileGuidanceMath.IsFinite(desired)) return true;
            if (!lofting && body.useGravity && !missile.OutOfFuel && body.mass > 0f &&
                speed < MissileGuidanceMath.LaunchCaptureEndSpeed && speed <= data.MaxSpeed && !MaxSpeedReached(physics))
            {
                float thrustAcceleration = data.MaxForwardThrustForce * 0.01f / body.mass;
                desired = MissileGuidanceMath.BlendPoweredLaunchDirection(desired, relativePosition, speed, gravity, thrustAcceleration);
            }

            Quaternion before = body.rotation;
            Vector3 localThrustForward = Quaternion.Inverse(before) * thrustForward;
            body.rotation = MissileGuidanceMath.TurnBody(before, thrustForward, desired,
                limits.HeadingDegreesPerSecond * (float)(Math.PI / 180.0) * deltaTime);
            // Track ACTUAL attainable nose direction, not the requested direction:
            // heading rate remains a real constraint instead of an animation.
            Vector3 attainableForward = body.rotation * localThrustForward;
            body.linearVelocity = MissileGuidanceMath.TurnVelocity(velocity, attainableForward,
                limits.VelocityRadiansPerSecond * deltaTime);
            return true;
        }
    }
}
