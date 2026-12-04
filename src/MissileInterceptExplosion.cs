using System;
using Assets.Scripts.Craft.Parts.Modifiers.Weapons;
using Assets.Scripts.Flight;
using Assets.Scripts.Flight.Explosions;
using Assets.Scripts.Multiplayer;
using HarmonyLib;
using UnityEngine;

namespace SP2MissileOptimization
{
    [HarmonyPatch(typeof(FlightSceneNetworkScript), nameof(FlightSceneNetworkScript.CreateExplosion))]
    internal static class MissileInterceptExplosion
    {
        // The native scene factory constructs, validates and attributes the
        // event as usual. Only its final enqueue is replaced for a solo intercept.
        [ThreadStatic] private static FlightSceneNetworkScript immediate;

        internal static bool CanDispatchLocally(FlightSceneScript scene)
        {
            var network = scene?.FlightSceneNetwork;
            if (network == null || !network.IsHostStarted) return false;
            var manager = Assets.Scripts.Game.Instance.NetworkGameManager;
            return manager != null && manager.SteamLobbyManager?.IsInLobby != true &&
                network.ServerManager.Clients.Count == 1;
        }

        internal static void Dispatch(FlightSceneScript scene, string prefab, Vector3 position, float scale,
            Vector3? blastDirection, int? attacker, Vector3? impactDirection, ExplosiveWeaponImpactType impactType,
            MissileScript missile)
        {
            var previous = immediate;
            immediate = null;
            try
            {
                if (MissileProximityPatch.IsLocalIntercept(missile) && CanDispatchLocally(scene))
                    immediate = scene.FlightSceneNetwork;
                scene.CreateExplosion(prefab, position, scale, blastDirection, attacker, impactDirection, impactType);
            }
            finally { immediate = previous; }
        }

        [HarmonyPriority(Priority.Last)]
        private static bool Prefix(FlightSceneNetworkScript __instance, CreateExplosionInfo creationExplosionInfo)
        {
            if (!ReferenceEquals(immediate, __instance)) return true;
            immediate = null; // A chain explosion during native damage must take its own path.
            __instance.CreateExplosionLocal(creationExplosionInfo);
            return false;
        }
    }
}
