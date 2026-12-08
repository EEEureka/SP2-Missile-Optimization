using System;
using System.Collections.Generic;
using Assets.Scripts.Craft.Parts.Modifiers.Weapons;
using Assets.Scripts.Flight;
using Assets.Scripts.Flight.Combat;
using Assets.Scripts.Flight.Explosions;
using Assets.Scripts.Flight.WorldObjects.Combat.Targets;
using Assets.Scripts.Multiplayer;
using HarmonyLib;
using UnityEngine;

namespace SP2MissileOptimization
{
    [HarmonyPatch]
    internal static class MissileRelayHooks
    {
        private struct Intercept
        {
            internal MissileScript Interceptor;
            internal EnemyWeaponMissileTarget Target;
        }

        [ThreadStatic] private static Intercept _sending;
        [ThreadStatic] private static MissileRelayHost.NativeBlast _receiving;

        [HarmonyPrefix]
        [HarmonyPatch(typeof(MissileScript), "OnExplode")]
        private static void BeforeMissileExplosion(MissileScript __instance, ITarget target, out Intercept __state)
        {
            __state = _sending;
            _sending = new Intercept { Interceptor = __instance, Target = target as EnemyWeaponMissileTarget };
        }

        [HarmonyFinalizer]
        [HarmonyPatch(typeof(MissileScript), "OnExplode")]
        private static void AfterMissileExplosion(Intercept __state) => _sending = __state;

        [HarmonyPrefix]
        [HarmonyPriority(Priority.First)]
        [HarmonyPatch(typeof(FlightSceneNetworkScript), nameof(FlightSceneNetworkScript.CreateExplosion))]
        private static void BeforeQueuedExplosion(FlightSceneNetworkScript __instance, CreateExplosionInfo creationExplosionInfo)
        {
            if (_sending.Interceptor == null || _sending.Target == null) return;
            MissileRelayHost.Instance?.NotifyIntercept(__instance, creationExplosionInfo, _sending.Interceptor, _sending.Target);
        }

        [HarmonyPrefix]
        [HarmonyPatch(typeof(FlightSceneNetworkScript), nameof(FlightSceneNetworkScript.CreateExplosionLocal))]
        private static void BeforeLocalExplosion(FlightSceneNetworkScript __instance, CreateExplosionInfo info,
            out MissileRelayHost.NativeBlast __state)
        {
            __state = _receiving;
            _receiving = MissileRelayHost.Instance?.BeginBlast(__instance, info);
        }

        [HarmonyFinalizer]
        [HarmonyPatch(typeof(FlightSceneNetworkScript), nameof(FlightSceneNetworkScript.CreateExplosionLocal))]
        private static void AfterLocalExplosion(Exception __exception, MissileRelayHost.NativeBlast __state)
        {
            var blast = _receiving;
            _receiving = __state;
            if (__exception == null && blast != null) blast.Owner.EndBlast(blast);
        }

        [HarmonyPrefix]
        [HarmonyPatch(typeof(ExplosiveForceScript), nameof(ExplosiveForceScript.Detonate),
            new[] { typeof(Assets.Scripts.Craft.AircraftScript), typeof(Rigidbody), typeof(Vector3?), typeof(int?) })]
        private static void BeforeBlastForce(ExplosiveForceScript __instance)
        {
            var blast = _receiving;
            if (blast == null || blast.Ready) return;
            blast.Force = __instance.BlastForce;
            blast.Radius = __instance.BlastRadius;
            blast.Core = __instance.CriticalBlastRadius;
            blast.Ready = true;
        }

        internal static void NoteVanillaHit(MissileScript missile)
        {
            if (_receiving == null) return;
            if (_receiving.AlreadyHit == null) _receiving.AlreadyHit = new List<MissileScript>();
            _receiving.AlreadyHit.Add(missile);
        }
    }
}
