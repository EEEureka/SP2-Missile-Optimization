using Assets.Scripts.Craft.Parts.Modifiers.Weapons;
using HarmonyLib;
using UnityEngine;

namespace SP2MissileSmoke
{
    [HarmonyPatch]
    internal static class MissileSmokePatch
    {
        [HarmonyPostfix]
        [HarmonyPatch(typeof(MissileScript), "StartEngineEffectsLocal")]
        private static void OnEngineStarted(MissileScript __instance, ParticleSystem ____engineSmokeParticles,
            ParticleSystem ____engineFireParticles, Transform ____centerOfThrust)
        {
            MissileSmokeTrail.Begin(__instance, ____engineSmokeParticles, ____engineFireParticles, ____centerOfThrust);
        }

        [HarmonyPrefix]
        [HarmonyPatch(typeof(MissileScript), "StopEngineEffectsLocal")]
        private static void OnEngineStopping(MissileScript __instance)
        {
            MissileSmokeTrail.End(__instance);
        }
    }
}
