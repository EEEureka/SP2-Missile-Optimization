using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using Assets.Scripts.Craft;
using Assets.Scripts.Craft.Parts.Modifiers.Weapons;
using Assets.Scripts.Flight;
using Assets.Scripts.Flight.Combat;
using Assets.Scripts.Flight.WorldObjects.Combat.Targets;
using Assets.Scripts.Multiplayer;
using Assets.Scripts.Flight.Combat.Teams;
using SP2MissileOptimization.Map;
using Mode = Assets.Scripts.Flight.UI.FlightUIScript.MultiplayerStateType;

namespace SP2MissileOptimization.Engagement
{
    internal static class SceneSessionTests
    {
        private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
        private static int _checks;
        private static void Check(bool ok, string message)
        {
            if (!ok) throw new InvalidOperationException(message);
            _checks++;
        }

        private static T Field<T>(object value, string field) =>
            (T)value.GetType().GetField(field, Private).GetValue(value);

        private static void Invoke(AutoEngagementHost host, string method) =>
            typeof(AutoEngagementHost).GetMethod(method, Private).Invoke(host, null);

        private sealed class Session : IDisposable
        {
            internal readonly AutoEngagementHost Host = new AutoEngagementHost();
            internal FlightSceneScript Scene => FlightSceneScript.Instance;
            internal TargetRegistry Registry => Scene.TargetRegistry;
            internal EngagementController Controller => Field<EngagementController>(Host, "_controller");
            private long _next = 1;

            internal Session()
            {
                Assets.Scripts.Game.Instance = new Assets.Scripts.Game();
                var config = new BepInEx.Configuration.ConfigFile();
                var settings = new EngagementPreferences(config);
                settings.NeutralPlayers.Value = settings.HostilePlayers.Value = true;
                settings.NeutralMissiles.Value = settings.HostileMissiles.Value = true;
                EngagementSettings.Bind(config);
                FlightSceneScript.Instance = new FlightSceneScript();
                PauseManager.Paused = false;
                AutoEngagement.Active = true;
                Invoke(Host, "Awake");
                Tick(0);
            }

            internal void Tick(float time)
            {
                if (Scene != null) Scene.FlightSceneNetwork.PhysicsTime = time;
                Invoke(Host, "Update");
            }

            // Seed state directly. The fixture never needs a mounted object or an execution step.
            internal EngagementTarget Seed(OodaState state, MissileScript item, bool withRecord = true,
                Target target = null)
            {
                if (target == null) target = new PlayerTarget();
                Registry.Add(target);
                if (!TargetIdentity.TryBuild(target, out var identity)) throw new InvalidOperationException();
                var entry = new EngagementTarget(target, identity) { State = state, Ticket = _next++, Missile = item };
                Host.Engagements.Add(target, entry);
                if (!withRecord) return entry;
                var group = new MissileWeaponSystem();
                var type = typeof(EngagementController).GetNestedType("Assignment", BindingFlags.NonPublic);
                var record = Activator.CreateInstance(type, true);
                type.GetField("Ticket", Private).SetValue(record, entry.Ticket);
                type.GetField("Target", Private).SetValue(record, target);
                type.GetField("Missile", Private).SetValue(record, item);
                type.GetField("Group", Private).SetValue(record, group);
                Field<IDictionary>(Controller, "_assignments").Add(entry.Ticket, record);
                if (state == OodaState.Queued)
                {
                    var queue = new WeaponChannel();
                    if (!queue.Enqueue(entry.Ticket, 0, 0, 0)) throw new InvalidOperationException("Fixture queue failed");
                    Field<IDictionary>(Controller, "_channels").Add(group, queue);
                    Field<IDictionary>(Controller, "_reserved").Add(item, entry.Ticket);
                }
                return entry;
            }

            public void Dispose()
            {
                var registry = Scene?.TargetRegistry;
                Invoke(Host, "OnDestroy");
                Check(AutoEngagementHost.Instance == null && (registry == null || registry.Subscribers == 0),
                    "Host destruction must release registry subscriptions and the instance");
                FlightSceneScript.Instance = null;
                PauseManager.Paused = AutoEngagement.Active = false;
            }
        }

        private static bool Empty(EngagementController controller) =>
            controller.AssignmentCount == 0 && Field<IDictionary>(controller, "_reserved").Count == 0 &&
            Field<IDictionary>(controller, "_channels").Count == 0;

        private static void QuietSession()
        {
            using (var s = new Session())
            {
                var current = s.Seed(OodaState.InFlight, new MissileScript());
                var queued = s.Seed(OodaState.Queued, new MissileScript());
                s.Seed(OodaState.InFlight, new MissileScript { IsDestroyed = true });
                s.Seed(OodaState.InFlight, new MissileScript { Detonated = true });
                s.Seed(OodaState.InFlight, null);
                s.Seed(OodaState.InFlight, new MissileScript(), false);
                var wrongOwner = s.Seed(OodaState.InFlight, new MissileScript());
                wrongOwner.Ticket = current.Ticket;
                var extra = new PlayerTarget();
                s.Registry.Add(extra);
                var channels = Field<Dictionary<MissileWeaponSystem, WeaponChannel>>(s.Controller, "_channels");
                var reserved = Field<IDictionary>(s.Controller, "_reserved");
                Check(reserved.Count == 1 && channels.Count == 1, "Expected a reservation before mode change");
                s.Host.Radar.Mode = TargetingSystem.TargetingSystemMode.Off;
                s.Host.Radar.Active = false;
                s.Tick(1);
                Check(s.Host.Count == 1 && s.Host.Find(current.Target) == current && s.Controller.IsInFlight(current),
                    "Only an existing record with matching identity, ticket and live object may remain");
                Check(s.Controller.AssignmentCount == 1 && reserved.Count == 0 && s.Host.Find(queued.Target) == null,
                    "Pending records and reservations survived the mode change");
                foreach (var queue in channels.Values) Check(queue.Count == 0, "The pending queue was not drained");
                Check(s.Registry.Reads == 0 && s.Host.Find(extra) == null && current.Observations == 1,
                    "Quiet mode should update only the retained session without scanning the registry");
                s.Tick(1);
                s.Tick(0.5f);
                Check(current.Observations == 1, "Repeated or earlier simulation time advanced the session");
                PauseManager.Paused = true;
                s.Tick(2);
                Check(current.Observations == 1 && s.Host.Count == 1, "Pause must freeze the session");
                PauseManager.Paused = false;
                s.Tick(2);
                Check(current.Observations == 2, "Resume should process the previously paused time once");
                s.Registry.Remove(current.Target);
                s.Tick(3);
                Check(!current.Target.IsDead && s.Host.Count == 0 && s.Controller.AssignmentCount == 0,
                    "Unregistering a live object must end its session even in quiet mode");
                s.Tick(4);
                Check(s.Registry.Reads == 0 && s.Host.Count == 0, "Quiet mode admitted a new registry entry");
                s.Host.Radar.Mode = TargetingSystem.TargetingSystemMode.On;
                s.Host.Radar.Active = true;
                s.Tick(5);
                Check(s.Registry.Reads == 1 && s.Host.Find(extra) != null && s.Host.Find(queued.Target) != queued,
                    "Leaving quiet mode must create fresh records from the current registry");
            }
        }

        private static void PausedUnregistration()
        {
            using (var s = new Session())
            {
                var queued = s.Seed(OodaState.Queued, new MissileScript());
                PauseManager.Paused = true;
                s.Tick(1);
                s.Registry.Remove(queued.Target);
                s.Tick(2);
                Check(s.Registry.Reads == 0 && s.Host.Count == 1 && s.Controller.AssignmentCount == 1,
                    "A paused snapshot changed before resume");
                PauseManager.Paused = false;
                s.Tick(2);
                Check(!queued.Target.IsDead && s.Host.Count == 0 && s.Controller.AssignmentCount == 0 &&
                    Field<IDictionary>(s.Controller, "_reserved").Count == 0, "Unregister did not release the reservation");
                var reads = s.Registry.Reads;
                s.Tick(2);
                Check(reads > 0 && s.Registry.Reads == reads, "Duplicate update read the registry twice");
            }
        }

        private static void ResetBoundaries()
        {
            using (var s = new Session())
            {
                PauseManager.Paused = true;
                s.Seed(OodaState.Queued, new MissileScript());
                s.Seed(OodaState.InFlight, new MissileScript());
                AutoEngagement.Active = false;
                s.Tick(1);
                Check(s.Host.Count == 0 && Empty(s.Controller), "Manual mode must release session ownership even when paused");
                s.Host.SuspendAll();
                Check(Empty(s.Controller), "Repeated suspension should be harmless");
                AutoEngagement.Active = true;
                s.Seed(OodaState.Queued, new MissileScript());
                s.Scene.LocalPlayer.Aircraft = new AircraftScript();
                s.Tick(1);
                Check(s.Host.Count == 0 && Empty(s.Controller) && s.Host.Radar == s.Scene.LocalPlayer.Aircraft.TargetingSystem,
                    "Vehicle replacement leaked the previous state");
                s.Seed(OodaState.Queued, new MissileScript());
                var previous = s.Controller;
                var oldRegistry = s.Registry;
                s.Scene.TargetRegistry = new TargetRegistry();
                s.Tick(1);
                Check(oldRegistry.Subscribers == 0 && s.Registry.Subscribers == 1 && Empty(previous) &&
                    previous != s.Controller && s.Host.Count == 0, "Registry replacement failed to detach the previous session");
                s.Seed(OodaState.Queued, new MissileScript());
                previous = s.Controller;
                oldRegistry = s.Registry;
                FlightSceneScript.Instance = new FlightSceneScript();
                s.Tick(1);
                Check(Empty(previous) && oldRegistry.Subscribers == 0 && s.Registry.Subscribers == 1 &&
                    s.Host.Count == 0 && Empty(s.Controller), "Scene replacement leaked reservations or event listeners");
                s.Seed(OodaState.Queued, new MissileScript());
                previous = s.Controller;
                oldRegistry = s.Registry;
                FlightSceneScript.Instance = null;
                s.Tick(1);
                Check(!s.Host.IsRunning && Empty(previous) && oldRegistry.Subscribers == 0 && s.Host.Count == 0,
                    "Scene removal left active state");
            }
        }

        private static void WeaponRules()
        {
            using (var s = new Session())
            {
                var radar = s.Host.Radar;
                var target = s.Seed(OodaState.Track, null, false);
                target.Motion.Confidence = ConfidenceTier.Reliable;
                MissileWeaponSystem Add(string name, WeaponFunction role, float range)
                {
                    var group = new MissileWeaponSystem { WeaponPartName = name, WeaponFunction = role };
                    var item = new MissileScript { MaxRange = range, Function = role, Seeker = new MissileScript() };
                    group.Weapons.Add(new WeaponPart { Weapon = item });
                    radar.WeaponSystems.Add(group);
                    return group;
                }
                MissileWeaponSystem Pick()
                {
                    var args = new object[] { radar, target, 1f, null, null };
                    var method = typeof(EngagementController).GetMethod("TryPickMissile", Private);
                    bool picked = (bool)method.Invoke(s.Controller, args);
                    Check(picked == (args[3] != null && args[4] != null), "Inconsistent pick result");
                    return (MissileWeaponSystem)args[4];
                }
                var ground = Add("Ground", WeaponFunction.AirToSurface, 5);
                var shortRange = Add("HHQ9B", WeaponFunction.AirToAir, 10);
                var shared = Add("Shared", WeaponFunction.MultiRole, 15);
                var longRange = Add("HHQ9C", WeaponFunction.AirToAir, 20);
                var air = EngagementSettings.Preferences.WeaponsFor("055", false);
                var surface = EngagementSettings.Preferences.WeaponsFor("055", true);
                var names = new List<string> { "HHQ9B", "Shared", "HHQ9C" };
                Check(Pick() == shortRange, "Default air mode picked a surface-only group");
                air.Toggle("HHQ9B", names);
                Check(Pick() == shared, "Disabled short-range group won selection");
                var mixed = (MissileScript)shared.Weapons[0].Weapon;
                mixed.Function = WeaponFunction.AirToSurface;
                Check(Pick() == longRange, "A mixed group supplied a missile with the wrong role");
                mixed.Function = WeaponFunction.MultiRole;
                air.Toggle("Shared", names);
                air.Toggle("HHQ9C", names);
                Check(Pick() == null, "Empty air list allowed a launch");
                radar.Mode = TargetingSystem.TargetingSystemMode.AirToGround;
                Check(Pick() == ground, "Air restrictions leaked into surface mode");
                surface.Toggle("Ground", new List<string> { "Ground", "Shared" });
                Check(Pick() == shared, "Multi-role group was lost after switching modes");
                radar.Mode = TargetingSystem.TargetingSystemMode.Off;
                Check(Pick() == null, "Silent radar acquired a weapon");
            }
            foreach (string stage in new[] { "TrackTicket", "Launch" })
            using (var s = new Session())
            {
                var entry = s.Seed(OodaState.Queued, new MissileScript());
                var live = s.Seed(OodaState.InFlight, new MissileScript());
                var rules = EngagementSettings.Preferences.WeaponsFor("055", false);
                rules.Toggle("fixture", new List<string> { "fixture" });
                var args = stage == "TrackTicket" ? new object[] { entry, 1f } : new object[] { s.Host.Radar, 1f, .1f };
                typeof(EngagementController).GetMethod(stage, Private).Invoke(s.Controller, args);
                typeof(EngagementController).GetMethod("TrackTicket", Private).Invoke(s.Controller, new object[] { live, 1f });
                Check(entry.Ticket == 0 && Field<IDictionary>(s.Controller, "_reserved").Count == 0 &&
                    s.Controller.AssignmentCount == 1 && live.Ticket != 0 && live.State == OodaState.InFlight,
                    stage + " must revoke a disabled queue entry while preserving in-flight attempts");
            }
            Console.WriteLine("PASS auto missile filters, mixed groups, queued cancellation and launch recheck");
        }

        private static void ReceiptAndTimeout()
        {
            using (var s = new Session())
            {
                var entry = s.Seed(OodaState.Queued, new MissileScript());
                var channels = Field<Dictionary<MissileWeaponSystem, WeaponChannel>>(s.Controller, "_channels");
                var reserved = Field<IDictionary>(s.Controller, "_reserved");
                entry.ObserveOnly = true;
                s.Tick(1);
                foreach (var queue in channels.Values)
                    Check(!queue.HasSubmission && queue.Count == 0, "Rejected task left the queue busy");
                Check(entry.Ticket == 0 && reserved.Count == 0 && s.Controller.AssignmentCount == 0,
                    "Rejected task kept its reservation or assignment");

                var pending = s.Seed(OodaState.Queued, new MissileScript());
                var task = Field<IDictionary>(s.Controller, "_assignments")[pending.Ticket];
                task.GetType().GetField("BlockedSince", Private).SetValue(task, 2f);
                foreach (var queue in channels.Values) queue.Suspend(pending.Ticket, 40);
                s.Tick(10);
                Check(pending.Ticket == 0 && reserved.Count == 0 && s.Controller.AssignmentCount == 0 &&
                    pending.HoldUntil > 10, "The blocked task failed to expire or was immediately retried");
            }
        }

        private static void EndDuringSilence()
        {
            using (var s = new Session())
            {
                var item = new MissileScript();
                s.Seed(OodaState.InFlight, item);
                s.Host.Radar.Mode = TargetingSystem.TargetingSystemMode.Off;
                s.Tick(1);
                item.IsDestroyed = true;
                s.Tick(2);
                Check(s.Host.Count == 0 && s.Controller.AssignmentCount == 0 && s.Registry.Reads == 0,
                    "Quiet mode must stop following a completed task without admitting a replacement");
            }
        }

        private static void ExceptionalExit()
        {
            using (var s = new Session())
            {
                var entry = s.Seed(OodaState.Queued, new MissileScript());
                bool caught = false;
                // The fixture raises an exception at the external callback boundary.
                try { s.Tick(1); }
                catch (TargetInvocationException ex) when (ex.InnerException is InvalidOperationException)
                {
                    caught = true;
                }
                var channels = Field<Dictionary<MissileWeaponSystem, WeaponChannel>>(s.Controller, "_channels");
                Check(caught && entry.Ticket == 0 && Field<IDictionary>(s.Controller, "_reserved").Count == 0 &&
                    s.Controller.AssignmentCount == 0, "Exception left an owner or reservation");
                foreach (var queue in channels.Values)
                    Check(!queue.HasSubmission && queue.Count == 0, "Exception left the queue busy");
            }
        }

        private static void ReusedPlayer()
        {
            using (var s = new Session())
            {
                var player = new PlayerTarget();
                player.Player.Aircraft.NetworkAircraft = new NetworkAircraftScript { PlayerId = 1, NetworkSpawnId = 20 };
                s.Seed(OodaState.InFlight, new MissileScript(), true, player);
                s.Host.Radar.Mode = TargetingSystem.TargetingSystemMode.Off;
                s.Tick(1);
                player.Player.Aircraft.NetworkAircraft.NetworkSpawnId++;
                s.Tick(2);
                Check(s.Host.Count == 0 && s.Controller.AssignmentCount == 0, "A reused player kept the previous session");
            }
        }

        private static void NeutralPlayerRestrictions()
        {
            using (var s = new Session())
            {
                var neutral = new PlayerTarget();
                var hostile = new PlayerTarget { TeamId = 2 };
                var neutralMissile = new EnemyWeaponMissileTarget();
                var hostileMissile = new EnemyWeaponMissileTarget { TeamId = 2 };
                var ui = s.Scene.FlightUI;
                foreach (Mode mode in new[] { Mode.SinglePlayer, Mode.Server, Mode.Client })
                {
                    ui.MultiplayerState = mode;
                    Check(EngagementSettings.Allows(neutral, s.Host.Radar) == (mode == Mode.SinglePlayer),
                        "Neutral player admission in " + mode);
                    Check(EngagementSettings.Allows(hostile, s.Host.Radar) &&
                        EngagementSettings.Allows(neutralMissile, s.Host.Radar) &&
                        EngagementSettings.Allows(hostileMissile, s.Host.Radar) &&
                        !EngagementSettings.Allows(new EnemyWeaponBombTarget(), s.Host.Radar), "Other options in " + mode);
                }
                s.Scene.FlightUI = null;
                Check(!EngagementSettings.NeutralPlayersAvailable, "Missing UI must not allow neutral players");
                s.Scene.FlightUI = ui;
                ui.MultiplayerState = Mode.SinglePlayer;
                var network = Assets.Scripts.Game.Instance.NetworkGameManager;
                network.LocalPlayer = new object();
                Check(!EngagementSettings.NeutralPlayersAvailable, "Network startup before UI refresh");
                network.LocalPlayer = null;
                network.RemotePlayers.Add(new object());
                Check(!EngagementSettings.NeutralPlayersAvailable, "Remote player before UI refresh");
                network.RemotePlayers.Clear();
                s.Seed(OodaState.Queued, new MissileScript(), target: neutral);
                s.Registry.Add(hostile);
                network.SteamLobbyManager.IsInLobby = true;
                Check(!EngagementSettings.NeutralPlayersAvailable && s.Host.Find(neutral) == null,
                    "An empty Steam lobby must invalidate existing neutral player records immediately");
                s.Tick(1);
                Check(s.Host.Count == 1 && s.Host.Find(hostile) != null && s.Controller.AssignmentCount == 0 &&
                    Field<IDictionary>(s.Controller, "_reserved").Count == 0 &&
                    !Field<List<Target>>(s.Host, "_targets").Contains(neutral), "Neutral player survived online admission");
                network.SteamLobbyManager.IsInLobby = false;
                ui.MultiplayerState = Mode.Client;
                hostile.TeamId = 0;
                s.Tick(2);
                Check(s.Host.Count == 0, "A player who became neutral stayed in online tracking");
                ui.MultiplayerState = Mode.SinglePlayer;
                s.Tick(3);
                Check(s.Host.Count == 2 && s.Host.Find(neutral) != null, "Returning to solo must restore saved preferences");
            }
            using (var s = new Session())
            {
                var current = s.Seed(OodaState.InFlight, new MissileScript());
                s.Host.Radar.Mode = TargetingSystem.TargetingSystemMode.Off;
                s.Tick(1);
                s.Scene.FlightUI.MultiplayerState = Mode.Server;
                s.Tick(2);
                Check(current.Observations == 1 && s.Host.Count == 0 && s.Controller.AssignmentCount == 0 && s.Registry.Reads == 0,
                    "Quiet mode retained a protected player or scanned the registry");
            }
            Console.WriteLine("PASS offline, host, client, empty lobby, transitions, reputation, queued state and EMCON");
        }

        private static void ReclassifyQueuedContacts()
        {
            using (var s = new Session())
            {
                s.Scene.LocalPlayer.TeamId = s.Host.Radar.TeamId = 1;
                var pilot = new PlayerTarget { TeamId = 2 };
                pilot.Player.TeamId = 2;
                pilot.Player.Aircraft.Player = pilot.Player;
                var weapon = new EnemyWeaponMissileTarget { TeamId = 2, Missile = new MissileScript {
                    PartScript = new Assets.Scripts.Craft.Parts.PartScript { Aircraft = pilot.Player.Aircraft } } };
                s.Seed(OodaState.Queued, new MissileScript(), target: pilot);
                s.Seed(OodaState.Queued, new MissileScript(), target: weapon);
                Check(s.Host.Find(pilot) != null && s.Host.Find(weapon) != null && s.Controller.AssignmentCount == 2,
                    "Queued contacts missing before reclassification");
                Check(ChartStanding.Set(s.Scene.LocalPlayer, pilot, AggressionLevel.Friendly) &&
                    s.Host.Find(pilot) == null && s.Host.Find(weapon) == null,
                    "A newly friendly contact remained eligible before the next update");
                s.Tick(1);
                Check(s.Host.Count == 0 && s.Controller.AssignmentCount == 0 &&
                    Field<IDictionary>(s.Controller, "_reserved").Count == 0,
                    "Reclassification left a pending task or reservation");
            }
        }

        public static void Main()
        {
            WeaponRules();
            ReclassifyQueuedContacts();
            NeutralPlayerRestrictions();
            ExceptionalExit();
            EndDuringSilence();
            ReceiptAndTimeout();
            ReusedPlayer();
            QuietSession();
            PausedUnregistration();
            ResetBoundaries();
            Console.WriteLine("PASS scene session lifecycle checks: " + _checks);
        }
    }
}
