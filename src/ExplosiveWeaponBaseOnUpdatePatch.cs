using System.Collections.Generic;
using System.Reflection;
using Assets.Scripts.Craft.Parts.Modifiers.Weapons;
using HarmonyLib;

namespace SP2MissileOptimization
{
    [HarmonyPatch]
    internal static class ExplosiveWeaponBaseOnUpdatePatch
    {
        private static IEnumerable<MethodBase> TargetMethods()
        {
            yield return AccessTools.Method(typeof(ExplosiveWeaponScriptBase<BombData>), "OnUpdate");
            yield return AccessTools.Method(typeof(ExplosiveWeaponScriptBase<MissileData>), "OnUpdate");
        }

        private static bool Prefix(object __instance)
        {
            WeaponRadarTargetRegistry.TryRegisterReleasedWeapon(__instance);
            return false;
        }
    }
}
