using System;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using Assets.Scripts.Craft.Parts.Modifiers.Weapons;
using HarmonyLib;
using UnityEngine;

namespace SP2MissileOptimization
{
    internal static class MissileGuidanceTests
    {
        private static int assertions;
        private sealed class Flight
        {
            internal readonly MissileScript Missile = new MissileScript();
            internal readonly Rigidbody Body = new Rigidbody { linearVelocity = new Vector3(0, 0, 200) };
            internal readonly MissileScript.FrameStats Stats = new MissileScript.FrameStats { Speed = 200, AdjustedTargetAngles = new Vector3(0, -30, 0) };
            internal readonly MissileScript.FrameStats Previous = new MissileScript.FrameStats { Speed = 200 };
            internal readonly MissileFlightPhysicsLegacy Physics;
            internal Flight(float delay = 0)
            {
                Missile.Modifier.GuidanceActivationDelay = delay;
                Missile.CurrentTarget.Target.Position = new Vector3(400, 0, 3000);
                Missile.CurrentTarget.Target.Velocity = new Vector3(100, 0, 0);
                Physics = new MissileFlightPhysicsLegacy(Missile, Body.transform);
            }
            [MethodImpl(MethodImplOptions.NoInlining)]
            internal void Tick(bool locked = true, float dt = 0.02f)
            {
                Time.deltaTime = dt;
                Previous.Speed = Stats.Speed;
                Stats.Speed = Body.linearVelocity.magnitude;
                Physics.UpdatePhysics(locked, Body, Stats, Previous, dt);
            }
        }

        public static int Main(string[] args)
        {
            AppDomain.CurrentDomain.AssemblyResolve += (s, e) => {
                string path = Path.Combine(args[0], new AssemblyName(e.Name).Name + ".dll");
                return File.Exists(path) ? Assembly.LoadFrom(path) : null;
            };
            try { Run(args.Length > 1 && args[1] != "-" ? args[1] : null, args.Length > 2 ? args[2] : null); Console.WriteLine("PASS: " + assertions + " missile assertions (production patches + native source + real Harmony)."); return 0; }
            catch (Exception e) { Console.Error.WriteLine(e); return 1; }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void Run(string recordedLaunchCsv, string loftSideViewCsv)
        {
            TestMath();
            var baseline = new Flight(); baseline.Tick();
            var harmony = new Harmony("local.sp2.missile-guidance.tests");
            try
            {
                harmony.PatchAll(Assembly.GetExecutingAssembly());
                Plugin.GuidanceInstalled = false;
                var native = new Flight(); native.Tick();
                Near(native.Body.linearVelocity, baseline.Body.linearVelocity, 0.00001f, "native mode keeps original velocity result");
                Near(native.Body.transform.forward, baseline.Body.transform.forward, 0.00001f, "native mode keeps original attitude");
                Plugin.GuidanceInstalled = true;
                var pn = new Flight(); pn.Tick();
                Check(pn.Body.linearVelocity.x > 0 && native.Body.linearVelocity.x < 0, "PN branch is not the native lead-angle branch");
                Check(pn.Body.ForceCalls == 1 && native.Body.ForceCalls == 1, "native propulsion executes exactly once in both modes");

                foreach (SeekerType seeker in Enum.GetValues(typeof(SeekerType)))
                {
                    var f = new Flight(); f.Missile.Modifier.Seeker = seeker; f.Tick();
                    Check(seeker == SeekerType.Unguided ? f.Body.linearVelocity.x < 0 : f.Body.linearVelocity.x > 0,
                        "all seeker types handled, unguided not overridden: " + seeker);
                }
                var noLock = new Flight(); noLock.Tick(false);
                Check(noLock.Body.linearVelocity.x == 0, "no PN steering without a valid lock");
                var unfired = new Flight(); unfired.Missile.Fired = false; unfired.Tick();
                Check(unfired.Missile.FreeFallCalls == 1 && unfired.Body.ForceCalls == 0, "unfired path untouched");
                var remote = new Flight(); remote.Missile.PartScript.Aircraft.RemoteAircraft = true; remote.Tick();
                Near(remote.Body.linearVelocity, baseline.Body.linearVelocity, 0.00001f, "remote simulation not overridden");

                var live = new Flight(0.12f);
                var target = live.Missile.CurrentTarget;
                for (int i = 0; i < 4; i++) {
                    Plugin.GuidanceInstalled = i % 2 != 0;
                    live.Tick();
                }
                float delay = (float)AccessTools.Field(typeof(MissileFlightPhysicsLegacy), "_guidanceDelay").GetValue(live.Physics);
                Near(delay, 0.04f, 0.00001f, "installation gate preserves native guidance countdown");
                Check(live.Body.linearVelocity.x == 0, "neither mode bypasses guidance delay");
                Check(ReferenceEquals(target, live.Missile.CurrentTarget) && live.Missile.FuelRemaining == 3.5f,
                    "installation gate does not reset target or fuel state");
                Check(live.Body.ForceCalls == 4, "installation gate does not duplicate or suppress propulsion");

                live = new Flight();
                Plugin.GuidanceInstalled = false; live.Tick();
                Vector3 beforeSwitch = live.Body.linearVelocity;
                Plugin.GuidanceInstalled = true; live.Tick();
                Check(live.Body.linearVelocity.x > beforeSwitch.x, "existing airborne missile changes steering next tick");
                var expectedNative = new Flight();
                expectedNative.Body.rotation = live.Body.rotation;
                expectedNative.Body.linearVelocity = live.Body.linearVelocity;
                Plugin.GuidanceInstalled = false;
                live.Tick(); expectedNative.Tick();
                Near(live.Body.linearVelocity, expectedNative.Body.linearVelocity, 0.00001f, "inactive patch restores original native computation");

                var limiter = new Flight(); limiter.Body.linearVelocity = new Vector3(0, 0, 600);
                Plugin.GuidanceInstalled = false; limiter.Tick();
                AccessTools.Field(typeof(MissileFlightPhysicsLegacy), "_maxSpeedReached").SetValue(limiter.Physics, true);
                Plugin.GuidanceInstalled = true; limiter.Tick();
                Check((bool)AccessTools.Field(typeof(MissileFlightPhysicsLegacy), "_maxSpeedReached").GetValue(limiter.Physics),
                    "native max-speed-reached state survives the patch gate");
                Near(limiter.Body.linearVelocity.magnitude, 600, 0.01f, "native speed limiter continues after PN steering");

                var weak = new Flight(); weak.Missile.Modifier.MaxHeadingAngleAdjustmentRate = 1; weak.Missile.Modifier.MaxThrustVectoringRate = 0;
                weak.Missile.Modifier.MaxVelocityAngleAdjustmentRate = 300; weak.Tick();
                Check(Angle(Vector3.forward, weak.Body.linearVelocity) <= 1f / 3 * 0.02f + 0.001f, "heading cap constrains actual path, not just appearance");
                var slowPath = new Flight(); slowPath.Missile.Modifier.MaxHeadingAngleAdjustmentRate = 1000;
                slowPath.Missile.Modifier.MaxVelocityAngleAdjustmentRate = 1; slowPath.Tick();
                Check(Angle(Vector3.forward, slowPath.Body.linearVelocity) <= 1f / 3 * 0.02f + 0.001f, "path rate cap respected");
                var zero = new Flight(); zero.Missile.Modifier.MaxHeadingAngleAdjustmentRate = 0;
                zero.Missile.Modifier.MaxVelocityAngleAdjustmentRate = 0; zero.Missile.Modifier.MaxThrustVectoringRate = 0; zero.Tick();
                Near(zero.Body.linearVelocity, new Vector3(0, 0, 200), 0.00001f, "zero native limits are not promoted to artificial minimums");

                var invalid = new Flight(); invalid.Missile.CurrentTarget.Target.Velocity = new Vector3(float.NaN, 0, 0); invalid.Tick();
                Check(MissileGuidanceMath.IsFinite(invalid.Body.linearVelocity), "bad target data cannot introduce NaN velocity");
                var atRest = new Flight(); atRest.Body.linearVelocity = Vector3.zero; atRest.Tick();
                Check(atRest.Body.linearVelocity.sqrMagnitude == 0, "guidance does not create velocity at rest");
                var vectoring = new Flight(); vectoring.Missile.Modifier.MaxHeadingAngleAdjustmentRate = 0;
                vectoring.Missile.Modifier.MaxThrustVectoringRate = 30; vectoring.Tick();
                Check(vectoring.Body.linearVelocity.x > 0, "powered vectoring can orient a zero-aerodynamic-heading missile");
                var exhausted = new Flight(); exhausted.Missile.Modifier.MaxHeadingAngleAdjustmentRate = 0;
                exhausted.Missile.Modifier.MaxThrustVectoringRate = 30; exhausted.Missile.OutOfFuel = true; exhausted.Tick();
                Near(exhausted.Body.transform.forward, Vector3.forward, 0.00001f, "exhausted engine provides no vectoring");
                Check(exhausted.Body.ForceCalls == 0, "fuel-exhausted native propulsion still skipped");
                TestAuthoredLoftSideView(loftSideViewCsv);

                var gravity = new Flight(); gravity.Body.useGravity = true;
                gravity.Missile.CurrentTarget.Target.Position = new Vector3(0, 0, 3000);
                gravity.Missile.CurrentTarget.Target.Velocity = Vector3.zero; gravity.Tick();
                Check(gravity.Body.linearVelocity.y > 0, "enabled gravity receives bounded lateral compensation");
                for (int i = 0; i < 100; i++) {
                    Plugin.GuidanceInstalled = i % 2 != 0;
                    live.Tick();
                }
                Check(MissileGuidanceMath.IsFinite(live.Body.linearVelocity), "repeated installation-gate transitions remain finite");

                Plugin.GuidanceInstalled = true;
                TestSmallAngleSteering();
                if (recordedLaunchCsv != null) TestRecordedLaunchConditions(recordedLaunchCsv);
                TestPoweredLaunch();
                TestCoastGravity();
                SimulateIntercept(0.01f); SimulateIntercept(0.02f); SimulateIntercept(0.04f);
                PnHeadOnProbe.Run(Check);
                MissileProximityTests.Run(Check);
                MissileTargetLockTests.Run(Check);
                TestInvalidLayout();
            }
            finally { harmony.UnpatchSelf(); }
        }

        private static void TestMath()
        {
            var l = MissileGuidanceMath.GetLimits(300, 300, 60, 30, 20, true);
            Near(l.HeadingDegreesPerSecond, 80, 0.0001f, "vectoring added only to nose cap");
            Near(l.LateralAcceleration, 157.0796f, 0.001f, "degree-rate to lateral acceleration conversion");
            var coast = MissileGuidanceMath.GetLimits(300, 300, 60, 30, 20, false);
            Near(coast.HeadingDegreesPerSecond, 60, 0.0001f, "fuel exhaustion removes vectoring");
            Near(coast.VelocityRadiansPerSecond, l.VelocityRadiansPerSecond, 0.00001f, "vectoring does not secretly add path Gs");
            var low = MissileGuidanceMath.GetLimits(30, 300, 60, 30, 20, true);
            Near(low.HeadingDegreesPerSecond, 38, 0.0001f, "native minimum 0.3 speed factor");
            Near(low.VelocityRadiansPerSecond, l.VelocityRadiansPerSecond * 0.3f, 0.00001f, "native path speed scaling");
            Vector3 velocity = new Vector3(0, 0, 300), position = new Vector3(0, 0, 3000);
            var right = MissileGuidanceMath.DesiredDirection(velocity, position, new Vector3(100, 0, 0), Vector3.zero, 0.02f, l);
            var left = MissileGuidanceMath.DesiredDirection(velocity, position, new Vector3(-100, 0, 0), Vector3.zero, 0.02f, l);
            Check(right.x > 0 && left.x < 0, "PN sign follows target transverse motion");
            Near(right.x, -left.x, 0.00001f, "left/right symmetry");
            // A 1 m/s lateral target velocity stays below the turn limit.
            // Extract the actual gain from the commanded turn with a 300 m/s closing speed.
            foreach (var sample in new[] { (Range: 60f, Gain: 4f), (Range: 75f, Gain: 4f),
                (Range: 168.75f, Gain: 4.15625f), (Range: 450f, Gain: 5f), (Range: 900f, Gain: 5f) })
            {
                var direction = MissileGuidanceMath.DesiredDirection(velocity, Vector3.forward * sample.Range,
                    Vector3.right, Vector3.zero, 0.02f, l);
                float measuredGain = (float)Math.Atan2(direction.x, direction.z) * sample.Range / 0.02f;
                Near(measuredGain, sample.Gain, 0.0001f, "scheduled PN gain at " + sample.Range / 300f + "s");
            }
            var fasterClosure = MissileGuidanceMath.DesiredDirection(velocity, Vector3.forward * 450f,
                new Vector3(1, 0, -1500), Vector3.zero, 0.02f, l);
            Near((float)Math.Atan2(fasterClosure.x, fasterClosure.z) * 450f / (6f * 0.02f), 4f, 0.0001f,
                "same range falls in terminal band at higher closing speed");
            var collinear = MissileGuidanceMath.DesiredDirection(velocity, position, Vector3.zero, Vector3.zero, 0.02f, l);
            Near(collinear, Vector3.forward, 0.00001f, "zero LOS rate commands straight flight");
            var outrunning = MissileGuidanceMath.DesiredDirection(velocity, position, new Vector3(0, 0, 500), Vector3.zero, 0.02f, l);
            Near(outrunning, Vector3.forward, 0.00001f, "faster target directly ahead does not trigger arbitrary recovery turn");
            var demand = MissileGuidanceMath.DesiredDirection(velocity, new Vector3(100, 0, 100), new Vector3(10000, 0, 0), new Vector3(0, 10000, 0), 0.02f, l);
            Check(Angle(Vector3.forward, demand) <= 30 * 0.02f + 0.001f, "combined guidance/bias shares one path budget");
            var behind = MissileGuidanceMath.DesiredDirection(velocity, new Vector3(0, 0, -100), Vector3.zero, Vector3.zero, 0.02f, l);
            Check(MissileGuidanceMath.IsFinite(behind) && Angle(Vector3.forward, behind) > 0, "head-on receding geometry has bounded capture recovery");
            Check(MissileGuidanceMath.DesiredDirection(velocity, Vector3.zero, Vector3.zero, Vector3.zero, 0.02f, l).z > 0.99f, "zero range has no division singularity");
            Check(MissileGuidanceMath.DesiredDirection(velocity, position, Vector3.zero, Vector3.zero, 0, l).sqrMagnitude == 0, "zero dt ignored");
            var loft = MissileGuidanceMath.LoftBias(Vector3.zero, new Vector3(0, 0, 8000), velocity, 8000, 0, 0.5f);
            Check(loft.y > 0, "positive loft produces climb bias");
            Check(MissileGuidanceMath.LoftBias(Vector3.zero, new Vector3(0, 0, 1800), velocity, 8000, 0, 0.5f).sqrMagnitude == 0,
                "loft fully retires by native terminal distance");
            Check(MissileGuidanceMath.LoftBias(Vector3.zero, new Vector3(0, 0, 8000), velocity, 8000, 0, 0).sqrMagnitude == 0, "zero loft remains pure PN");
            var shiftedLoft = MissileGuidanceMath.LoftBias(new Vector3(1000, 500, 3000), new Vector3(1000, 500, 11000), velocity, 8000, 500, 0.5f);
            Near(shiftedLoft, loft, 0.00001f, "loft is invariant under floating-origin translation");
        }

        private static void TestPoweredLaunch()
        {
            const float dt = 0.02f;
            foreach (float releaseVerticalSpeed in new[] { 0f, -5f })
            {
                var f = new Flight();
                f.Body.useGravity = true;
                f.Body.mass = 0.394f;
                f.Body.rotation = Quaternion.Euler(-0.303f, 0f, 0f);
                f.Body.linearVelocity = new Vector3(0f, releaseVerticalSpeed, 0f);
                f.Missile.Modifier.MaxSpeed = 1361.16f;
                f.Missile.Modifier.MaxForwardThrustForce = 12000f;
                f.Missile.Modifier.MaxHeadingAngleAdjustmentRate = 120f;
                f.Missile.Modifier.MaxVelocityAngleAdjustmentRate = 120f;
                f.Missile.Modifier.MaxThrustVectoringRate = 120f;
                f.Missile.CurrentTarget.Target.Position = new Vector3(0f, 0f, 1500f);
                f.Missile.CurrentTarget.Target.Velocity = new Vector3(0f, 0f, -650f);
                float minHeight = 0f;
                for (int i = 0; i < 60; i++)
                {
                    f.Tick(true, dt);
                    f.Body.linearVelocity += Physics.gravity * dt;
                    f.Body.position += f.Body.linearVelocity * dt;
                    f.Missile.CurrentTarget.Target.Position += f.Missile.CurrentTarget.Target.Velocity * dt;
                    minHeight = Math.Min(minHeight, f.Body.position.y);
                }
                Console.WriteLine($"LAUNCH: initial vertical speed {releaseVerticalSpeed:F0}m/s, lowest height change {minHeight:F3}m");
                Check(minHeight > (releaseVerticalSpeed == 0f ? -0.1f : -1.2f),
                    "powered launch does not compound a dive toward a same-height approaching target");
            }
        }

        private static void TestSmallAngleSteering()
        {
            ObservedUnityMath.DropSmallTurns = true;
            try
            {
                foreach (float dt in new[] { 0.01f, 0.02f })
                    foreach (float speed in new[] { 100f, 350f, 1000f })
                        foreach (float yaw in new[] { 0f, 90f, 206f })
                        {
                            var f = new Flight();
                            f.Missile.OutOfFuel = true;
                            f.Body.useGravity = true;
                            f.Body.rotation = Quaternion.Euler(0f, yaw, 0f);
                            Vector3 forward = f.Body.transform.forward;
                            f.Body.linearVelocity = forward * speed;
                            f.Missile.Modifier.MaxSpeed = 1361.16f;
                            f.Missile.Modifier.MaxHeadingAngleAdjustmentRate = 120;
                            f.Missile.Modifier.MaxVelocityAngleAdjustmentRate = 120;
                            f.Missile.CurrentTarget.Target.Position = forward * 30000f;
                            f.Missile.CurrentTarget.Target.Velocity = forward * -250f;
                            f.Tick(true, dt);
                            Near(f.Body.linearVelocity.y, -Physics.gravity.y * dt, 0.0001f,
                                $"small gravity correction survives engine dead zone: speed={speed}, dt={dt}, yaw={yaw}");
                            Near(f.Body.linearVelocity.magnitude, speed, 0.001f, "small-angle correction preserves speed");
                            f.Body.linearVelocity += Physics.gravity * dt;
                            f.Body.position += f.Body.linearVelocity * dt;
                            for (int i = 1; i < 500; i++)
                            {
                                f.Tick(true, dt);
                                f.Body.linearVelocity += Physics.gravity * dt;
                                f.Body.position += f.Body.linearVelocity * dt;
                                f.Missile.CurrentTarget.Target.Position += f.Missile.CurrentTarget.Target.Velocity * dt;
                            }
                            Check(Math.Abs(f.Body.position.y) < 0.02f, "coasting remains level for hundreds of tiny corrections");
                        }

                var tinyLimit = MissileGuidanceMath.DirectionRotation(Vector3.forward, Vector3.up, 0.000001f);
                Near(Angle(Vector3.forward, tinyLimit * Vector3.forward), 0.000001f * 180f / (float)Math.PI,
                    0.0000001f, "very small nonzero turn budgets are retained without rounding up");
                var opposite = MissileGuidanceMath.TurnVelocity(Vector3.forward * 350f, -Vector3.forward, 0.01f);
                Near(Angle(Vector3.forward, opposite), 0.01f * 180f / (float)Math.PI, 0.0001f,
                    "opposite directions use a finite capped recovery axis");
                Near(MissileGuidanceMath.TurnVelocity(Vector3.forward * 350f, Vector3.up, 0f),
                    Vector3.forward * 350f, 0f, "zero turn budget is unchanged");
                Near(MissileGuidanceMath.TurnVelocity(Vector3.zero, Vector3.up, 0.1f),
                    Vector3.zero, 0f, "small-angle fix does not create speed at rest");
                Console.WriteLine("SMALL-ANGLE: 18 sustained coast cases pass with observed Unity math losses enabled.");
            }
            finally { ObservedUnityMath.DropSmallTurns = false; }
        }

        private static void TestCoastGravity()
        {
            const float dt = 0.02f;
            foreach (float headingRate in new[] { 20f, 120f })
            {
                var f = new Flight();
                f.Body.useGravity = true;
                f.Body.linearVelocity = Vector3.forward * 350f;
                f.Missile.OutOfFuel = true;
                f.Missile.Modifier.MaxSpeed = 1361.16f;
                f.Missile.Modifier.MaxHeadingAngleAdjustmentRate = headingRate;
                f.Missile.Modifier.MaxVelocityAngleAdjustmentRate = 120f;
                f.Missile.CurrentTarget.Target.Position = new Vector3(0f, 0f, 150f);
                f.Missile.CurrentTarget.Target.Velocity = new Vector3(450f, 0f, -250f);
                f.Tick(true, dt);
                Vector3 velocity = f.Body.linearVelocity;
                float verticalSpeedAfterGravity = velocity.y + Physics.gravity.y * dt;
                Console.WriteLine($"COAST: heading limit {headingRate:F0}, vertical speed after gravity {verticalSpeedAfterGravity:F4}m/s");
                Check(Math.Abs(verticalSpeedAfterGravity) < 0.005f && velocity.x > 0f,
                    "same-height saturated turn reserves enough authority to offset gravity");
                Near(velocity.magnitude, 350f, 0.001f, "coasting correction preserves speed before physical forces");
                Check(Angle(Vector3.forward, velocity) <= Math.Min(headingRate, 120f) * 0.3f * dt + 0.001f,
                    "gravity support shares the native nose and velocity turn limits");
            }

            var lower = new Flight();
            lower.Body.useGravity = true;
            lower.Missile.OutOfFuel = true;
            lower.Missile.CurrentTarget.Target.Position = new Vector3(0f, -100f, 400f);
            lower.Missile.CurrentTarget.Target.Velocity = Vector3.zero;
            lower.Tick(true, dt);
            Check(lower.Body.linearVelocity.y + Physics.gravity.y * dt < -0.1f,
                "gravity compensation still allows a commanded descent");
        }

        private static void TestRecordedLaunchConditions(string path)
        {
            string[] lines = File.ReadAllLines(path);
            string[] header = lines[0].Split(',');
            var rows = lines.Skip(1).Select(line => line.Split(',')).ToArray();
            Func<string[], string, float> number = (row, name) => float.Parse(row[Array.IndexOf(header, name)],
                System.Globalization.CultureInfo.InvariantCulture);
            Func<string[], string, string, string, Vector3> vector = (row, x, y, z) =>
                new Vector3(number(row, x), number(row, y), number(row, z));
            ObservedUnityMath.DropSmallTurns = true;
            try
            {
                foreach (var group in rows.GroupBy(row => row[0]))
                {
                    string[] first = group.First();
                    var f = new Flight();
                    f.Body.useGravity = true;
                    f.Body.mass = number(first, "mass");
                    f.Body.position = Vector3.up * number(first, "altitude");
                    f.Body.linearVelocity = vector(first, "vx_before", "vy_before", "vz_before");
                    f.Body.rotation = MissileGuidanceMath.DirectionRotation(Vector3.forward,
                        vector(first, "nx_before", "ny_before", "nz_before"), (float)Math.PI);
                    f.Missile.Modifier.MaxSpeed = number(first, "max_speed");
                    f.Missile.Modifier.MaxForwardThrustForce = number(first, "thrust_force");
                    f.Missile.Modifier.MaxHeadingAngleAdjustmentRate = number(first, "heading_rate");
                    f.Missile.Modifier.MaxVelocityAngleAdjustmentRate = number(first, "path_rate");
                    f.Missile.Modifier.MaxThrustVectoringRate = number(first, "vectoring_rate");
                    f.Missile.CurrentTarget.Target.Position = f.Body.position + vector(first, "rx", "ry", "rz");
                    float minAltitude = f.Body.position.y, closest = float.MaxValue;
                    foreach (string[] row in group)
                    {
                        float dt = number(row, "dt");
                        f.Missile.OutOfFuel = number(row, "out_of_fuel") == 1f;
                        f.Missile.CurrentTarget.Target.Velocity = vector(row, "tvx", "tvy", "tvz");
                        Vector3 before = f.Missile.CurrentTarget.Target.Position - f.Body.position;
                        f.Tick(true, dt);
                        f.Body.linearVelocity += Physics.gravity * dt;
                        f.Body.position += f.Body.linearVelocity * dt;
                        f.Missile.CurrentTarget.Target.Position += f.Missile.CurrentTarget.Target.Velocity * dt;
                        minAltitude = Math.Min(minAltitude, f.Body.position.y);
                        Vector3 after = f.Missile.CurrentTarget.Target.Position - f.Body.position;
                        Vector3 step = after - before;
                        float alpha = step.sqrMagnitude > 0f ? Math.Max(0f, Math.Min(1f, -Vector3.Dot(before, step) / step.sqrMagnitude)) : 0f;
                        closest = Math.Min(closest, (before + step * alpha).magnitude);
                        if (closest < 10f) break;
                    }
                    Console.WriteLine($"RECORDED START {group.Key}: initial={number(first, "altitude"):F3}m, lowest={minAltitude:F3}m, swept miss={closest:F3}m");
                    Check(minAltitude >= number(first, "altitude") - 0.2f,
                        "recorded launch conditions do not develop an uncommanded dive with small Unity turns dropped");
                    Check(closest < 10f, "recorded launch conditions still reach the target in the simplified physics model");
                }
            }
            finally { ObservedUnityMath.DropSmallTurns = false; }
        }

        private static void TestAuthoredLoftSideView(string csvPath)
        {
            const float distance = 8000f;
            const float dt = 0.02f;
            float[] settings = { 0f, 0.25f, 1f };
            float[] peaks = new float[settings.Length];
            using (var csv = csvPath != null ? new StreamWriter(csvPath) : null)
            {
                csv?.WriteLine("loft,forward_fraction,rise_fraction");
                for (int i = 0; i < settings.Length; i++)
                {
                    var f = new Flight();
                    f.Missile.Modifier.LoftPercentage = settings[i];
                    if (settings[i] > 0f) f.Missile.ConfigureLoft(distance, 0f);
                    f.Missile.CurrentTarget.Target.Position = new Vector3(0f, 0f, distance);
                    f.Missile.CurrentTarget.Target.Velocity = Vector3.zero;
                    float min = 0f;
                    int frame = 0;
                    for (; frame < 4000 && f.Body.position.z < 0.98f * distance; frame++)
                    {
                        Vector3 p = f.Body.position;
                        if (!MissileGuidanceMath.IsFinite(p)) throw new Exception("Non-finite authored loft trace");
                        if (frame % 5 == 0)
                            csv?.WriteLine(FormattableString.Invariant($"{settings[i]},{p.z / distance:R},{p.y / distance:R}"));
                        peaks[i] = Math.Max(peaks[i], p.y);
                        min = Math.Min(min, p.y);
                        f.Tick(true, dt);
                        f.Body.position += f.Body.linearVelocity * dt;
                    }
                    Check(frame < 4000 && f.Body.position.z >= 0.98f * distance, "authored loft trace completes the comparison window");
                    if (settings[i] == 0f) Near(min, 0f, 0.001f, "zero loft has no dive in a level scene");
                    else Check(f.Body.position.y < peaks[i] * 0.5f, "authored loft descends after its peak");
                }
            }
            Near(peaks[0], 0f, 0.001f, "zero loft stays on the level line");
            Check(peaks[1] > peaks[0] && peaks[2] > peaks[1], "same scene: straight line, shallow loft, high loft");
        }

        private static void SimulateIntercept(float dt)
        {
            var f = new Flight(); f.Body.linearVelocity = new Vector3(0, 0, 400);
            f.Missile.Modifier.MaxHeadingAngleAdjustmentRate = 180; f.Missile.Modifier.MaxVelocityAngleAdjustmentRate = 90;
            f.Missile.CurrentTarget.Target.Position = new Vector3(200, 100, 2500);
            f.Missile.CurrentTarget.Target.Velocity = new Vector3(60, 0, 0);
            float closest = float.MaxValue;
            for (int i = 0; i < 1500; i++) {
                Vector3 delta = f.Missile.CurrentTarget.Target.Position - f.Body.position;
                closest = Math.Min(closest, delta.magnitude);
                if (closest < 10 && delta.magnitude > 30) break;
                f.Tick(true, dt);
                f.Body.position += f.Body.linearVelocity * dt;
                f.Missile.CurrentTarget.Target.Position += f.Missile.CurrentTarget.Target.Velocity * dt;
                if (!MissileGuidanceMath.IsFinite(f.Body.position)) throw new Exception("Nonfinite simulation");
            }
            Check(closest < 10, "constant-velocity crossing-target simulation, dt=" + dt + ", miss=" + closest);
            Console.WriteLine("SIM: dt=" + dt + ", closest sampled distance=" + closest.ToString("F3") + "m");
        }

        private static void TestInvalidLayout()
        {
            bool rejected = false;
            try { AccessTools.Method(typeof(MissileGuidancePatch), "Transpiler").Invoke(null,
                new object[] { new[] { new CodeInstruction(System.Reflection.Emit.OpCodes.Ret) } }); }
            catch (TargetInvocationException e) { rejected = e.InnerException is InvalidOperationException; }
            Check(rejected, "unknown native steering layout rejected explicitly");
        }

        private static float Angle(Vector3 a, Vector3 b) => (float)(Math.Atan2(Vector3.Cross(a.normalized, b.normalized).magnitude,
            Vector3.Dot(a.normalized, b.normalized)) * 180 / Math.PI);
        private static void Near(float a, float b, float tolerance, string message) => Check(Math.Abs(a - b) <= tolerance, message + $" ({a}, expected {b})");
        private static void Near(Vector3 a, Vector3 b, float tolerance, string message) => Check((a - b).magnitude <= tolerance, message + $" ({a}, expected {b})");
        private static void Check(bool value, string message) { if (!value) throw new Exception("FAIL: " + message); assertions++; }
    }
}
