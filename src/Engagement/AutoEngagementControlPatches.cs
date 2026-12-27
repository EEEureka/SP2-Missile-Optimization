using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using Assets.Scripts.Flight;
using Assets.Scripts.Flight.Combat;
using Assets.Scripts.Flight.Combat.Teams;
using Assets.Scripts.Multiplayer;
using HarmonyLib;
using SP2MissileOptimization.Map;

namespace SP2MissileOptimization.Engagement
{
    // 只替换玩家提示里直接写入声望的调用。保留原版事件、联机提示和事件回调中的其他关系变化。
    [HarmonyPatch(typeof(PlayerTarget), nameof(PlayerTarget.Alert),
        new[] { typeof(bool), typeof(ITargetLockSource), typeof(TrackedTarget) })]
    internal static class PlayerReputationPatch
    {
        internal static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions)
        {
            var setter = typeof(TeamAggressionManager).GetMethod(nameof(TeamAggressionManager.SetAggressionLevel),
                new[] { typeof(ushort), typeof(ushort), typeof(AggressionLevel) });
            var code = new List<CodeInstruction>(instructions);
            int index = code.FindIndex(op => op.Calls(setter));
            if (index < 0 || code.FindIndex(index + 1, op => op.Calls(setter)) >= 0)
                throw new InvalidOperationException("Expected one player reputation update.");

            // 让跳转到原调用的分支也先加载来源参数。
            code[index].opcode = OpCodes.Ldarg_2;
            code[index].operand = null;
            code.Insert(index + 1, new CodeInstruction(OpCodes.Call, typeof(PlayerReputationPatch)
                .GetMethod(nameof(ApplyReputation), BindingFlags.NonPublic | BindingFlags.Static)));
            return code;
        }

        private static void ApplyReputation(TeamAggressionManager manager, ushort otherTeam, ushort sourceTeam,
            AggressionLevel level, ITargetLockSource source)
        {
            var scene = FlightSceneScript.Instance;
            var local = scene?.LocalPlayer;
            if (level == AggressionLevel.Hostile && local != null)
            {
                var observer = source?.Player;
                if (ReferenceEquals(observer, local)) return;
                // A locally owned AI may acquire a new target because of a chart
                // choice. Its tracking notification must not publish that choice.
                if (ReferenceEquals(manager, scene.TeamAggressionManager) &&
                    ChartStandingPatch.Observes(local, observer) && observer.TeamId == sourceTeam &&
                    ChartStanding.Between(local, sourceTeam, otherTeam).HasValue) return;
            }
            manager.SetAggressionLevel(otherTeam, sourceTeam, level);
        }
    }
}
