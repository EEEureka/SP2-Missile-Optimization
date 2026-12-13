using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using Assets.Scripts.Craft;
using Assets.Scripts.Craft.Parts;
using Assets.Scripts.Flight;
using Assets.Scripts.Flight.Combat.Teams;
using Assets.Scripts.Flight.Events;
using Assets.Scripts.Flight.Explosions;
using Assets.Scripts.Multiplayer;
using HarmonyLib;

namespace SP2MissileOptimization.Engagement
{
    // SP2 的队伍关系双向同步。受击产生的单向关系只在本机读取声望时使用。
    [HarmonyPatch]
    internal static class HitReputationPatch
    {
        [ThreadStatic] private static AircraftScript _shellOwner;
        private sealed class LocalRelations
        {
            internal ushort LocalTeam;
            internal readonly HashSet<ushort> Attackers = new HashSet<ushort>();
        }

        private static readonly ConditionalWeakTable<TeamAggressionManager, LocalRelations> Relations =
            new ConditionalWeakTable<TeamAggressionManager, LocalRelations>();

        [HarmonyTranspiler]
        [HarmonyPatch(typeof(NetworkAircraftScript), nameof(NetworkAircraftScript.DamagePart))]
        internal static IEnumerable<CodeInstruction> DirectHit(IEnumerable<CodeInstruction> instructions)
            => ReplaceWrite(instructions, nameof(ApplyDirect), 1);

        // 只在原版找到了对应部件并实际处理了受损通知后记录，跳过无效部件和其他伤害来源。
        [HarmonyTranspiler]
        [HarmonyPatch(typeof(NetworkAircraftScript), "RpcLogic___RpcDamageRemotePartTarget___219172924")]
        internal static IEnumerable<CodeInstruction> ReceivedHit(IEnumerable<CodeInstruction> instructions)
        {
            var code = new List<CodeInstruction>(instructions);
            var callback = typeof(PartScript).GetMethod(nameof(PartScript.OnDamaged));
            int index = code.FindIndex(op => op.Calls(callback));
            if (index < 0 || code.FindIndex(index + 1, op => op.Calls(callback)) >= 0)
                throw new InvalidOperationException("Expected one SP2 part notification.");
            code.InsertRange(index + 1, new[] {
                new CodeInstruction(OpCodes.Ldarg_0),
                new CodeInstruction(OpCodes.Ldarg_2),
                new CodeInstruction(OpCodes.Ldarg_S, (byte)4),
                new CodeInstruction(OpCodes.Call, typeof(HitReputationPatch).GetMethod(nameof(RecordDirect),
                    BindingFlags.NonPublic | BindingFlags.Static))
            });
            return code;
        }

        // 发行版炮弹通过 GeneralExplosion 同步处理范围事件。保存上层来源，避免嵌套或异常污染后续事件。
        [HarmonyPrefix]
        [HarmonyPatch(typeof(GeneralExplosionScript), nameof(GeneralExplosionScript.Explode))]
        internal static void EnterShell(AircraftScript owner, out AircraftScript __state)
        {
            __state = _shellOwner;
            _shellOwner = owner;
        }

        [HarmonyFinalizer]
        [HarmonyPatch(typeof(GeneralExplosionScript), nameof(GeneralExplosionScript.Explode))]
        internal static void ExitShell(AircraftScript __state) => _shellOwner = __state;

        [HarmonyTranspiler]
        [HarmonyPatch(typeof(AircraftScript), nameof(AircraftScript.HandleExplosiveBlast))]
        internal static IEnumerable<CodeInstruction> AreaHit(IEnumerable<CodeInstruction> instructions,
            MethodBase __originalMethod)
        {
            var owner = Array.Find(__originalMethod.GetParameters(),
                p => p.ParameterType == typeof(AircraftScript) && p.Name == "owner");
            if (owner == null || __originalMethod.IsStatic)
                throw new InvalidOperationException("Missing SP2 area event owner.");
            return ReplaceWrite(instructions, nameof(ApplyArea), checked((byte)(owner.Position + 1)));
        }

        private static List<CodeInstruction> ReplaceWrite(IEnumerable<CodeInstruction> instructions,
            string method, byte ownerArgument)
        {
            var setter = typeof(TeamAggressionManager).GetMethod(nameof(TeamAggressionManager.SetAggressionLevel),
                new[] { typeof(ushort), typeof(ushort), typeof(AggressionLevel) });
            var code = new List<CodeInstruction>(instructions);
            int index = code.FindIndex(op => op.Calls(setter));
            if (index < 0 || code.FindIndex(index + 1, op => op.Calls(setter)) >= 0)
                throw new InvalidOperationException("Expected one reputation update in the SP2 hit event.");

            // 跳转标签留在原指令上，确保所有分支都读到相同的参数。
            code[index].opcode = OpCodes.Ldarg_S;
            code[index].operand = ownerArgument;
            code.Insert(index + 1, new CodeInstruction(OpCodes.Call, typeof(HitReputationPatch)
                .GetMethod(method, BindingFlags.NonPublic | BindingFlags.Static)));
            return code;
        }

        private static void ApplyDirect(TeamAggressionManager manager, ushort targetTeam, ushort sourceTeam,
            AggressionLevel level, int? attackerPlayerId)
        {
            var local = FlightSceneScript.Instance?.LocalPlayer;
            if (level == AggressionLevel.Hostile && attackerPlayerId.HasValue &&
                local?.NetworkPlayer?.PlayerId == attackerPlayerId.Value && targetTeam != local.TeamId) return;
            manager.SetAggressionLevel(targetTeam, sourceTeam, level);
        }

        private static void RecordDirect(NetworkAircraftScript recipient, int? attackerPlayerId, float damage)
        {
            var scene = FlightSceneScript.Instance;
            var local = scene?.LocalPlayer;
            if (!(damage > 0f) || !attackerPlayerId.HasValue || local == null ||
                !ReferenceEquals(recipient.Player, local) || local.Aircraft == null ||
                !ReferenceEquals(recipient.AircraftScript, local.Aircraft)) return;
            RecordIncoming(scene.TeamAggressionManager, local, scene.GetPlayer(attackerPlayerId.Value));
        }

        private static void ApplyArea(TeamAggressionManager manager, ushort first, ushort second,
            AggressionLevel level, AircraftScript owner)
        {
            var local = FlightSceneScript.Instance?.LocalPlayer;
            if (level == AggressionLevel.Hostile && owner != null && ReferenceEquals(owner, _shellOwner) &&
                local != null && first != second)
            {
                if (ReferenceEquals(owner, local.Aircraft) || ReferenceEquals(owner.Player, local)) return;
                if (second == local.TeamId && RecordIncoming(manager, local, owner.Player)) return;
            }
            manager.SetAggressionLevel(first, second, level);
        }

        private static bool RecordIncoming(TeamAggressionManager manager, FlightScenePlayer local, FlightScenePlayer source)
        {
            if (manager == null || source?.NetworkPlayer == null || source.NetworkPlayer.IsNPC ||
                ReferenceEquals(local, source) || source.TeamId == local.TeamId) return false;
            if (manager.GetAggressionLevel(local.TeamId, source.TeamId) == AggressionLevel.Neutral)
            {
                var view = Relations.GetOrCreateValue(manager);
                if (view.LocalTeam != local.TeamId) view.Attackers.Clear();
                view.LocalTeam = local.TeamId;
                view.Attackers.Add(source.TeamId);
            }
            return true;
        }

        [HarmonyPostfix]
        [HarmonyPatch(typeof(TeamAggressionManager), nameof(TeamAggressionManager.GetAggressionLevel))]
        internal static void ReadLocal(TeamAggressionManager __instance, ushort teamId1, ushort teamId2,
            ref AggressionLevel __result)
        {
            if (__result == AggressionLevel.Neutral && Relations.TryGetValue(__instance, out var view) &&
                teamId1 == view.LocalTeam && view.Attackers.Contains(teamId2))
                __result = AggressionLevel.Hostile;
        }

        // 玩家离开、关系重置或收到明确的原版关系更新时，清理本机的临时记录。
        [HarmonyPrefix]
        [HarmonyPatch(typeof(TeamAggressionManager), "OnPlayerUnloaded")]
        internal static void PlayerLeft(TeamAggressionManager __instance, FlightScenePlayerEventArgs e)
        {
            if (e?.Player != null) ResetLocal(__instance, e.Player.TeamId, null);
        }

        [HarmonyPrefix]
        [HarmonyPatch(typeof(TeamAggressionManager), nameof(TeamAggressionManager.ResetAggressionLevels))]
        internal static void ResetLocal(TeamAggressionManager __instance, ushort teamId, ushort? teamRangeId)
        {
            if (!Relations.TryGetValue(__instance, out var view)) return;
            if (teamId == view.LocalTeam)
            {
                if (!teamRangeId.HasValue) Relations.Remove(__instance);
                else view.Attackers.RemoveWhere(id => __instance.GetTeamRangeId(id) == teamRangeId);
            }
            else if (!teamRangeId.HasValue || __instance.GetTeamRangeId(view.LocalTeam) == teamRangeId)
                view.Attackers.Remove(teamId);
        }

        [HarmonyPrefix]
        [HarmonyPatch(typeof(TeamAggressionManager), "UpdateAggressionLevel")]
        internal static void NativeUpdate(TeamAggressionManager __instance, int relationshipId)
        {
            if (!Relations.TryGetValue(__instance, out var view)) return;
            // SP2 将两端的队伍编号按从小到大排列，各占 16 位。
            ushort a = (ushort)(relationshipId >> 16), b = (ushort)relationshipId;
            if (a == view.LocalTeam) view.Attackers.Remove(b);
            else if (b == view.LocalTeam) view.Attackers.Remove(a);
        }
    }
}
