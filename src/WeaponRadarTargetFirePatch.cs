using System.Collections.Generic;
using System.Reflection;
using Assets.Scripts.Craft.Parts.Modifiers.Weapons;
using HarmonyLib;

namespace SP2MissileOptimization
{
    [HarmonyPatch]
    internal static class WeaponRadarTargetFirePatch
    {
        private static IEnumerable<MethodBase> TargetMethods()
        {
            yield return AccessTools.Method(typeof(ExplosiveWeaponScriptBase<BombData>), "Fire");
            yield return AccessTools.Method(typeof(ExplosiveWeaponScriptBase<MissileData>), "Fire");
        }

        private static void Postfix(object __instance)
        {
            WeaponRadarTargetRegistry.TryRegisterReleasedWeapon(__instance, fromFireEvent: true);
        }
    }
}
