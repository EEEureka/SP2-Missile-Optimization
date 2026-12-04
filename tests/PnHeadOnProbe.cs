using System;
using Assets.Scripts.Craft.Parts.Modifiers.Weapons;
using UnityEngine;

namespace SP2MissileOptimization
{
    internal static class PnHeadOnProbe
    {
        internal struct Result { internal float Sampled, Swept; }
        internal static void Run(Action<bool, string> check)
        {
            Plugin.MissileGuidance.Value = MissileGuidanceMode.ProportionalNavigation;
            float worst = 0;
            foreach (float dt in new[] { 0.01f, 0.02f, 0.04f })
                foreach (float speed in new[] { 300f, 600f, 1000f, 2040f })
                    foreach (float offset in new[] { 0f, 100f, 300f }) {
                        Result normal = Simulate(speed, 3000, offset, dt, false);
                        Result lag = Simulate(speed, 3000, offset, dt, true);
                        check(normal.Swept < 1 && lag.Swept < 1, $"head-on path converges: v={speed}, offset={offset}, dt={dt}, miss={normal.Swept}/{lag.Swept}");
                        check(Math.Abs(normal.Swept - lag.Swept) < 0.001f, "lagged rendered pose does not bias physics guidance");
                        worst = Math.Max(worst, Math.Max(normal.Swept, lag.Swept));
                    }
            Console.WriteLine($"HEAD: 72 synthetic head-on runs, target -250m/s, nose/path limits 90deg/s, worst swept miss={worst:F4}m.");
        }
        internal static Result Simulate(float speed, float range, float offset, float dt, bool lag)
        {
            var body = new Rigidbody { IndependentPhysicsPose = lag, linearVelocity = new Vector3(0, 0, speed) };
            body.position = Vector3.zero; body.rotation = Quaternion.identity;
            var missile = new MissileScript();
            missile.Modifier.MaxSpeed = 2040;
            missile.Modifier.MaxHeadingAngleAdjustmentRate = 90;
            missile.Modifier.MaxVelocityAngleAdjustmentRate = 90;
            missile.Modifier.MaxThrustVectoringRate = 0;
            missile.CurrentTarget.Target.Position = new Vector3(offset, 0, range);
            missile.CurrentTarget.Target.Velocity = new Vector3(0, 0, -250);
            var physics = new MissileFlightPhysicsLegacy(missile, body.transform);
            var stats = new MissileScript.FrameStats();
            var previous = new MissileScript.FrameStats();
            var result = new Result { Sampled = float.MaxValue, Swept = float.MaxValue };
            Quaternion visualRotation = body.rotation;
            Vector3 visualPosition = body.position;
            for (int i = 0; i < 1500; i++) {
                if (lag) { body.transform.rotation = visualRotation; body.transform.position = visualPosition; }
                visualRotation = body.rotation; visualPosition = body.position;
                Vector3 before = missile.CurrentTarget.Target.Position - body.position;
                result.Sampled = Math.Min(result.Sampled, before.magnitude);
                previous.Speed = stats.Speed; stats.Speed = body.linearVelocity.magnitude;
                Time.deltaTime = dt;
                physics.UpdatePhysics(true, body, stats, previous, dt);
                body.position += body.linearVelocity * dt;
                missile.CurrentTarget.Target.Position += missile.CurrentTarget.Target.Velocity * dt;
                Vector3 after = missile.CurrentTarget.Target.Position - body.position;
                Vector3 step = after - before;
                float alpha = step.sqrMagnitude > 0 ? Math.Max(0f, Math.Min(1f, -Vector3.Dot(before, step) / step.sqrMagnitude)) : 0;
                result.Swept = Math.Min(result.Swept, (before + step * alpha).magnitude);
                if (i > 3 && after.magnitude > before.magnitude && before.z < 0) break;
            }
            return result;
        }
    }
}
