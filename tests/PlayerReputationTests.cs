using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using Assets.Scripts.Craft;
using Assets.Scripts.Craft.Parts;
using Assets.Scripts.Flight.Events;
using Assets.Scripts.Flight;
using Assets.Scripts.Flight.Combat;
using Assets.Scripts.Flight.Combat.Teams;
using Assets.Scripts.Flight.WorldObjects.Combat.Targets;
using Assets.Scripts.Multiplayer;
using BepInEx.Configuration;
using HarmonyLib;
using SP2MissileOptimization.Engagement;
using SP2MissileOptimization.Map;

namespace Assets.Scripts.Flight
{
    internal sealed class FlightScenePlayer
    {
        public ushort TeamId { get; set; }
        internal bool IsUnloaded;
        internal NetworkPlayerScript NetworkPlayer = new NetworkPlayerScript();
        internal AircraftScript Aircraft;
        public void GetAlliesAndEnemies(List<FlightScenePlayer> allies, List<FlightScenePlayer> enemies) { }
    }
    internal sealed class FlightSceneScript
    {
        internal static FlightSceneScript Instance = new FlightSceneScript();
        internal UI.FlightUIScript FlightUI = new UI.FlightUIScript();
        internal FlightScenePlayer LocalPlayer = new FlightScenePlayer();
        internal FlightScenePlayer OtherPlayer;
        internal readonly List<FlightScenePlayer> AllPlayers = new List<FlightScenePlayer>();
        internal readonly List<FlightScenePlayer> LocalPlayers = new List<FlightScenePlayer>();
        internal FlightScenePlayer GetPlayer(int id) =>
            LocalPlayer?.NetworkPlayer.PlayerId == id ? LocalPlayer :
            OtherPlayer?.NetworkPlayer.PlayerId == id ? OtherPlayer : null;
        internal TeamAggressionManager TeamAggressionManager = new TeamAggressionManager();
    }
}
namespace Assets.Scripts.Flight.Events
{
    internal sealed class FlightScenePlayerEventArgs { internal FlightScenePlayer Player; }
}
namespace Assets.Scripts.Flight.Combat.Teams.Events
{
    internal sealed class TeamChangedEventArgs
    {
        internal ushort PreviousTeamId, NewTeamId;
    }
}
namespace Assets.Scripts.Flight.Combat.Teams
{
    internal enum AggressionLevel { Unknown, Hostile, Neutral, Friendly }
    internal sealed class TeamAggressionManager
    {
        internal AggressionLevel Level;
        internal int Changes;
        public AggressionLevel GetAggressionLevel(ushort a, ushort b) => Level;
        public ushort? GetTeamRangeId(ushort id) => 10;
        public void ResetAggressionLevels(ushort teamId, ushort? teamRangeId) { }
        public void SetAggressionLevel(ushort a, ushort b, AggressionLevel value)
        {
            Changes++;
            Level = value;
        }
    }
}
namespace Assets.Scripts.Flight.Combat
{
    internal interface ITargetLockSource { FlightScenePlayer Player { get; } }
    internal sealed class TrackedTarget
    {
        public Target Target;
        public AggressionLevel AggressionLevel;
        public bool IsFriendly => AggressionLevel == AggressionLevel.Friendly;
        public bool IsHostile => AggressionLevel == AggressionLevel.Hostile;
    }
    internal class Target { public ushort TeamId { get; set; } = 2; public bool IsDead; public bool Visible = true; }
    internal sealed class TargetingSystem
    {
        public AircraftScript Aircraft = new AircraftScript();
        public ushort TeamId = 1;
        public readonly List<TrackedTarget> Targets = new List<TrackedTarget>();
        public TrackedTarget AddTarget(Target target) => new TrackedTarget { Target = target };
    }
}
namespace Assets.Scripts.Multiplayer
{
    internal sealed class NetworkPlayerScript { internal int PlayerId; internal bool IsNPC, IsOwner; }
    internal sealed class NetworkAircraftScript
    {
        internal FlightScenePlayer Player;
        internal AircraftScript AircraftScript;
        public void DamagePart() { }
    }
    internal sealed class PlayerTarget : Target
    {
        internal FlightScenePlayer Player;
        internal void Alert(bool locked, ITargetLockSource source, TrackedTarget tracked) { }
    }
}
namespace Assets.Scripts.Craft
{
    internal sealed class AircraftScript
    {
        internal FlightScenePlayer Player;
        internal bool RemoteAircraft;
        internal TargetingSystem TargetingSystem;
        public void HandleExplosiveBlast(object parts, float a, float b, float c, object origin,
            AircraftScript owner, object others) { }
    }
}
namespace Assets.Scripts.Craft.Parts
{
    internal sealed class PartScript { internal AircraftScript Aircraft; public void OnDamaged() { } }
}
namespace Assets.Scripts.Flight.Explosions
{
    internal sealed class GeneralExplosionScript { public void Explode(AircraftScript owner) { } }
}
namespace Assets.Scripts.Flight.WorldObjects.Combat.Targets
{
    internal sealed class EnemyWeaponMissileTarget : Target { internal MissileScript Missile; }
    internal sealed class MissileScript { internal PartScript PartScript; }
}
namespace SP2MissileOptimization.Engagement
{
    internal static class AutoEngagement { internal static bool Enabled; }
}

internal sealed class PlayerReputationTests : ITargetLockSource
{
    public FlightScenePlayer Player { get; set; }
    private static void Check(bool valid, string description)
    {
        if (!valid) throw new Exception(description);
    }

    private static void VerifyReputation()
    {
        var scene = FlightSceneScript.Instance;
        var manager = scene.TeamAggressionManager;
        var setter = typeof(TeamAggressionManager).GetMethod("SetAggressionLevel");
        var before = new CodeInstruction(OpCodes.Nop);
        var after = new CodeInstruction(OpCodes.Ret);
        var code = PlayerReputationPatch.Transpiler(new[] { before,
            new CodeInstruction(OpCodes.Callvirt, setter), after }).ToArray();
        Check(code.Length == 4 && code[0] == before && code[3] == after &&
              code[1].opcode == OpCodes.Ldarg_2 && code[2].opcode == OpCodes.Call, "Unexpected reputation edit");
        var apply = (Action<TeamAggressionManager, ushort, ushort, AggressionLevel, ITargetLockSource>)
            ((MethodInfo)code[2].operand).CreateDelegate(typeof(Action<TeamAggressionManager, ushort, ushort,
                AggressionLevel, ITargetLockSource>));
        var local = new PlayerReputationTests { Player = scene.LocalPlayer };
        var other = new PlayerReputationTests { Player = new FlightScenePlayer() };
        foreach (bool auto in new[] { false, true })
        {
            EngagementSettings.SetAutoMode(auto);
            foreach (AggressionLevel initial in Enum.GetValues(typeof(AggressionLevel)))
            {
                manager.Level = initial;
                manager.Changes = 0;
                apply(manager, 2, 1, AggressionLevel.Hostile, local);
                apply(manager, 2, 1, AggressionLevel.Hostile, local);
                Check(manager.Changes == 0 && manager.Level == initial, "Changed local reputation");
                manager.SetAggressionLevel(2, 1, AggressionLevel.Hostile);
                Check(manager.Changes == 1 && manager.Level == AggressionLevel.Hostile, "Blocked independent change");
                apply(manager, 2, 1, AggressionLevel.Neutral, local);
                apply(manager, 2, 1, AggressionLevel.Hostile, other);
                Check(manager.Changes == 3 && manager.Level == AggressionLevel.Hostile, "Lost unrelated updates");
            }
        }
        local.Player.TeamId = 11;
        other.Player.TeamId = 12;
        other.Player.NetworkPlayer.IsNPC = other.Player.NetworkPlayer.IsOwner = true;
        var wing = new PlayerReputationTests { Player = new FlightScenePlayer { TeamId = 11 } };
        wing.Player.NetworkPlayer.IsNPC = wing.Player.NetworkPlayer.IsOwner = true;
        var contact = new PlayerTarget { TeamId = 12, Player = other.Player };
        ChartStanding.Set(local.Player, contact, AggressionLevel.Hostile);
        manager.Changes = 0;
        apply(manager, 12, 11, AggressionLevel.Hostile, wing);
        apply(manager, 11, 12, AggressionLevel.Hostile, other);
        Check(manager.Changes == 0, "AI lock exported a local choice.");
        apply(manager, 13, 11, AggressionLevel.Hostile, wing);
        other.Player.NetworkPlayer.IsOwner = false;
        apply(manager, 11, 12, AggressionLevel.Hostile, other);
        ChartStanding.Set(local.Player, contact, null);
        apply(manager, 12, 11, AggressionLevel.Hostile, wing);
        Check(manager.Changes == 3, "A remote or unrelated lock was suppressed.");
        Console.WriteLine("PASS local player reputation, AI alert isolation, mode changes, other players and independent updates");
    }

    private static void VerifyHitReputation()
    {
        var scene = FlightSceneScript.Instance;
        var manager = scene.TeamAggressionManager;
        var local = scene.LocalPlayer;
        local.TeamId = 11;
        local.NetworkPlayer.PlayerId = 100;
        var remote = scene.OtherPlayer = new FlightScenePlayer { TeamId = 12 };
        remote.NetworkPlayer.PlayerId = 200;
        var owner = local.Aircraft = new AircraftScript { Player = local };
        var other = remote.Aircraft = new AircraftScript { Player = remote };
        var recipient = new NetworkAircraftScript { Player = local, AircraftScript = owner };
        var third = new NetworkAircraftScript { Player = remote, AircraftScript = other };
        AggressionLevel Read(ushort from, ushort to)
        {
            var result = manager.Level;
            HitReputationPatch.ReadLocal(manager, from, to, ref result);
            return result;
        }
        var setter = typeof(TeamAggressionManager).GetMethod("SetAggressionLevel");
        var areaEvent = typeof(AircraftScript).GetMethod("HandleExplosiveBlast");
        var next = new CodeInstruction(OpCodes.Ret);
        var directCode = HitReputationPatch.DirectHit(new[] { new CodeInstruction(OpCodes.Callvirt, setter), next }).ToArray();
        Check(directCode.Length == 3 && directCode[0].opcode == OpCodes.Ldarg_S && (byte)directCode[0].operand == 1 &&
              directCode[1].opcode == OpCodes.Call && directCode[2] == next, "Direct event changed");
        var direct = (Action<TeamAggressionManager, ushort, ushort, AggressionLevel, int?>)
            ((MethodInfo)directCode[1].operand).CreateDelegate(typeof(Action<TeamAggressionManager, ushort, ushort, AggressionLevel, int?>));
        var part = new CodeInstruction(OpCodes.Callvirt, typeof(PartScript).GetMethod("OnDamaged"));
        var incoming = HitReputationPatch.ReceivedHit(new[] { part, next }).ToArray();
        Check(incoming.Length == 6 && incoming[0] == part && incoming[1].opcode == OpCodes.Ldarg_0 &&
              incoming[2].opcode == OpCodes.Ldarg_2 && (byte)incoming[3].operand == 4 &&
              incoming[4].opcode == OpCodes.Call && incoming[5] == next, "Incoming event changed");
        var receive = (Action<NetworkAircraftScript, int?, float>)((MethodInfo)incoming[4].operand)
            .CreateDelegate(typeof(Action<NetworkAircraftScript, int?, float>));
        var areaCode = HitReputationPatch.AreaHit(new[] { new CodeInstruction(OpCodes.Callvirt, setter), next }, areaEvent).ToArray();
        Check(areaCode.Length == 3 && areaCode[0].opcode == OpCodes.Ldarg_S && (byte)areaCode[0].operand == 6 &&
              areaCode[1].opcode == OpCodes.Call && areaCode[2] == next, "Area event changed");
        var area = (Action<TeamAggressionManager, ushort, ushort, AggressionLevel, AircraftScript>)
            ((MethodInfo)areaCode[1].operand).CreateDelegate(typeof(Action<TeamAggressionManager, ushort, ushort, AggressionLevel, AircraftScript>));
        foreach (bool auto in new[] { false, true })
        {
            EngagementSettings.SetAutoMode(auto);
            foreach (AggressionLevel initial in Enum.GetValues(typeof(AggressionLevel)))
            {
                manager.Level = initial;
                manager.Changes = 0;
                direct(manager, 12, 11, AggressionLevel.Hostile, 100);
                HitReputationPatch.EnterShell(owner, out var previous);
                try
                {
                    area(manager, 11, 12, AggressionLevel.Hostile, owner);
                    HitReputationPatch.EnterShell(other, out var nested);
                    try { area(manager, 12, 11, AggressionLevel.Hostile, other); }
                    finally { HitReputationPatch.ExitShell(nested); }
                    area(manager, 11, 12, AggressionLevel.Hostile, owner);
                    var expected = initial == AggressionLevel.Neutral ? AggressionLevel.Hostile : initial;
                    Check(manager.Changes == 0 && Read(11, 12) == expected && Read(12, 11) == initial,
                        "Shell direction or unrelated relationship changed");
                    HitReputationPatch.ResetLocal(manager, 11, null);
                    area(manager, 12, 11, AggressionLevel.Hostile, other);
                    area(manager, 11, 12, AggressionLevel.Neutral, owner);
                    Check(manager.Changes == 2 && manager.Level == AggressionLevel.Neutral, "Unrelated area event lost");
                }
                finally { HitReputationPatch.ExitShell(previous); }
                area(manager, 11, 12, AggressionLevel.Hostile, owner);
                Check(manager.Changes == 3 && manager.Level == AggressionLevel.Hostile, "Leaked shell context");
                direct(manager, 12, 11, AggressionLevel.Friendly, 100);
                Check(manager.Changes == 4 && manager.Level == AggressionLevel.Friendly, "Independent change lost");
                direct(manager, 13, 12, AggressionLevel.Hostile, 200);
                Check(manager.Changes == 5 && manager.Level == AggressionLevel.Hostile, "Other player's change lost");
            }
            manager.Level = AggressionLevel.Neutral;
            manager.Changes = 0;
            receive(third, 200, 1f);
            receive(recipient, 100, 1f);
            receive(recipient, null, 1f);
            receive(recipient, 999, 1f);
            receive(recipient, 200, 0f);
            remote.NetworkPlayer.IsNPC = true;
            receive(recipient, 200, 1f);
            remote.NetworkPlayer.IsNPC = false;
            Check(Read(11, 12) == AggressionLevel.Neutral, "False incoming record");
            receive(recipient, 200, 1f);
            receive(recipient, 200, 1f);
            direct(manager, 12, 11, AggressionLevel.Hostile, 100);
            Check(Read(11, 12) == AggressionLevel.Hostile && Read(12, 11) == AggressionLevel.Neutral &&
                  Read(11, 13) == AggressionLevel.Neutral && manager.Changes == 0, "Wrong direct hit direction");
            HitReputationPatch.NativeUpdate(manager, (11 << 16) | 13);
            Check(Read(11, 12) == AggressionLevel.Hostile, "Unrelated update removed incoming record");
            HitReputationPatch.NativeUpdate(manager, (11 << 16) | 12);
            Check(Read(11, 12) == AggressionLevel.Neutral, "Server update ignored");
            receive(recipient, 200, 1f);
            HitReputationPatch.PlayerLeft(manager, new FlightScenePlayerEventArgs { Player = remote });
            Check(Read(11, 12) == AggressionLevel.Neutral, "Player left");
            receive(recipient, 200, 1f);
            HitReputationPatch.ResetLocal(manager, 11, 10);
            Check(Read(11, 12) == AggressionLevel.Neutral, "Team reset");
        }
        Console.WriteLine("PASS outgoing, incoming, nested and unrelated events, both modes, sync, resets and player departure");
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void Run(string path)
    {
        var config = new ConfigFile(path, true);
        EngagementSettings.Bind(config);
        VerifyReputation();
        VerifyHitReputation();
        ChartStandingTests.Run();
        var ui = new EngagementPreferences(config);
        var flags = new[] { ui.HostilePlayers, ui.HostileMissiles, ui.NeutralPlayers, ui.NeutralMissiles };
        var own = new TargetingSystem();
        var player = new PlayerTarget();
        var marker = new EnemyWeaponMissileTarget();
        var manager = FlightSceneScript.Instance.TeamAggressionManager;
        for (int mask = 0; mask < 16; mask++)
        {
            for (int i = 0; i < flags.Length; i++) flags[i].Value = (mask & (1 << i)) != 0;
            foreach (AggressionLevel side in Enum.GetValues(typeof(AggressionLevel)))
            {
                manager.Level = side;
                int bit = side == AggressionLevel.Hostile ? 1 : side == AggressionLevel.Neutral ? 4 : 0;
                Check(EngagementSettings.Allows(player, own) == ((mask & bit) != 0), "Wrong player preference");
                Check(EngagementSettings.Allows(marker, own) == ((mask & (bit * 2)) != 0), "Wrong marker preference");
                Check(!EngagementSettings.Allows(new Target(), own), "Unknown category included");
            }
        }
        manager.Level = AggressionLevel.Hostile;
        manager.Changes = 0;
        var local = FlightSceneScript.Instance.LocalPlayer;
        own.TeamId = local.TeamId;
        var owner = player.Player = new FlightScenePlayer { TeamId = player.TeamId };
        marker.Missile = new MissileScript { PartScript = new PartScript { Aircraft = new AircraftScript { Player = owner } } };
        Check(ChartStanding.Set(local, player, AggressionLevel.Friendly) &&
            !EngagementSettings.Allows(player, own) && !EngagementSettings.Allows(marker, own),
            "Friendly pilot and missile excluded together");
        Check(ChartStanding.Set(local, player, AggressionLevel.Neutral) &&
            EngagementSettings.Allows(player, own) && EngagementSettings.Allows(marker, own),
            "Neutral pilot and missile follow solo rules");
        manager.Level = AggressionLevel.Neutral;
        Assets.Scripts.Game.Instance.NetworkGameManager.SteamLobbyManager.IsInLobby = true;
        Check(ChartStanding.Set(local, player, AggressionLevel.Hostile) &&
            EngagementSettings.ProtectedPlayer(player, own) && !EngagementSettings.Allows(player, own) &&
            EngagementSettings.Allows(marker, own), "Local hostile designation cannot lift room protection");
        Assets.Scripts.Game.Instance.NetworkGameManager.SteamLobbyManager.IsInLobby = false;
        owner.IsUnloaded = true;
        Check(!ChartStanding.Choice(local, marker).HasValue && manager.Changes == 0, "No room writes or stale marks");
        player.IsDead = true;
        Check(!EngagementSettings.Allows(player, own) && !EngagementSettings.Allows(null, own), "Invalid entry included");
        Console.WriteLine("PASS all 16 live preference combinations, friendly, unknown and unavailable entries");
    }

    public static void Main(string[] dirs)
    {
        AppDomain.CurrentDomain.AssemblyResolve += (s, e) => {
            var file = new AssemblyName(e.Name).Name + ".dll";
            var found = dirs.Select(d => Path.Combine(d, file)).FirstOrDefault(File.Exists);
            return found == null ? null : Assembly.LoadFrom(found);
        };
        string path = Path.Combine(Path.GetTempPath(), "sp2-reputation-" + Guid.NewGuid().ToString("N") + ".cfg");
        try { Run(path); } finally { File.Delete(path); }
    }
}
