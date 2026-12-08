using Assets.Scripts.Craft.Parts.Modifiers.Weapons.Seeker;
using Assets.Scripts.Flight;
using Assets.Scripts.Flight.Combat;
using Assets.Scripts.Flight.WorldObjects.Combat.Targets;
using HarmonyLib;

namespace SP2MissileOptimization
{
    [HarmonyPatch(typeof(MissileSeeker), nameof(MissileSeeker.AcquireTarget))]
    internal static class MissileTargetLockPatch
    {
        [HarmonyBefore("local.sp2.gameplaytweaks")]
        [HarmonyPriority(Priority.First)]
        private static void Prefix(MissileSeeker __instance, TargetingSystem targetingSystem,
            TrackedTarget trackedTarget, float ____timeUntilCanLock, out bool? __state)
        {
            __state = null;
            SignatureType signature = __instance.SignatureType;
            if (!(trackedTarget?.Target is EnemyWeaponMissileTarget missileTarget) ||
                targetingSystem?.Aircraft == null || targetingSystem.Aircraft.RemoteAircraft ||
                !targetingSystem.IsPlayerTargetingSystem ||
                (signature != SignatureType.Infrared && signature != SignatureType.Radar &&
                    signature != SignatureType.Radiation))
            {
                return;
            }

            bool canLock = !missileTarget.IsDead && !FlightSceneScript.IsPeacefulMode &&
                !trackedTarget.Occluded && ____timeUntilCanLock <= 0f &&
                __instance.GetSuitabilityForTarget(trackedTarget);
            __state = canLock;
            if (canLock)
            {
                // The game still finalizes the lock and sends the normal radar alert.
                trackedTarget.LockPercentage = 1f;
            }
        }

        private static void Postfix(TrackedTarget trackedTarget, bool? __state)
        {
            if (!__state.HasValue)
            {
                return;
            }

            if (!__state.Value)
            {
                // A second acquisition patch may omit a stock eligibility check.
                trackedTarget.IsLocked = false;
                trackedTarget.LockPercentage = 0f;
            }
            trackedTarget.IsAcquiring = false;
        }
    }
}
