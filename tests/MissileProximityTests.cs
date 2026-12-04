using System;
using System.Reflection;
using System.Reflection.Emit;
using Assets.Scripts.Craft.Parts.Modifiers.Weapons;
using Assets.Scripts.Flight.Combat;
using HarmonyLib;
using UnityEngine;

namespace SP2MissileOptimization
{
    internal static class MissileProximityTests
    {
        private sealed class Pass
        {
            internal readonly MissileScript Missile = new MissileScript();
            internal readonly Rigidbody Body = new Rigidbody { linearVelocity = new Vector3(0, 0, 2040) };
            internal Pass()
            {
                Missile.BindBody(Body);
                Missile.CurrentTarget.Target.Velocity = new Vector3(0, 0, -250);
            }
            internal bool Sample(Vector3 relative, float dt = 0.02f)
            {
                Missile.TimeSinceLaunch += dt;
                Time.deltaTime = 0.02f;
                Missile.PStats.ToTargetDistance = Missile.Stats.ToTargetDistance;
                Missile.Stats.ToTargetDistance = relative.magnitude;
                Body.position = Missile.CurrentTarget.Target.Position - relative;
                return Missile.CheckProximityDetonation();
            }
        }

        internal static void Run(Action<bool, string> check)
        {
            Vector3 closest;
            check(MissileProximityMath.TryClosestPass(new Vector3(0, 0, 20), new Vector3(0, 0, -25.8f), 1, 10, out closest),
                "completed 45.8m step detects crossing with both endpoints beyond fuze radius");
            check(closest.sqrMagnitude < 0.0001f, "closest approach is at the crossing, not the current missile position");
            check(!MissileProximityMath.TryClosestPass(new Vector3(0, 0, 30), new Vector3(0, 0, 15), 1, 10, out closest),
                "approaching path outside radius does not trigger predicted detonation");
            check(!MissileProximityMath.TryClosestPass(new Vector3(0, 0, -15), new Vector3(0, 0, -30), 1, 10, out closest),
                "already receding path does not invent an earlier crossing");
            check(!MissileProximityMath.TryClosestPass(new Vector3(10, 0, 20), new Vector3(10, 0, -25.8f), 1, 10, out closest),
                "strict native outer radius preserved at 10m");
            check(MissileProximityMath.TryClosestPass(new Vector3(1, 0, 20), new Vector3(1, 0, -25.8f), 1, 0, out closest),
                "inclusive native inner radius preserved at 1m");
            check(!MissileProximityMath.TryClosestPass(new Vector3(0, 0, 20), new Vector3(0, 0, -25.8f), 0, 0, out closest),
                "disabled fuze radii remain disabled");
            check(!MissileProximityMath.TryClosestPass(new Vector3(float.NaN, 0, 20), new Vector3(0, 0, -25), 1, 10, out closest),
                "invalid samples cannot produce a swept hit");
            check(!MissileProximityMath.TryClosestPass(Vector3.forward, Vector3.forward, 1, 10, out closest),
                "stationary segment cannot produce a swept hit");

            Plugin.MissileGuidance.Value = MissileGuidanceMode.Native;
            var native = new Pass();
            check(!native.Sample(new Vector3(0, 0, 20)) && !native.Sample(new Vector3(0, 0, -25.8f)),
                "native selector retains original high-speed crossing behavior");
            Plugin.MissileGuidance.Value = MissileGuidanceMode.ProportionalNavigation;
            var swept = new Pass();
            check(!swept.Sample(new Vector3(3, 0, 20)) && swept.Sample(new Vector3(3, 0, -25.8f)),
                "real Harmony postfix detects a 3m near miss inside the original 10m fuze");
            Vector3 bodyBefore = swept.Body.position;
            swept.Missile.OnExplode();
            check((swept.Missile.TargetExplosionPosition - new Vector3(-3, 0, 0)).magnitude < 0.001f,
                "targeted explosion uses closest relative offset in target current frame");
            check((swept.Body.position - bodyBefore).sqrMagnitude == 0 && swept.Missile.ExplosionCalls == 1,
                "corrected explosion neither teleports body nor duplicates native explosion");
            swept.Missile.OnExplode();
            check((swept.Missile.TargetExplosionPosition - bodyBefore).magnitude < 0.001f,
                "pending corrected position is consumed once");
            var world = new Pass(); world.Missile.TargetedExplosion = false;
            world.Sample(new Vector3(0, 2, 20));
            world.Missile.CurrentTarget.Target.Position = new Vector3(1000, 500, -3000);
            check(world.Sample(new Vector3(0, 2, -25.8f)), "relative samples survive common floating-origin translation");
            world.Missile.OnExplode();
            check((world.Missile.WorldExplosionPosition - new Vector3(1000, 498, -3000)).magnitude < 0.001f,
                "world explosion also uses translated closest point");

            var nativeHit = new Pass(); nativeHit.Sample(new Vector3(0, 0, 30));
            check(nativeHit.Sample(new Vector3(0, 0, 0.5f)), "native inner-radius hit remains effective");
            nativeHit.Missile.OnExplode();
            check((nativeHit.Missile.TargetExplosionPosition - nativeHit.Body.position).magnitude < 0.001f,
                "original successful native hits retain original explosion position");

            foreach (string guard in new[] { "gap", "target", "teleport", "unguided", "remote", "dead", "unfired", "unlocked", "detonated", "native" }) {
                Plugin.MissileGuidance.Value = MissileGuidanceMode.ProportionalNavigation;
                var f = new Pass();
                f.Sample(new Vector3(0, 0, guard == "teleport" ? 1000 : 20));
                switch (guard) {
                    case "target": f.Missile.CurrentTarget.Target = new Target(); break;
                    case "unguided": f.Missile.Modifier.Seeker = SeekerType.Unguided; break;
                    case "remote": f.Missile.PartScript.Aircraft.RemoteAircraft = true; break;
                    case "dead": f.Missile.CurrentTarget.Target.IsDead = true; break;
                    case "unfired": f.Missile.Fired = false; break;
                    case "unlocked": f.Missile.IsLocked = false; break;
                    case "detonated": f.Missile.Detonated = true; break;
                    case "native": Plugin.MissileGuidance.Value = MissileGuidanceMode.Native; break;
                }
                check(!f.Sample(new Vector3(0, 0, -25.8f), guard == "gap" ? 0.1f : 0.02f),
                    "swept trigger rejects invalid history/unsupported state: " + guard);
            }
            Plugin.MissileGuidance.Value = MissileGuidanceMode.ProportionalNavigation;
            var mode = new Pass(); mode.Sample(new Vector3(0, 0, 20)); mode.Sample(new Vector3(0, 0, -25.8f));
            Plugin.MissileGuidance.Value = MissileGuidanceMode.Native;
            mode.Missile.OnExplode();
            check((mode.Missile.TargetExplosionPosition - mode.Body.position).magnitude < 0.001f,
                "native mode cannot use an earlier pending PN explosion position");
            Plugin.MissileGuidance.Value = MissileGuidanceMode.ProportionalNavigation;

            TestMissileInterceptDispatch(check);

            // Scan the arrival phase across one complete 20ms step at the saved
            // 2040m/s missile maximum and an approaching 250m/s target.
            int oldHits = 0, newHits = 0;
            for (int phase = 1; phase < 100; phase++) {
                float z = 45.8f * phase / 100;
                var f = new Pass();
                bool first = f.Sample(new Vector3(0, 0, z));
                bool second = f.Sample(new Vector3(0, 0, z - 45.8f));
                bool nativeFirst = z <= 1;
                bool nativeSecond = 45.8f - z <= 1 || (45.8f - z < 10 && 45.8f - z > z);
                if (nativeFirst || nativeSecond) oldHits++;
                if (first || second) newHits++;
                check(first || second, "continuous proximity covers valid head-on crossing phase " + phase);
                var miss = new Pass(); miss.Sample(new Vector3(10.1f, 0, z));
                check(!miss.Sample(new Vector3(10.1f, 0, z - 45.8f)), "phase scan keeps outside-radius miss " + phase);
            }
            Console.WriteLine($"FUZE: synthetic 99-phase scan, native detected {oldHits}/99, continuous detected {newHits}/99; outside-radius cases rejected.");

            var poseBody = new Rigidbody { IndependentPhysicsPose = true };
            poseBody.position = new Vector3(1, 2, 3);
            poseBody.rotation = Quaternion.Euler(0, 90, 0);
            poseBody.transform.position = new Vector3(1000, 2000, 3000);
            poseBody.transform.rotation = Quaternion.Euler(90, 0, 0);
            Vector3 mount = new Vector3(0.2f, 0.4f, 2);
            var thrust = new Transform { position = poseBody.transform.position + poseBody.transform.rotation * mount,
                rotation = poseBody.transform.rotation };
            Vector3 position, forward;
            check(MissilePhysicsPose.TryGet(poseBody, thrust, out position, out forward), "mounted thrust physical pose reconstructed");
            check((position - (poseBody.position + poseBody.rotation * mount)).magnitude < 0.001f &&
                (forward - poseBody.rotation * Vector3.forward).magnitude < 0.001f,
                "rendered translation/rotation excluded while preserving thrust mount offset");
            bool rejected = false;
            try { AccessTools.Method(typeof(MissileProximityPatch), "ExplosionPositionTranspiler").Invoke(null,
                new object[] { new[] { new CodeInstruction(OpCodes.Ret) } }); }
            catch (TargetInvocationException e) { rejected = e.InnerException is InvalidOperationException; }
            check(rejected, "unknown explosion layout rejected explicitly");
        }

        private static void TestMissileInterceptDispatch(Action<bool, string> check)
        {
            var lobby = Assets.Scripts.Game.Instance.NetworkGameManager.SteamLobbyManager;
            foreach (string variant in new[] { "crossing", "inner", "otherClient", "inLobby", "guest", "remoteRound",
                                               "unfiredRound", "changedTarget", "disabledMode", "wide", "nested" })
            {
                var f = new Pass();
                f.Missile.TargetedExplosion = false;
                var target = new Assets.Scripts.Flight.WorldObjects.Combat.Targets.EnemyWeaponMissileTarget();
                target.Velocity = new Vector3(0, 0, -1360);
                f.Body.linearVelocity = -target.Velocity;
                f.Missile.CurrentTarget.Target = target;
                Assets.Scripts.Flight.FlightSceneScript.Instance = f.Missile.Scene;
                var net = f.Missile.Scene.FlightSceneNetwork;
                if (variant == "otherClient") net.ServerManager.Clients.Add(1);
                if (variant == "guest") net.IsHostStarted = false;
                lobby.IsInLobby = variant == "inLobby";
                target.Missile.Fired = variant != "unfiredRound";
                target.Missile.PartScript.Aircraft.RemoteAircraft = variant == "remoteRound";
                f.Missile.Modifier.ProximityDetonationRangeMin = f.Missile.Modifier.ProximityDetonationRangeMax = 7;
                float lateral = variant == "wide" ? 7.1f : 3;
                f.Sample(new Vector3(lateral, 0, 32));
                bool hit = f.Sample(new Vector3(lateral, 0, variant == "inner" ? 2 : -22.4f));
                check(hit == (variant != "wide"), "Mach 8 fuze result: " + variant);
                if (variant == "changedTarget") f.Missile.CurrentTarget.Target = new Target();
                if (variant == "disabledMode") Plugin.MissileGuidance.Value = MissileGuidanceMode.Native;
                if (variant == "nested")
                    net.OnImmediate = () => net.CreateExplosion(new Assets.Scripts.Flight.CreateExplosionInfo());
                if (hit) f.Missile.OnExplode();
                bool immediate = variant == "crossing" || variant == "inner" || variant == "nested";
                check(net.Immediate == (immediate ? 1 : 0) && net.Queued == (hit && (!immediate || variant == "nested") ? 1 : 0),
                    "only eligible solo missile hits dispatch once immediately: " + variant);
                Plugin.MissileGuidance.Value = MissileGuidanceMode.ProportionalNavigation;
                lobby.IsInLobby = false;
            }
        }
    }
}
