using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using Assets.Scripts.Flight;
using Assets.Scripts.Flight.Combat;
using Assets.Scripts.Flight.Combat.Teams;
using Assets.Scripts.Flight.Combat.Teams.Events;
using HarmonyLib;

namespace SP2MissileOptimization.Map
{
    // Keep the room's team manager authoritative for network events, hits and
    // multiplayer engagement rules. Only local observers use the chart's view.
    [HarmonyPatch]
    internal static class ChartStandingPatch
    {
        internal static bool Apply(FlightSceneScript scene, Target target, AggressionLevel? level)
        {
            var local = scene?.LocalPlayer;
            var manager = scene?.TeamAggressionManager;
            if (manager == null || !ChartStanding.Set(local, target, level)) return false;
            ushort other = ChartStanding.TeamOf(target);
            // Update visible boxes even while flight simulation is paused. The
            // normal radar update below also covers later arrivals and re-entry.
            var players = scene.LocalPlayers;
            for (int i = 0; i < players.Count; ++i)
            {
                var observer = players[i];
                if (!Observes(local, observer)) continue;
                ushort team = observer.TeamId;
                if (team != local.TeamId && team != other) continue;
                var craft = observer.Aircraft;
                var radar = craft != null && !craft.RemoteAircraft ? craft.TargetingSystem : null;
                if (radar == null || radar.TeamId != team) continue;
                ushort opposite = team == local.TeamId ? other : local.TeamId;
                foreach (var track in radar.Targets)
                    if (track?.Target != null && ChartStanding.TeamOf(track.Target) == opposite)
                        track.AggressionLevel = level ?? manager.GetAggressionLevel(team, track.Target.TeamId);
            }
            return true;
        }

        internal static bool Observes(FlightScenePlayer local, FlightScenePlayer observer) =>
            local != null && observer != null && !observer.IsUnloaded &&
            (observer == local || observer.NetworkPlayer?.IsNPC == true && observer.NetworkPlayer.IsOwner);

        internal static AggressionLevel RadarLevel(TeamAggressionManager manager, ushort team, Target target,
            TargetingSystem radar)
        {
            var native = manager.GetAggressionLevel(team, target.TeamId);
            var craft = radar.Aircraft;
            if (craft == null || craft.RemoteAircraft) return native;
            var scene = FlightSceneScript.Instance;
            var observer = craft.Player;
            if (scene == null || !ReferenceEquals(manager, scene.TeamAggressionManager) ||
                !Observes(scene.LocalPlayer, observer) || observer.TeamId != team) return native;
            // Unmarked tracks keep their exact stock value, including missiles
            // whose pilot has changed teams since launch.
            return ChartStanding.Between(scene.LocalPlayer, team, ChartStanding.TeamOf(target)) ?? native;
        }

        internal static AggressionLevel PlayerLevel(TeamAggressionManager manager, ushort team, FlightScenePlayer player,
            FlightScenePlayer observer)
        {
            var native = manager.GetAggressionLevel(team, player.TeamId);
            var scene = FlightSceneScript.Instance;
            if (scene == null || !ReferenceEquals(manager, scene.TeamAggressionManager) || player.IsUnloaded ||
                !Observes(scene.LocalPlayer, observer) || observer.TeamId != team) return native;
            return ChartStanding.Between(scene.LocalPlayer, team, player.TeamId) ?? native;
        }

        [HarmonyTranspiler, HarmonyPatch(typeof(TargetingSystem), nameof(TargetingSystem.AddTarget))]
        internal static IEnumerable<CodeInstruction> Add(IEnumerable<CodeInstruction> instructions) =>
            ReplaceLookup(instructions, typeof(Target), nameof(RadarLevel), 1);

        [HarmonyTranspiler, HarmonyPatch(typeof(TargetingSystem), "UpdateTargets")]
        internal static IEnumerable<CodeInstruction> Refresh(IEnumerable<CodeInstruction> instructions) =>
            ReplaceLookup(instructions, typeof(Target), nameof(RadarLevel), 2);

        [HarmonyTranspiler, HarmonyPatch(typeof(FlightScenePlayer), nameof(FlightScenePlayer.GetAlliesAndEnemies))]
        internal static IEnumerable<CodeInstruction> Players(IEnumerable<CodeInstruction> instructions) =>
            ReplaceLookup(instructions, typeof(FlightScenePlayer), nameof(PlayerLevel), 1);

        private static IEnumerable<CodeInstruction> ReplaceLookup(IEnumerable<CodeInstruction> instructions,
            Type type, string method, int expected)
        {
            var team = type.GetProperty(nameof(Target.TeamId)).GetGetMethod();
            var lookup = typeof(TeamAggressionManager).GetMethod(nameof(TeamAggressionManager.GetAggressionLevel),
                new[] { typeof(ushort), typeof(ushort) });
            var replacement = typeof(ChartStandingPatch).GetMethod(method, BindingFlags.Static | BindingFlags.NonPublic);
            var code = new List<CodeInstruction>(instructions);
            for (int i = 1; i < code.Count; ++i)
            {
                if (!code[i].Calls(lookup) || !code[i-1].Calls(team)) continue;
                // Stack already contains the manager, source team and observed
                // object. Pass the observer too, retaining existing branch labels.
                code[i-1].opcode = OpCodes.Ldarg_0;
                code[i-1].operand = null;
                code[i].opcode = OpCodes.Call;
                code[i].operand = replacement;
                --expected;
            }
            if (expected != 0) throw new InvalidOperationException("SP2 team lookup changed in " + method + ".");
            return code;
        }

        [HarmonyPrefix, HarmonyPatch(typeof(FlightSceneScript), "OnPlayerLeft")]
        internal static void Left(FlightSceneScript __instance, FlightScenePlayer player) =>
            Depart(__instance, player, player.TeamId);

        [HarmonyPostfix, HarmonyPatch(typeof(FlightScenePlayer), "OnTeamChanged")]
        internal static void Changed(FlightScenePlayer __instance, TeamChangedEventArgs e)
        {
            if (e.PreviousTeamId != e.NewTeamId)
                Depart(FlightSceneScript.Instance, __instance, e.PreviousTeamId);
        }

        private static void Depart(FlightSceneScript scene, FlightScenePlayer player, ushort team)
        {
            var local = scene?.LocalPlayer;
            if (local == null) return;
            if (player == local) { ChartStanding.Clear(local); return; }
            // A vacated team ID can be reassigned to a completely unrelated player.
            var players = scene.AllPlayers;
            for (int i = 0; i < players.Count; ++i)
            {
                var other = players[i];
                if (other != null && other != player && !other.IsUnloaded && other.TeamId == team) return;
            }
            ChartStanding.Forget(local, team);
        }
    }
}
