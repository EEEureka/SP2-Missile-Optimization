using System.Collections.Generic;
using System.Reflection;
using Assets.Scripts.Craft;
using Assets.Scripts.Craft.Parts;
using Assets.Scripts.Craft.Parts.Modifiers.Weapons;
using Assets.Scripts.Flight.Combat;
using HarmonyLib;
using UnityEngine;

namespace SP2MissileOptimization
{
    [HarmonyPatch(typeof(BodyScript), nameof(BodyScript.HandleExplosiveBlast))]
    internal static class FiredMissileExplosionDamagePatch
    {
        private static void Prefix(
            List<PartScript> parts,
            float blastForce,
            float blastRadius,
            float criticalBlastRadius,
            Vector3 blastOrigin,
            AircraftScript owner)
        {
            if (parts == null || parts.Count == 0)
            {
                return;
            }

            int? attackerPlayerId = null;
            if (owner != null && owner.NetworkAircraft != null)
            {
                attackerPlayerId = owner.NetworkAircraft.PlayerId;
            }

            float falloffRadius = blastRadius - criticalBlastRadius;
            HashSet<IWeapon> handled = null;
            for (int i = 0; i < parts.Count; i++)
            {
                PartScript part = parts[i];
                if (part == null) continue;
                var missile = part.GetModifier<MissileScript>();
                IWeapon weapon;
                if (missile != null)
                {
                    if (!missile.Fired || missile.Detonated) continue;
                    weapon = missile;
                }
                else
                {
                    var bomb = part.GetModifier<BombScript>();
                    if (bomb == null || !bomb.Fired || !bomb.Launched || bomb.IsDestroyed || bomb.Detonated ||
                        part.Aircraft == null || part.Aircraft.RemoteAircraft) continue;
                    weapon = bomb;
                }

                if (handled == null) handled = new HashSet<IWeapon>();
                if (handled.Add(weapon))
                    ApplyToReleasedPart(part, weapon, blastForce, falloffRadius, criticalBlastRadius, blastOrigin, attackerPlayerId);
            }
        }

        private static void ApplyToReleasedPart(
            PartScript part,
            IWeapon weapon,
            float blastForce,
            float falloffRadius,
            float criticalBlastRadius,
            Vector3 blastOrigin,
            int? attackerPlayerId)
        {
            Vector3 offset = part.transform.position - blastOrigin;
            float distance = offset.magnitude;
            Vector3 direction = distance > 0.001f ? offset / distance : Vector3.up;
            float appliedForce = blastForce;
            if (falloffRadius > 0f && distance > criticalBlastRadius)
            {
                appliedForce *= 1f - (distance - criticalBlastRadius) / falloffRadius;
            }

            if (appliedForce <= 0f)
            {
                return;
            }

            MissileRelayHooks.NoteVanillaHit(weapon);
            ApplyBlastForce(part, weapon, appliedForce, direction, attackerPlayerId);
        }

        internal static void ApplyBlastForce(PartScript part, IWeapon weapon, float appliedForce,
            Vector3 direction, int? attackerPlayerId)
        {
            if (part.Body != null && part.Body.RigidBody != null)
            {
                part.Body.RigidBody.AddForceAtPosition(appliedForce * direction, part.transform.position, ForceMode.Impulse);
            }

            // A released bomb belongs to the aircraft for networking only. Calling
            // PartScript.OnDamaged would also credit the hit to the parent aircraft.
            if (weapon is BombScript bomb)
            {
                bomb.OnDamaged(appliedForce, part.transform.position, direction);
                return;
            }
            var missile = (MissileScript)weapon;
            missile.OnExplosiveForceApplied(appliedForce, direction);
            if (!missile.Detonated)
            {
                part.OnDamaged(attackerPlayerId, appliedForce, part.transform.position, direction);
            }
        }
    }

    [HarmonyPatch]
    internal static class FiredMissileExplosiveForcePatch
    {
        private static MethodBase TargetMethod()
        {
            return AccessTools.Method(typeof(ExplosiveWeaponScriptBase<MissileData>), "OnExplosiveForceApplied");
        }

        private static bool Prefix(ExplosiveWeaponScriptBase<MissileData> __instance, float force)
        {
            if (__instance != null && !__instance.Detonated && force >= __instance.Modifier.DetonationExplosiveForce)
            {
                __instance.Detonate(Vector3.up, null);
            }

            return false;
        }
    }
}
