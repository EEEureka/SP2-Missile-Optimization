using System.Collections.Generic;
using System.Reflection;
using Assets.Scripts.Craft;
using Assets.Scripts.Craft.Parts;
using Assets.Scripts.Craft.Parts.Modifiers.Weapons;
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
            HashSet<MissileScript> handledMissiles = null;
            for (int i = 0; i < parts.Count; i++)
            {
                PartScript part = parts[i];
                MissileScript missile = part != null ? part.GetModifier<MissileScript>() : null;
                if (missile == null || !missile.Fired || missile.Detonated)
                {
                    continue;
                }

                if (handledMissiles == null)
                {
                    handledMissiles = new HashSet<MissileScript>();
                }
                else if (handledMissiles.Contains(missile))
                {
                    continue;
                }

                handledMissiles.Add(missile);
                ApplyBlastToFiredMissile(part, missile, blastForce, falloffRadius, criticalBlastRadius, blastOrigin, attackerPlayerId);
            }
        }

        private static void ApplyBlastToFiredMissile(
            PartScript part,
            MissileScript missile,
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

            MissileRelayHooks.NoteVanillaHit(missile);
            ApplyBlastForce(part, missile, appliedForce, direction, attackerPlayerId);
        }

        internal static void ApplyBlastForce(PartScript part, MissileScript missile, float appliedForce,
            Vector3 direction, int? attackerPlayerId)
        {
            if (part.Body != null && part.Body.RigidBody != null)
            {
                part.Body.RigidBody.AddForceAtPosition(appliedForce * direction, part.transform.position, ForceMode.Impulse);
            }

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
