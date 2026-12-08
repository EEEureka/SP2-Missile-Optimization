using System;
using System.Runtime.InteropServices;
using Assets.Scripts.Craft.Parts;
using Assets.Scripts.Craft.Parts.Modifiers.Weapons;
using Assets.Scripts.Flight;
using Assets.Scripts.Flight.Combat.Bullets;
using HarmonyLib;
using UnityEngine;

namespace SP2MissileOptimization
{
    [HarmonyPatch(typeof(BulletPoolManager), "OnBulletHit")]
    internal static class DetachedWeaponBulletDamagePatch
    {
        private static readonly Action<PartScript, float> SetPartDamage =
            AccessTools.MethodDelegate<Action<PartScript, float>>(AccessTools.PropertySetter(typeof(PartScript), nameof(PartScript.PartDamage)));
        private static readonly float[] DamageLevels =
            (float[])AccessTools.Field(typeof(PartScript), "_partDamageLevelThresholds").GetValue(null);

        private static void Postfix(bool __result, in Bullet bullet, Collider collider, Vector3 hitPosition, Vector3 hitNormal)
        {
            if (!__result || bullet.RemoteId == 0 || bullet.BulletPool == IntPtr.Zero || collider == null ||
                FlightSceneScript.IsPeacefulMode) return;
            var pool = GCHandle.FromIntPtr(bullet.BulletPool).Target as BulletPool;
            if (pool != null) Apply(pool.BulletData, collider.GetComponentInParent<PartScript>(), hitPosition, hitNormal);
        }

        internal static void Apply(BulletData bullet, PartScript part, Vector3 hitPosition, Vector3 hitNormal)
        {
            if (bullet == null || !bullet.RemoteBullet || bullet.Owner == null || !bullet.Owner.RemoteAircraft ||
                part == null || part.ConnectedToMainCockpit || part.Aircraft == null || part.Aircraft.RemoteAircraft ||
                !part.gameObject.activeInHierarchy || !MissileRelayRules.Finite(bullet.Damage) || bullet.Damage <= 0f)
                return;

            // A detached weapon takes the hit without adding damage to its parent aircraft.
            var missile = part.GetModifier<MissileScript>();
            if (missile != null)
            {
                if (!missile.Launched || missile.Detonated) return;
                SetPartDamage(part, part.PartDamage + bullet.Damage);
                missile.OnDamaged(bullet.Damage, hitPosition, hitNormal);
                if (!missile.Detonated) AdvanceDamageLevels(part, bullet.Damage, hitPosition, hitNormal);
                return;
            }
            var bomb = part.GetModifier<BombScript>();
            if (bomb == null || !bomb.Launched || bomb.Detonated) return;
            SetPartDamage(part, part.PartDamage + bullet.Damage);
            bomb.OnDamaged(bullet.Damage, hitPosition, hitNormal);
            if (!bomb.Detonated) AdvanceDamageLevels(part, bullet.Damage, hitPosition, hitNormal);
        }

        private static void AdvanceDamageLevels(PartScript part, float damage, Vector3 position, Vector3 normal)
        {
            for (int i = (int)part.PartDamageLevel; i < DamageLevels.Length; i++)
            {
                float threshold = DamageLevels[i] * part.MaxHealth;
                if (part.PartDamage < threshold && !Mathf.Approximately(part.PartDamage, threshold)) break;
                part.OnDamageLevelIncreased((PartDamageLevel)(i + 1), damage, position, normal);
                if (!part.gameObject.activeInHierarchy) break;
            }
        }
    }
}
