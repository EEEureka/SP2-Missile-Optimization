using System;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using Assets.Scripts.Craft.Parts.Modifiers.Weapons;
using HarmonyLib;
using UnityEngine;

namespace SP2MissileOptimization
{
    internal static class PnGravityProbe
    {
        public static int Main(string[] args)
        {
            AppDomain.CurrentDomain.AssemblyResolve += (s, e) => {
                string path = Path.Combine(args[0], new AssemblyName(e.Name).Name + ".dll");
                return File.Exists(path) ? Assembly.LoadFrom(path) : null;
            };
            return Run();
        }
        [MethodImpl(MethodImplOptions.NoInlining)]
        private static int Run()
        {
            var harmony = new Harmony("local.sp2.pn-gravity-probe");
            harmony.PatchAll(Assembly.GetExecutingAssembly());
            Plugin.MissileGuidance.Value = MissileGuidanceMode.ProportionalNavigation;
            foreach (bool lag in new[] { false, true })
                foreach (float mass in new[] { 0.394f, 2f })
                    foreach (float targetHeight in new[] { 0f, 20f, 100f })
                        Simulate(lag, mass, targetHeight);
            harmony.UnpatchSelf();
            return 0;
        }
        private static void Simulate(bool lag, float mass, float targetHeight)
        {
            const float dt = 0.02f;
            var m = new MissileScript();
            var b = new Rigidbody { IndependentPhysicsPose = lag, mass = mass, useGravity = true };
            b.rotation = Quaternion.Euler(-0.303f, 0, 0);
            b.transform.rotation = b.rotation;
            var physics = new MissileFlightPhysicsLegacy(m, b.transform);
            var stats = new MissileScript.FrameStats();
            var previous = new MissileScript.FrameStats();
            m.Modifier.MaxSpeed = 1361.16f;
            m.Modifier.MaxForwardThrustForce = 12000f;
            m.Modifier.MaxHeadingAngleAdjustmentRate = 120;
            m.Modifier.MaxVelocityAngleAdjustmentRate = 120;
            m.Modifier.MaxThrustVectoringRate = 120;
            m.CurrentTarget.Target.Position = new Vector3(0, targetHeight, 5500);
            m.CurrentTarget.Target.Velocity = new Vector3(0, 0, -250);
            float minHeight = 0, closest = float.MaxValue;
            string burnout = "";
            for (int i = 0; i < 1500; i++)
            {
                Vector3 p = b.position;
                Quaternion q = b.rotation;
                Time.deltaTime = dt;
                m.OutOfFuel = i >= 200;
                previous.Speed = stats.Speed;
                stats.Speed = b.linearVelocity.magnitude;
                physics.UpdatePhysics(true, b, stats, previous, dt);
                b.linearVelocity += Physics.gravity * dt;
                b.position += b.linearVelocity * dt;
                m.CurrentTarget.Target.Position += m.CurrentTarget.Target.Velocity * dt;
                if (lag) { b.transform.position = p; b.transform.rotation = q; }
                minHeight = Math.Min(minHeight, b.position.y);
                float range = (m.CurrentTarget.Target.Position - b.position).magnitude;
                closest = Math.Min(closest, range);
                if (i == 199) burnout = $"h={b.position.y:F3}, vy={b.linearVelocity.y:F3}, v={b.linearVelocity.magnitude:F1}";
                if (range < 10 || (closest < 50 && range > 50)) break;
            }
            Console.WriteLine($"lag={lag} mass={mass} targetY={targetHeight} burnout({burnout}) minH={minHeight:F3} miss={closest:F3}");
        }
    }
}
