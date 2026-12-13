using Assets.Scripts.Craft;
using Assets.Scripts.Craft.Parts;
using Assets.Scripts.Craft.Parts.Modifiers.Weapons;
using Assets.Scripts.Flight.WorldObjects.Combat.Targets;

namespace SP2MissileOptimization
{
    internal static class WeaponTargetValidity
    {
        // 登记表清理和自动模式读取的是同一个 SP2 目标。登记后只检查实体是否仍然存在。
        internal static bool IsLiveMissile(EnemyWeaponMissileTarget target)
        {
            var missile = target?.Missile;
            return missile != null && !missile.IsDestroyed && HasUsableBody(missile.PartScript) && !target.IsDead;
        }

        internal static bool IsValidTarget(BombScript bomb)
        {
            return bomb != null &&
                !bomb.IsDestroyed &&
                !bomb.Detonated &&
                HasUsableBody(bomb.PartScript) &&
                HasLeftMount(bomb.PartScript, bomb.Fired, bomb.Launched);
        }

        internal static bool HasUsableBody(PartScript part)
        {
            return part != null &&
                part.Body != null &&
                part.Body.RigidBody != null &&
                part.gameObject != null &&
                part.gameObject.activeInHierarchy;
        }

        private static bool HasLeftMount(PartScript part, bool fired, bool launched)
        {
            if (fired)
            {
                return true;
            }

            AircraftScript aircraft = part != null ? part.Aircraft : null;
            return launched && aircraft != null && aircraft.RemoteAircraft;
        }
    }
}
