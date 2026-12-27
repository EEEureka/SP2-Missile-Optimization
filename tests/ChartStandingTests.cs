using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using Assets.Scripts.Craft;
using Assets.Scripts.Flight;
using Assets.Scripts.Flight.Combat;
using Assets.Scripts.Flight.Combat.Teams;
using Assets.Scripts.Flight.Combat.Teams.Events;
using Assets.Scripts.Multiplayer;
using HarmonyLib;
using SP2MissileOptimization.Map;

internal static class ChartStandingTests
{
    private static void Check(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException(message);
    }

    // Execute the rewritten lookup in a small method with the same argument stack
    // as Game.dll. The runner separately checks each original call site in Game.dll.
    private delegate AggressionLevel Lookup<T, U>(T source, ushort team, U target, TeamAggressionManager manager);

    private static Lookup<T, U> Compile<T, U>(
        Func<IEnumerable<CodeInstruction>, IEnumerable<CodeInstruction>> patch, int count)
    {
        var method = new DynamicMethod("Standing", typeof(AggressionLevel),
            new[] { typeof(T), typeof(ushort), typeof(U), typeof(TeamAggressionManager) },
            typeof(ChartStandingTests).Module, true);
        var code = new List<CodeInstruction>();
        for (int i = 0; i < count; ++i)
        {
            if (i != 0) code.Add(new CodeInstruction(OpCodes.Pop));
            code.Add(new CodeInstruction(OpCodes.Ldarg_3));
            code.Add(new CodeInstruction(OpCodes.Ldarg_1));
            code.Add(new CodeInstruction(OpCodes.Ldarg_2));
            code.Add(new CodeInstruction(OpCodes.Callvirt, typeof(U).GetProperty("TeamId").GetGetMethod()));
            code.Add(new CodeInstruction(OpCodes.Callvirt, typeof(TeamAggressionManager).GetMethod("GetAggressionLevel")));
        }
        code.Add(new CodeInstruction(OpCodes.Ret));
        var output = patch(code).ToArray();
        Check(output.Count(x => x.opcode == OpCodes.Call && ((MethodInfo)x.operand).DeclaringType ==
            typeof(ChartStandingPatch)) == count, "A native lookup was skipped.");
        var il = method.GetILGenerator();
        foreach (var op in output)
        {
            if (op.operand is MethodInfo call) il.Emit(op.opcode, call);
            else il.Emit(op.opcode);
        }
        return (Lookup<T, U>)method.CreateDelegate(typeof(Lookup<T, U>));
    }

    internal static void Run()
    {
        var add = Compile<TargetingSystem, Target>(ChartStandingPatch.Add, 1);
        var refresh = Compile<TargetingSystem, Target>(ChartStandingPatch.Refresh, 2);
        var relation = Compile<FlightScenePlayer, FlightScenePlayer>(ChartStandingPatch.Players, 1);
        var prior = FlightSceneScript.Instance;
        var scene = FlightSceneScript.Instance = new FlightSceneScript();
        var manager = scene.TeamAggressionManager;
        manager.Level = AggressionLevel.Neutral;
        FlightScenePlayer Join(ushort team, bool owned, bool npc)
        {
            var player = new FlightScenePlayer { TeamId = team };
            player.NetworkPlayer.IsOwner = owned;
            player.NetworkPlayer.IsNPC = npc;
            var craft = player.Aircraft = new AircraftScript { Player = player, RemoteAircraft = !owned };
            craft.TargetingSystem = new TargetingSystem { Aircraft = craft, TeamId = team };
            scene.AllPlayers.Add(player);
            if (owned) scene.LocalPlayers.Add(player);
            return player;
        }
        PlayerTarget TargetOf(FlightScenePlayer player) => new PlayerTarget { TeamId = player.TeamId, Player = player };
        void Change(FlightScenePlayer player, ushort team)
        {
            ushort old = player.TeamId;
            player.TeamId = player.Aircraft.TargetingSystem.TeamId = team;
            ChartStandingPatch.Changed(player, new TeamChangedEventArgs { PreviousTeamId = old, NewTeamId = team });
        }
        void Leave(FlightScenePlayer player)
        {
            ChartStandingPatch.Left(scene, player);
            scene.AllPlayers.Remove(player);
            scene.LocalPlayers.Remove(player);
            player.IsUnloaded = true;
        }
        try
        {
            var me = scene.LocalPlayer = Join(11, true, false);
            var wing = Join(11, true, true);
            var remote = Join(11, false, false);
            var remoteAi = Join(11, false, true);
            var target = Join(12, false, false);
            var partner = Join(12, false, false);
            var opponentAi = Join(12, true, true);
            var bystander = Join(13, true, true);
            var player = TargetOf(target);
            var other = TargetOf(partner);
            var mine = TargetOf(me);
            var radar = me.Aircraft.TargetingSystem;
            var tracked = new TrackedTarget { Target = other, AggressionLevel = AggressionLevel.Neutral };
            var reverse = new TrackedTarget { Target = mine, AggressionLevel = AggressionLevel.Neutral };
            radar.Targets.Add(tracked);
            opponentAi.Aircraft.TargetingSystem.Targets.Add(reverse);
            foreach (var level in new[] { AggressionLevel.Friendly, AggressionLevel.Neutral, AggressionLevel.Hostile })
            {
                manager.Level = level == AggressionLevel.Hostile ? AggressionLevel.Neutral : AggressionLevel.Hostile;
                Check(ChartStandingPatch.Apply(scene, player, level) && ChartStanding.Choice(me, other) == level &&
                    tracked.AggressionLevel == level && reverse.AggressionLevel == level &&
                    tracked.IsFriendly == (level == AggressionLevel.Friendly) &&
                    tracked.IsHostile == (level == AggressionLevel.Hostile), "Immediate team update failed.");
                Check(add(radar, 11, other, manager) == level && refresh(radar, 11, other, manager) == level &&
                    relation(me, 11, partner, manager) == level && refresh(wing.Aircraft.TargetingSystem, 11, other, manager) == level &&
                    relation(wing, 11, partner, manager) == level && relation(opponentAi, 12, remote, manager) == level &&
                    add(opponentAi.Aircraft.TargetingSystem, 12, mine, manager) == level, "Local radar or AI lost the choice.");
                Check(relation(remote, 11, partner, manager) == manager.Level &&
                    relation(remoteAi, 11, partner, manager) == manager.Level &&
                    relation(target, 12, me, manager) == manager.Level &&
                    relation(bystander, 13, partner, manager) == manager.Level &&
                    relation(wing, 11, bystander, manager) == manager.Level &&
                    add(remoteAi.Aircraft.TargetingSystem, 11, other, manager) == manager.Level &&
                    refresh(remote.Aircraft.TargetingSystem, 11, other, manager) == manager.Level &&
                    manager.Changes == 0, "A local choice changed another observer or room state.");
                wing.Aircraft.RemoteAircraft = true;
                Check(add(wing.Aircraft.TargetingSystem, 11, other, manager) == manager.Level,
                    "A remote craft used a local pilot's view.");
                wing.Aircraft.RemoteAircraft = false;
            }
            manager.Level = AggressionLevel.Friendly;
            Check(ChartStandingPatch.Apply(scene, TargetOf(opponentAi), null) && tracked.IsFriendly &&
                reverse.IsFriendly && !ChartStanding.Choice(me, player).HasValue &&
                refresh(radar, 11, player, manager) == manager.Level, "Default did not follow the latest native relation.");
            Check(ChartStandingPatch.Apply(scene, TargetOf(opponentAi), AggressionLevel.Hostile) && tracked.IsHostile,
                "Selecting an AI did not update the rest of its team.");
            Check(!ChartStandingPatch.Apply(scene, mine, AggressionLevel.Hostile) &&
                !ChartStandingPatch.Apply(scene, TargetOf(wing), AggressionLevel.Hostile) &&
                !ChartStandingPatch.Apply(scene, player, AggressionLevel.Unknown), "Invalid change accepted.");
            Leave(opponentAi);
            Change(target, 13);
            Check(relation(me, 11, target, manager) == manager.Level &&
                relation(me, 11, partner, manager) == AggressionLevel.Hostile, "Choice followed a pilot to a new team.");
            Leave(partner);
            var replacement = Join(12, false, false);
            Check(relation(me, 11, replacement, manager) == manager.Level, "Reused team ID inherited a departed team's choice.");
            ChartStandingPatch.Apply(scene, TargetOf(replacement), AggressionLevel.Neutral);
            Change(replacement, 14);
            Change(replacement, 12);
            Check(!ChartStanding.Choice(me, TargetOf(replacement)).HasValue, "An empty team survived a team switch.");
            ChartStandingPatch.Apply(scene, TargetOf(replacement), AggressionLevel.Neutral);
            Change(me, 15);
            Change(me, 11);
            Check(!ChartStanding.Choice(me, TargetOf(replacement)).HasValue, "Switching local teams retained a stale mark.");
            ChartStandingPatch.Apply(scene, TargetOf(replacement), AggressionLevel.Hostile);
            FlightSceneScript.Instance = new FlightSceneScript { LocalPlayer = new FlightScenePlayer { TeamId = 11 } };
            Check(refresh(radar, 11, TargetOf(replacement), manager) == manager.Level &&
                !ChartStanding.Choice(FlightSceneScript.Instance.LocalPlayer, TargetOf(replacement)).HasValue,
                "A previous scene's markings leaked.");
            FlightSceneScript.Instance = scene;
            Leave(me);
            Check(!ChartStanding.Choice(me, TargetOf(replacement)).HasValue && manager.Changes == 0,
                "Local departure retained a mark or sent a room update.");
            Console.WriteLine("PASS native standing lookups, radar refresh, both local AI directions, remote isolation, reset and team reuse");
        }
        finally { FlightSceneScript.Instance = prior; }
    }
}
