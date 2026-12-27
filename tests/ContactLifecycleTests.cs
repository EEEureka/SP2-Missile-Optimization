using System;
using System.Collections.Generic;
using System.Reflection;
using Assets.Scripts.Craft.Parts.Modifiers.Weapons;
using Assets.Scripts.Flight;
using Assets.Scripts.Flight.Combat;
using Assets.Scripts.Flight.WorldObjects.Combat.Targets;
using SP2MissileOptimization.Engagement;

namespace SP2MissileOptimization
{
    internal static class ContactLifecycleTests
    {
        private static readonly TargetRegistry Registry = FlightSceneScript.Instance.TargetRegistry;
        private static readonly MethodInfo Notify = typeof(WeaponRadarTargetFirePatch)
            .GetMethod("Postfix", BindingFlags.Static | BindingFlags.NonPublic);
        private static readonly MethodInfo Tick = typeof(ExplosiveWeaponBaseOnUpdatePatch)
            .GetMethod("Prefix", BindingFlags.Static | BindingFlags.NonPublic);
        private static int _passed, _failed;

        private static void Check(bool ok, string name)
        {
            if (ok) { _passed++; return; }
            _failed++;
            Console.WriteLine("FAIL " + name);
        }

        private static void TestOrder(bool remote, bool fired, bool launched, bool notified)
        {
            var m = new MissileScript { Fired = fired, Launched = launched };
            m.PartScript.Aircraft.RemoteAircraft = remote;
            var owner = m.PartScript.Aircraft.Player = new FlightScenePlayer();
            var id = (remote ? "remote" : "local") + $" fired={fired} launched={launched} event={notified}";
            using (var reader = new TargetLifecycle(FlightSceneScript.Instance))
            {
                int added = 0, removed = 0;
                reader.Registered += t => added++;
                reader.Removed += t => removed++;
                if (notified) Notify.Invoke(null, new object[] { m });
                Tick.Invoke(null, new object[] { m });
                int expected = notified || fired || launched ? 1 : 0;
                Check(Registry.Targets.Count == expected && added == expected, "initial " + id);
                if (Registry.Targets.Count == 1)
                {
                    var original = Registry.Targets[0] as EnemyWeaponMissileTarget;
                    Check(original != null && original.Missile == m, "object identity " + id);
                    m.Fired = m.Launched = false;
                    WeaponRadarTargetRegistry.CleanupDeadTargets();
                    var buffer = new List<Target>();
                    reader.ReadTargets(buffer);
                    Check(buffer.Count == 1 && buffer[0] == original, "retain in reader " + id);
#if !HISTORICAL
                    m.PartScript.Aircraft.Player = null;
                    Check((original as Map.ILaunchOwner)?.LaunchPlayer == owner, "ejection preserves owner " + id);
                    Check(WeaponTargetValidity.IsLiveMissile(original), "shared validity " + id);
#endif
                    m.Fired = true;
                    Notify.Invoke(null, new object[] { m });
                    Tick.Invoke(null, new object[] { m });
                    Check(added == 1 && Registry.Targets.Count == 1 && Registry.Targets[0] == original,
                        "duplicate notification " + id);
                    m.NotifyEnd();
                    m.NotifyEnd();
                    Check(removed == 1 && Registry.Targets.Count == 0, "single removal " + id);
                }
                WeaponRadarTargetRegistry.ClearAll();
            }
        }

        private static void TestInvalidation(string reason, Action<MissileScript> invalidate)
        {
            var m = new MissileScript { Fired = true };
            Notify.Invoke(null, new object[] { m });
            invalidate(m);
#if !HISTORICAL
            Check(!WeaponTargetValidity.IsLiveMissile((EnemyWeaponMissileTarget)Registry.Targets[0]),
                "reader excludes " + reason);
#endif
            WeaponRadarTargetRegistry.CleanupDeadTargets();
            Check(Registry.Targets.Count == 0, "cleanup " + reason);
            Notify.Invoke(null, new object[] { m });
            Check(Registry.Targets.Count == 0, "no new entry " + reason);
            WeaponRadarTargetRegistry.ClearAll();
        }

        public static int Main()
        {
            for (int i = 0; i < 16; i++)
                TestOrder((i & 1) != 0, (i & 2) != 0, (i & 4) != 0, (i & 8) != 0);

            TestInvalidation("destroyed", m => m.IsDestroyed = true);
            TestInvalidation("no body", m => m.PartScript.Body = null);
            TestInvalidation("no rigid body", m => m.PartScript.Body.RigidBody = null);
            TestInvalidation("inactive", m => m.PartScript.gameObject.activeInHierarchy = false);
            TestInvalidation("no object", m => m.PartScript.gameObject = null);
            TestInvalidation("no part", m => m.PartScript = null);
            var orphan = new MissileScript { Fired = true };
            orphan.PartScript.Aircraft = null;
            Notify.Invoke(null, new object[] { orphan });
            Check(Registry.Targets.Count == 0, "missing owner");
            Notify.Invoke(null, new object[] { new MissileScript { Fired = true } });
            Registry.Targets[0].IsDead = true;
            WeaponRadarTargetRegistry.CleanupDeadTargets();
            Check(Registry.Targets.Count == 0, "dead target");
#if !HISTORICAL
            var bomb = new BombScript();
            Notify.Invoke(null, new object[] { bomb });
            Check(Registry.Targets.Count == 0, "bomb retains separate rule");
            bomb.Fired = true;
            Tick.Invoke(null, new object[] { bomb });
            Check(Registry.Targets.Count == 1 && Registry.Targets[0] is EnemyWeaponBombTarget, "bomb registration");
            Check(Registry.Targets[0].Name == "Bomb", "missing bomb name fallback");
            bomb.Detonated = true;
            WeaponRadarTargetRegistry.CleanupDeadTargets();
            Check(Registry.Targets.Count == 0, "bomb cleanup");
            using (var reader = new TargetLifecycle(FlightSceneScript.Instance))
            {
                int events = 0;
                reader.Registered += t => events++;
                reader.Removed += t => events++;
                reader.Died += t => events++;
                var buffer = new List<Target>();
                var relay = MissileRelayHost.Instance = new MissileRelayHost();
                var remote = new BombScript { Launched = true, CustomName = "  Sample  " };
                remote.PartScript.Aircraft.RemoteAircraft = true;
                Tick.Invoke(null, new object[] { remote });
                Tick.Invoke(null, new object[] { remote });
                Check(Registry.Targets.Count == 1 && relay.BombSamples == 2, "observe detached proxy every tick without duplicate registration");
                Check(Registry.Targets[0].Name == "Bomb · Sample" && Registry.Targets[0].TeamId == remote.PartScript.Aircraft.TeamId,
                    "bomb label and team follow the same convention as missiles");
                var first = Registry.Targets[0];
                remote.PartScript.Body.RigidBody = new object();
                Tick.Invoke(null, new object[] { remote });
                Check(Registry.Targets.Count == 1 && Registry.Targets[0] != first &&
                    ((EnemyWeaponBombTarget)Registry.Targets[0]).RigidBody == remote.PartScript.Body.RigidBody,
                    "registration follows replacement rigid body");
                reader.ReadTargets(buffer);
                Check(buffer.Count == 0, "automatic snapshot excludes bombs");
                remote.PartScript = null;
                WeaponRadarTargetRegistry.CleanupDeadTargets();
                Check(Registry.Targets.Count == 0 && events == 0, "missing bomb part cleaned without automatic events");
                var local = new BombScript { Launched = true };
                Tick.Invoke(null, new object[] { local });
                Check(Registry.Targets.Count == 0 && relay.BombSamples == 3, "local detached debris is not a fired bomb");
                local.Fired = true;
                Notify.Invoke(null, new object[] { local });
                reader.ReadTargets(buffer);
                Check(Registry.Targets.Count == 1 && buffer.Count == 0 && events == 0, "manual-only local bomb");
                WeaponRadarTargetRegistry.ClearAll();
                MissileRelayHost.Instance = null;
            }
#endif
            Console.WriteLine($"Contact lifecycle: {_passed} passed, {_failed} failed");
            return _failed == 0 ? 0 : 1;
        }
    }
}
