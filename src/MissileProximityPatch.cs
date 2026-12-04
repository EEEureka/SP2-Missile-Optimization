using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using Assets.Scripts.Craft.Parts.Modifiers.Weapons;
using Assets.Scripts.Flight.Combat;
using Assets.Scripts.Flight;
using Assets.Scripts.Flight.WorldObjects.Combat.Targets;
using HarmonyLib;
using UnityEngine;

namespace SP2MissileOptimization
{
    [HarmonyPatch]
    internal static class MissileProximityPatch
    {
        private sealed class Sample
        {
            internal Target Target;
            internal Vector3 Relative, ExplosionPosition;
            internal float Age, SpeedBound;
            internal bool Initialized, PendingExplosion;
            internal bool LocalMissileIntercept;
        }
        private static readonly ConditionalWeakTable<MissileScript, Sample> Samples = new ConditionalWeakTable<MissileScript, Sample>();
        private static readonly AccessTools.FieldRef<MissileScript, Transform> CenterOfThrust =
            AccessTools.FieldRefAccess<MissileScript, Transform>("_centerOfThrust");
        private static readonly Func<MissileScript, float> LaunchAge = AccessTools.MethodDelegate<Func<MissileScript, float>>(
            AccessTools.PropertyGetter(typeof(MissileScript), "TimeSinceLaunch"));

        private static bool Enabled => Plugin.MissileGuidance != null &&
            Plugin.MissileGuidance.Value == MissileGuidanceMode.ProportionalNavigation;

        [HarmonyPostfix]
        [HarmonyPatch(typeof(MissileScript), "CheckProximityDetonation")]
        private static void CheckProximityPostfix(MissileScript __instance, ref bool __result)
        {
            if (!Enabled || !__instance.Fired || __instance.Detonated || !__instance.IsLocked ||
                __instance.Modifier.Seeker == SeekerType.Unguided || __instance.PartScript?.Aircraft == null ||
                __instance.PartScript.Aircraft.RemoteAircraft)
            { Samples.Remove(__instance); return; }
            Target target = __instance.CurrentTarget?.Target;
            Rigidbody body = __instance.PartScript.Body?.RigidBody?.PhysxRigidBody;
            Vector3 position, forward;
            if (target == null || target.IsDead || !MissilePhysicsPose.TryGet(body, CenterOfThrust(__instance), out position, out forward))
            { Samples.Remove(__instance); return; }
            Vector3 relative = target.Position - position;
            float age = LaunchAge(__instance);
            float speedBound = body.linearVelocity.magnitude + target.Velocity.magnitude;
            if (!MissileGuidanceMath.IsFinite(relative) || !MissileGuidanceMath.IsFinite(age) || !MissileGuidanceMath.IsFinite(speedBound))
            { Samples.Remove(__instance); return; }

            Sample sample = Samples.GetValue(__instance, key => new Sample());
            float elapsed = age - sample.Age;
            float stepTime = Time.deltaTime;
            bool consecutive = sample.Initialized && ReferenceEquals(sample.Target, target) && elapsed > 0 &&
                MissileGuidanceMath.IsFinite(stepTime) && stepTime > 0 && elapsed <= Math.Min(0.25f, stepTime * 1.5f + 0.0001f);
            Vector3 closest;
            // Reject reacquisition gaps and implausible teleports, rather than
            // treating arbitrary target jumps as genuine collision paths.
            float maxTravel = (speedBound + sample.SpeedBound) * 0.75f * Math.Max(0, elapsed) + 5f;
            var incoming = (target as EnemyWeaponMissileTarget)?.Missile;
            bool localMissile = incoming != null && incoming.Fired && !incoming.Detonated &&
                incoming.PartScript?.Aircraft != null && !incoming.PartScript.Aircraft.RemoteAircraft;
            bool nativeHit = __result;
            bool correctNativeHit = nativeHit && localMissile && MissileInterceptExplosion.CanDispatchLocally(FlightSceneScript.Instance);
            if ((!nativeHit || correctNativeHit) && consecutive && (relative - sample.Relative).sqrMagnitude <= maxTravel * maxTravel &&
                MissileProximityMath.TryClosestPass(sample.Relative, relative, __instance.Modifier.ProximityDetonationRangeMin,
                    __instance.Modifier.ProximityDetonationRangeMax, out closest))
            {
                __result = true;
                sample.PendingExplosion = true;
                // Resolve the crossing in the target's current frame: retain the
                // closest relative offset despite the target moving during this
                // tick. Do not teleport either rigidbody or enlarge any radius.
                sample.ExplosionPosition = target.Position - closest;
            }
            else if (correctNativeHit &&
                MissileProximityMath.InRange(relative, __instance.Modifier.ProximityDetonationRangeMin, __instance.Modifier.ProximityDetonationRangeMax))
            {
                // An inner-radius hit can precede closest approach. Use the
                // current physical fuze point, including on the first sample.
                sample.PendingExplosion = true;
                sample.ExplosionPosition = position;
            }
            else sample.PendingExplosion = false;
            sample.LocalMissileIntercept = localMissile && sample.PendingExplosion;
            sample.Target = target;
            sample.Relative = relative;
            sample.Age = age;
            sample.SpeedBound = speedBound;
            sample.Initialized = true;
        }

        [HarmonyTranspiler]
        [HarmonyPatch(typeof(MissileScript), "OnExplode")]
        private static IEnumerable<CodeInstruction> ExplosionPositionTranspiler(IEnumerable<CodeInstruction> instructions)
        {
            var result = new List<CodeInstruction>();
            MethodInfo position = AccessTools.PropertyGetter(typeof(Transform), "position");
            MethodInfo resolve = AccessTools.Method(typeof(MissileProximityPatch), nameof(ResolveExplosionPosition));
            MethodInfo world = AccessTools.Method(typeof(FlightSceneScript), nameof(FlightSceneScript.CreateExplosion));
            MethodInfo dispatch = AccessTools.Method(typeof(MissileInterceptExplosion), nameof(MissileInterceptExplosion.Dispatch));
            int count = 0, worldCalls = 0;
            foreach (CodeInstruction instruction in instructions)
            {
                if (instruction.Calls(world))
                {
                    var instance = new CodeInstruction(OpCodes.Ldarg_0);
                    instance.MoveLabelsFrom(instruction);
                    result.Add(instance);
                    result.Add(new CodeInstruction(OpCodes.Call, dispatch));
                    worldCalls++;
                    continue;
                }
                result.Add(instruction);
                if (!instruction.Calls(position)) continue;
                result.Add(new CodeInstruction(OpCodes.Ldarg_0));
                result.Add(new CodeInstruction(OpCodes.Call, resolve));
                count++;
            }
            if (count != 2 || worldCalls != 1) throw new InvalidOperationException("Missile explosion call sites changed; continuous proximity cannot be safely installed.");
            return result;
        }

        private static Vector3 ResolveExplosionPosition(Vector3 original, MissileScript missile)
        {
            Sample sample;
            return Enabled && Samples.TryGetValue(missile, out sample) && sample.PendingExplosion &&
                ReferenceEquals(sample.Target, missile.CurrentTarget?.Target) && sample.Age == LaunchAge(missile)
                ? sample.ExplosionPosition : original;
        }

        internal static bool IsLocalIntercept(MissileScript missile)
        {
            Sample sample;
            return Enabled && Samples.TryGetValue(missile, out sample) && sample.LocalMissileIntercept &&
                ReferenceEquals(sample.Target, missile.CurrentTarget?.Target) && sample.Age == LaunchAge(missile);
        }

        [HarmonyPostfix]
        [HarmonyPatch(typeof(MissileScript), "OnExplode")]
        private static void ExplosionPostfix(MissileScript __instance) { Samples.Remove(__instance); }
    }
}
