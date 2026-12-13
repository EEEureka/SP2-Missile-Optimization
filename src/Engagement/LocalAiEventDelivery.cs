using System;
using System.Runtime.CompilerServices;
using Assets.Scripts.Craft.Parts.Modifiers.Weapons;
using Assets.Scripts.Flight;
using Assets.Scripts.Flight.Combat;
using Assets.Scripts.Flight.WorldObjects.Combat.Targets;
using Assets.Scripts.Multiplayer;
using HarmonyLib;

namespace SP2MissileOptimization.Engagement
{
    // 只改变本机回调的时间。网络消息、发送方排除和每帧出队限制仍由游戏负责。
    [HarmonyPatch]
    internal static class LocalAiEventDelivery
    {
        private sealed class Delivery
        {
            internal FlightSceneNetworkScript Network;
            internal bool Applied;
        }

        // 原版队列持有原始事件实例。弱键不会让合并掉的事件或退出后的场景常驻。
        private static readonly ConditionalWeakTable<CreateExplosionInfo, Delivery> Deliveries =
            new ConditionalWeakTable<CreateExplosionInfo, Delivery>();
        [ThreadStatic] private static FlightSceneNetworkScript pending;
        internal static bool Enabled;

        [HarmonyPrefix]
        [HarmonyPatch(typeof(MissileScript), "OnExplode")]
        private static void Begin(MissileScript __instance, ITarget target, out FlightSceneNetworkScript __state)
        {
            __state = pending;
            pending = null;
            if (!Enabled || !(target is EnemyWeaponMissileTarget contact)) return;
            var source = __instance.PartScript?.Aircraft;
            var other = contact.Missile;
            if (source == null || source.RemoteAircraft || other == null) return;
            var owner = other.PartScript?.Aircraft;
            if (owner == null || owner.RemoteAircraft || owner.AIScript == null) return;
            pending = FlightSceneScript.Instance?.FlightSceneNetwork;
        }

        [HarmonyFinalizer]
        [HarmonyPatch(typeof(MissileScript), "OnExplode")]
        private static void End(FlightSceneNetworkScript __state) => pending = __state;

        [HarmonyPrefix, HarmonyPriority(Priority.High)]
        [HarmonyPatch(typeof(FlightSceneNetworkScript), nameof(FlightSceneNetworkScript.CreateExplosion))]
        private static void Attach(FlightSceneNetworkScript __instance, CreateExplosionInfo creationExplosionInfo,
            out Delivery __state)
        {
            __state = null;
            if (!ReferenceEquals(pending, __instance)) return;
            pending = null; // 先消费上下文，避免回调中产生的其他事件继承该标记。
            if (creationExplosionInfo == null) return;
            __state = Deliveries.GetOrCreateValue(creationExplosionInfo);
            __state.Network = __instance;
        }

        [HarmonyPostfix]
        [HarmonyPatch(typeof(FlightSceneNetworkScript), nameof(FlightSceneNetworkScript.CreateExplosion))]
        private static void ApplyNow(FlightSceneNetworkScript __instance, CreateExplosionInfo creationExplosionInfo,
            Delivery __state, bool __runOriginal)
        {
            // 此处原版已完成入队，尚未返回调用方。原有纯单机路径可能已直接处理并跳过了入队。
            if (__runOriginal && __state != null && !__state.Applied)
                __instance.CreateExplosionLocal(creationExplosionInfo);
        }

        [HarmonyPrefix, HarmonyPriority(Priority.First)]
        [HarmonyPatch(typeof(FlightSceneNetworkScript), nameof(FlightSceneNetworkScript.CreateExplosionLocal))]
        private static bool ApplyOnce(FlightSceneNetworkScript __instance, CreateExplosionInfo info)
        {
            if (info == null || !Deliveries.TryGetValue(info, out var delivery) ||
                !ReferenceEquals(delivery.Network, __instance)) return true;
            if (delivery.Applied) return false;
            delivery.Applied = true;
            return true;
        }

        internal static bool IsImmediate(CreateExplosionInfo info) =>
            info != null && Deliveries.TryGetValue(info, out _);

        // 合并时原版只保留一个实例，混合两类会导致普通事件漏播或即时事件重播。
        [HarmonyPostfix]
        [HarmonyPatch(typeof(ExplosionBatcher), "CanCombine")]
        private static void KeepDeliveryGroups(CreateExplosionInfo a, CreateExplosionInfo b, ref bool __result)
        {
            if (__result && IsImmediate(a) != IsImmediate(b)) __result = false;
        }
    }
}
