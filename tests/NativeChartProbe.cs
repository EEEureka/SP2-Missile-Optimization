using System;
using System.Reflection;

#if CHART_LOADER
using System.IO;
using System.Linq;

public static class ChartProbeLoader
{
    public static void Run()
    {
        string[] args = Environment.GetCommandLineArgs();
        string[] paths = args[Array.IndexOf(args, "-chartAssemblies") + 1].Split('|');
        ResolveEventHandler resolve = (s, e) => {
            string file = new AssemblyName(e.Name).Name + ".dll";
            var path = paths.Take(2).Select(dir => Path.Combine(dir, file)).FirstOrDefault(File.Exists);
            return path == null ? null : Assembly.LoadFrom(path);
        };
        AppDomain.CurrentDomain.AssemblyResolve += resolve;
        try
        {
            var plugin = Assembly.LoadFrom(paths[2]);
            var probe = Assembly.LoadFrom(paths[3]).GetType("NativeChartProbe", true);
            probe.GetMethod("Run").Invoke(null, new object[] { plugin });
        }
        finally { AppDomain.CurrentDomain.AssemblyResolve -= resolve; }
    }
}
#else
using System.Collections;
using System.Collections.Generic;
using System.Runtime.Serialization;
using System.Text;
using GameRoot = Assets.Scripts.Game;
using Assets.Scripts.Craft;
using Assets.Scripts.Flight;
using Assets.Scripts.Flight.Combat;
using Assets.Scripts.Flight.Combat.Teams;
using Assets.Scripts.Flight.Combat.Teams.Events;
using Assets.Scripts.Flight.UI;
using Assets.Scripts.Multiplayer;
using Assets.Scripts.Settings;
using FishNet.Connection;
using FishNet.Managing;
using FishNet.Managing.Client;
using FishNet.Object;
using HarmonyLib;
using UnityEngine;
using PartScript = Assets.Scripts.Craft.Parts.PartScript;

// Exercise the compiled plugin on Game.dll. All components remain inactive.
// No flight, transport, matchmaking, server or player session is started.
public static class NativeChartProbe
{
    private const BindingFlags Any = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;
    private static T Empty<T>() => (T)FormatterServices.GetUninitializedObject(typeof(T));
    private static void Set(object owner, string name, object value)
    {
        Type type = owner as Type ?? owner.GetType();
        for (Type t = type; t != null; t = t.BaseType)
        {
            var field = t.GetField(name, Any) ?? t.GetField("<" + name + ">k__BackingField", Any);
            if (field == null) continue;
            field.SetValue(owner is Type ? null : owner, value);
            return;
        }
        throw new MissingFieldException(type.FullName, name);
    }

    private sealed class Source : ITargetLockSource
    {
        public FlightScenePlayer Player { get; set; }
        public ushort TeamId => Player.TeamId;
    }

    private static void Check(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException(message);
    }

    private static int _messages;
    private static bool CaptureChat(int ownerId, byte[] messageBytes)
    {
        Check(ownerId == 1 && Encoding.UTF8.GetString(messageBytes) == "一号 ready", "Unexpected chat payload");
        ++_messages;
        return false;
    }

    private static void CheckChat(Assembly plugin, Harmony harmony, FlightSceneScript scene, FlightUIScript ui,
        FlightSceneNetworkScript room, NetworkObject record)
    {
        // Capture the actual UTF-8 payload at the RPC boundary. Nothing reaches a transport.
        var rpc = typeof(FlightSceneNetworkScript).GetMethod("SendChatMessageToAllClientsRpc", Any);
        harmony.Patch(rpc, prefix: new HarmonyMethod(typeof(NativeChartProbe).GetMethod(nameof(CaptureChat), Any)));
        harmony.CreateClassProcessor(plugin.GetType("SP2MissileOptimization.Map.ChartPointerHooks", true)).Patch();
        var game = Empty<GameRoot>();
        var settings = Empty<SettingsManager>();
        var play = Empty<GameSettings>();
        var multi = new MultiplayerSettings();
        multi.Initialize();
        Set(play, "Multiplayer", multi);
        Set(settings, "_gameplay", play);
        Set(game, "Settings", settings);
        Set(scene, "_flightUI", ui);
        Set(scene, "FlightSceneNetwork", room);
        Set(room, "_networkObjectCache", record);
        Set(record, "IsClientInitialized", true);
        var type = plugin.GetType("SP2MissileOptimization.Map.TacticalChart", true);
        var chart = FormatterServices.GetUninitializedObject(type);
        Set(chart, "_scene", scene);
        var current = type.GetProperty("RoomChat", Any);
        var open = type.GetMethod("OpenChat", Any);
        var submit = type.GetMethod("SendChat", Any);
        var previous = typeof(GameRoot).GetField("_instance", Any).GetValue(null);
        _messages = 0;
        try
        {
            Set(typeof(GameRoot), "_instance", game);
            Check(current.GetValue(chart) == null, "Single-player chat was enabled");
            Set(ui, "_multiplayerState", FlightUIScript.MultiplayerStateType.Client);
            Check(ReferenceEquals(current.GetValue(chart), room.ChatMessages), "Native chat unavailable");
            open.Invoke(chart, new object[] { room.ChatMessages });
            Set(chart, "_draft", "<b>一号</b> ready");
            submit.Invoke(chart, null);
            submit.Invoke(chart, null);
            Check(_messages == 1 && room.ChatMessages.Messages.Count == 0, "Duplicate send or simulated echo");
            Set(chart, "_draft", "cancelled");
            Set(record, "IsClientInitialized", false);
            submit.Invoke(chart, null);
            Check(_messages == 1 && (string)type.GetField("_draft", Any).GetValue(chart) == "", "Stale room send");
        }
        finally { Set(typeof(GameRoot), "_instance", previous); }
        Debug.Log("NATIVE_CHART verified chat sender, text, UTF-8, no echo and disconnect");
    }

    public static void Run(Assembly plugin)
    {
        var root = new GameObject("Inactive radar test");
        root.SetActive(false);
        var harmony = new Harmony("offline.sp2.chart");
        var previous = FlightSceneScript.Instance;
        try
        {
            T Create<T>() where T : Component
            {
                var entity = new GameObject(typeof(T).Name);
                entity.SetActive(false);
                entity.transform.SetParent(root.transform);
                var component = entity.AddComponent<T>();
                Check(component, "Cannot create " + typeof(T));
                return component;
            }
            var scene = Create<FlightSceneScript>();
            Set(typeof(FlightSceneScript), "Instance", scene);
            var manager = Create<TeamAggressionManager>();
            Set(scene, "TeamAggressionManager", manager);
            var levels = new Dictionary<int, AggressionLevel>();
            Set(manager, "_aggressionLevels", levels);
            foreach (var name in new[] { "_teamRanges", "_pendingAggressionLevelChanges", "_lockedAggressionLevels",
                "_allAggressionLevelChanges", "_defaultAggressionLevels" })
            {
                var field = typeof(TeamAggressionManager).GetField(name, Any);
                field.SetValue(manager, Activator.CreateInstance(field.FieldType));
            }
            var pending = (IList)typeof(TeamAggressionManager).GetField("_pendingAggressionLevelChanges", Any).GetValue(manager);
            var patch = plugin.GetType("SP2MissileOptimization.Map.ChartStandingPatch", true);
            harmony.CreateClassProcessor(patch).Patch();
            harmony.CreateClassProcessor(plugin.GetType("SP2MissileOptimization.Engagement.PlayerReputationPatch", true)).Patch();

            // These inactive records supply the owner identity read by the game's IsOwner property.
            var network = Create<NetworkManager>();
            var client = Create<ClientManager>();
            var simulatedOwner = Empty<NetworkConnection>();
            Set(network, "ClientManager", client);
            Set(simulatedOwner, "ClientId", 1);
            Set(simulatedOwner, "NetworkManager", network);
            Set(client, "Connection", simulatedOwner);
            var all = new List<FlightScenePlayer>();
            var local = new List<FlightScenePlayer>();
            var remote = new List<FlightScenePlayer>();
            Set(scene, "_allPlayers", all);
            Set(scene, "_localPlayers", local);
            Set(scene, "_remotePlayers", remote);
            FlightScenePlayer Pilot(ushort team, bool mine, bool npc)
            {
                var player = Empty<FlightScenePlayer>();
                var member = Create<NetworkPlayerScript>();
                var record = Create<NetworkObject>();
                Set(member, "_networkObjectCache", record);
                Set(record, "IsClientInitialized", mine);
                Set(member, "IsNPC", npc);
                Set(member, "IsLocal", mine);
                if (mine) Set(record, "_owner", simulatedOwner);
                Set(member, "_teamId", team);
                Set(player, "NetworkPlayer", member);
                Set(player, "TeamId", team);
                Check(member.IsOwner == mine, "Fixture ownership mismatch");
                all.Add(player);
                (mine ? local : remote).Add(player);
                var aircraft = Create<AircraftScript>();
                Set(aircraft, "_mainCockpit", Create<PartScript>());
                Set(aircraft, "Player", player);
                Set(aircraft, "RemoteAircraft", !mine);
                Set(player, "Aircraft", aircraft);
                var radar = Empty<TargetingSystem>();
                Set(radar, "_aircraft", aircraft);
                Set(radar, "TeamId", team);
                Set(radar, "_aggressionManager", manager);
                Set(radar, "_targets", new List<TrackedTarget>());
                Set(radar, "_targetsOutOfRange", new List<TrackedTarget>());
                Set(aircraft, "TargetingSystem", radar);
                return player;
            }
            PlayerTarget Contact(FlightScenePlayer player)
            {
                var target = Empty<PlayerTarget>();
                Set(target, "Player", player);
                target.TeamId = player.TeamId;
                target.Visible = true;
                return target;
            }
            void Mark(PlayerTarget target, AggressionLevel? choice) =>
                Check((bool)patch.GetMethod("Apply", Any).Invoke(null, new object[] { scene, target, choice }), "Mark rejected");

            var me = Pilot(15, true, false);
            Set(scene, "LocalPlayer", me);
            var wing = Pilot(15, true, true);
            var teammate = Pilot(15, false, false);
            var remoteAI = Pilot(15, false, true);
            var chosen = Contact(Pilot(16, false, false));
            var partner = Pilot(16, false, false);
            var opponentAI = Pilot(16, true, true);
            var outsider = Pilot(17, true, true);
            var own = Contact(me);
            var another = Contact(partner);
            var radarMe = me.Aircraft.TargetingSystem;
            var track = radarMe.AddTarget(another);
            var marked = radarMe.AddTarget(chosen);
            var independent = radarMe.AddTarget(Contact(outsider));
            var wingTrack = wing.Aircraft.TargetingSystem.AddTarget(chosen);
            var backward = opponentAI.Aircraft.TargetingSystem.AddTarget(own);
            var otherView = teammate.Aircraft.TargetingSystem.AddTarget(another);
            var otherAIView = remoteAI.Aircraft.TargetingSystem.AddTarget(chosen);
            var nonParty = outsider.Aircraft.TargetingSystem.AddTarget(own);
            var refresh = typeof(TargetingSystem).GetMethod("UpdateTargets", Any);
            var far = new TrackedTarget(Contact(partner));
            Set(radarMe, "_targetsOutOfRange", new List<TrackedTarget> { far });
            Check(!track.IsFriendly && !track.IsHostile, "Initial level");
            foreach (var level in new[] { AggressionLevel.Hostile, AggressionLevel.Friendly, AggressionLevel.Neutral })
            {
                levels[(15 << 16) | 16] = level == AggressionLevel.Hostile ? AggressionLevel.Neutral : AggressionLevel.Hostile;
                var native = manager.GetAggressionLevel(15, 16);
                Mark(level == AggressionLevel.Neutral ? Contact(opponentAI) : chosen, level);
                bool Updated() => track.AggressionLevel == level && marked.AggressionLevel == level &&
                    wingTrack.AggressionLevel == level && backward.AggressionLevel == level;
                Check(Updated(), "Existing targets were not updated immediately");
                Check(track.IsFriendly == (level == AggressionLevel.Friendly) &&
                    track.IsHostile == (level == AggressionLevel.Hostile), "Native flags");
                Check(radarMe.AddTarget(Contact(partner)).AggressionLevel == level, "New track");
                foreach (var pilot in all) refresh.Invoke(pilot.Aircraft.TargetingSystem, new object[] { .02f });
                Check(Updated() && far.AggressionLevel == level, "Radar refresh lost the local choice");
                Check(otherView.AggressionLevel == native && otherAIView.AggressionLevel == native &&
                    independent.AggressionLevel == AggressionLevel.Neutral && nonParty.AggressionLevel == AggressionLevel.Neutral,
                    "Standing leaked to another observer or team");
                var allies = new List<FlightScenePlayer>();
                var enemies = new List<FlightScenePlayer>();
                wing.GetAlliesAndEnemies(allies, enemies);
                Check(allies.Contains(partner) == (level == AggressionLevel.Friendly) &&
                    enemies.Contains(partner) == (level == AggressionLevel.Hostile), "AI roster");
                enemies.Clear();
                teammate.GetEnemies(enemies);
                Check(enemies.Contains(partner) == (native == AggressionLevel.Hostile), "Remote roster changed");
                if (level == AggressionLevel.Hostile)
                {
                    chosen.Alert(true, new Source { Player = wing }, wingTrack);
                    own.Alert(true, new Source { Player = opponentAI }, backward);
                }
                Check(pending.Count == 0 && manager.GetAggressionLevel(15, 16) == native, "Team write queued");
                Debug.Log("NATIVE_CHART checked local and remote targeting for " + level);
            }
            Mark(another, null);
            Check(track.IsHostile && marked.IsHostile && pending.Count == 0, "Default lost the latest native level");
            Mark(chosen, AggressionLevel.Friendly);
            var changed = typeof(FlightScenePlayer).GetMethod("OnTeamChanged", Any);
            changed.Invoke(me, new object[] { null, new TeamChangedEventArgs(15, 18) });
            changed.Invoke(me, new object[] { null, new TeamChangedEventArgs(18, 15) });
            refresh.Invoke(radarMe, new object[] { .02f });
            Check(track.IsHostile && pending.Count == 0, "Local team switch restored stale choices");
            CheckChat(plugin, harmony, scene, Create<FlightUIScript>(), Create<FlightSceneNetworkScript>(), Create<NetworkObject>());
        }
        finally
        {
            harmony.UnpatchSelf();
            Set(typeof(FlightSceneScript), "Instance", previous);
            UnityEngine.Object.DestroyImmediate(root);
        }
        Debug.Log("NATIVE_CHART_PASS");
    }
}
#endif
