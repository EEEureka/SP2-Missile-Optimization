using System;
using UnityEngine;

namespace SP2MissileOptimization
{
    internal enum MissileGuidanceMode { Native, ProportionalNavigation }

    internal struct MissileSteeringLimits
    {
        internal float HeadingDegreesPerSecond;
        internal float VelocityRadiansPerSecond;
        internal float LateralAcceleration;
    }

    // Game-only kinematic steering. Keep the stock degree/second performance
    // envelope; navigation gain is not a replacement for airframe capabilities.
    internal static class MissileGuidanceMath
    {
        internal const float LaunchCaptureEndSpeed = 100f;

        internal static bool IsFinite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);
        internal static bool IsFinite(Vector3 value) => IsFinite(value.x) && IsFinite(value.y) && IsFinite(value.z);
        private static float Positive(float value) => IsFinite(value) ? Math.Max(0f, value) : 0f;
        private static float Clamp(float value, float min, float max) => Math.Max(min, Math.Min(max, value));

        // The installed Unity runtime drops small FromToRotation/RotateTowards
        // requests. At 1000 m/s the gravity correction is only ~0.006 degrees
        // per 10 ms tick. Compute the axis and angle explicitly, without an
        // approximate-equality cutoff, and retain the configured turn budget.
        internal static Quaternion DirectionRotation(Vector3 from, Vector3 to, float maxRadians)
        {
            if (!IsFinite(from) || !IsFinite(to) || !IsFinite(maxRadians) || maxRadians <= 0f ||
                from.sqrMagnitude == 0f || to.sqrMagnitude == 0f) return Quaternion.identity;
            from = from.normalized;
            to = to.normalized;
            double x = (double)from.y * to.z - (double)from.z * to.y;
            double y = (double)from.z * to.x - (double)from.x * to.z;
            double z = (double)from.x * to.y - (double)from.y * to.x;
            double sine = Math.Sqrt(x * x + y * y + z * z);
            double cosine = (double)from.x * to.x + (double)from.y * to.y + (double)from.z * to.z;
            double angle = Math.Atan2(sine, cosine);
            if (sine == 0.0)
            {
                if (cosine >= 0.0) return Quaternion.identity;
                Vector3 axis = Vector3.Cross(from, Math.Abs(from.y) < 0.9f ? Vector3.up : Vector3.right).normalized;
                x = axis.x; y = axis.y; z = axis.z;
                sine = 1.0;
            }
            double half = Math.Min(angle, maxRadians) * 0.5;
            double scale = Math.Sin(half) / sine;
            return new Quaternion((float)(x * scale), (float)(y * scale), (float)(z * scale), (float)Math.Cos(half));
        }

        internal static Quaternion TurnBody(Quaternion rotation, Vector3 forward, Vector3 desired, float maxRadians)
        {
            if (maxRadians <= 0f) return rotation;
            return (DirectionRotation(forward, desired, maxRadians) * rotation).normalized;
        }

        internal static Vector3 TurnVelocity(Vector3 velocity, Vector3 desired, float maxRadians)
        {
            float speed = velocity.magnitude;
            if (speed < 0.000001f || maxRadians <= 0f || desired.sqrMagnitude == 0f) return velocity;
            Vector3 direction = DirectionRotation(velocity, desired, maxRadians) * (velocity / speed);
            return direction.normalized * speed;
        }

        internal static MissileSteeringLimits GetLimits(
            float speed, float maxSpeed, float headingRate, float velocityRate, float vectoringRate, bool powered)
        {
            speed = Positive(speed);
            float scale = maxSpeed > 0f && IsFinite(maxSpeed) ? Clamp(speed / maxSpeed, 0.3f, 1f) : 1f;
            float pathRate = Positive(velocityRate) * scale * (float)(Math.PI / 180.0);
            return new MissileSteeringLimits {
                HeadingDegreesPerSecond = Positive(headingRate) * scale + (powered ? Positive(vectoringRate) : 0f),
                VelocityRadiansPerSecond = IsFinite(pathRate) ? pathRate : 0f,
                LateralAcceleration = IsFinite(speed * pathRate) ? speed * pathRate : 0f
            };
        }

        internal static Vector3 DesiredDirection(
            Vector3 velocity, Vector3 relativePosition, Vector3 targetVelocity,
            Vector3 accelerationBias, float deltaTime, MissileSteeringLimits limits,
            Vector3 coastGravitySupport = default(Vector3))
        {
            if (!IsFinite(velocity) || !IsFinite(relativePosition) || !IsFinite(targetVelocity) ||
                !IsFinite(accelerationBias) || !IsFinite(coastGravitySupport) || !IsFinite(deltaTime) || deltaTime <= 0f)
                return Vector3.zero;

            float speed = velocity.magnitude;
            float rangeSquared = relativePosition.sqrMagnitude;
            if (!IsFinite(speed) || !IsFinite(rangeSquared)) return Vector3.zero;
            if (rangeSquared < 0.0001f) return speed > 0.001f ? velocity / speed : Vector3.zero;
            float range = (float)Math.Sqrt(rangeSquared);
            Vector3 lineOfSight = relativePosition / range;
            // No fictitious lateral velocity at rest: only orient the nose so the
            // unchanged native engine can accelerate the missile after launch.
            if (speed < 1f) return lineOfSight;

            Vector3 forward = velocity / speed;
            Vector3 relativeVelocity = targetVelocity - velocity;
            float closingSpeed = -Vector3.Dot(relativeVelocity, lineOfSight);
            Vector3 losRate = Vector3.Cross(relativePosition, relativeVelocity) / rangeSquared;
            float gain = 4f;
            if (closingSpeed > 0f)
            {
                const float terminalTime = 0.25f;
                const float farTime = 1.5f;
                float timeToGo = range / closingSpeed;
                float phase = Clamp((timeToGo - terminalTime) / (farTime - terminalTime), 0f, 1f);
                gain += phase * phase * (3f - 2f * phase);
            }
            Vector3 command = gain * Math.Max(0f, closingSpeed) * Vector3.Cross(losRate, forward);

            // PN assumes capture near a collision course. Blend into bounded
            // acquisition steering for large off-boresight / receding geometry.
            float cosAngle = Clamp(Vector3.Dot(forward, lineOfSight), -1f, 1f);
            float angleDegrees = (float)(Math.Acos(cosAngle) * 180.0 / Math.PI);
            float capture = Clamp((angleDegrees - 20f) / 40f, 0f, 1f);
            if (closingSpeed <= 0f) capture = 1f;
            if (capture > 0f)
            {
                Vector3 captureDirection = lineOfSight - forward * cosAngle;
                // Only the anti-parallel case needs an arbitrary recovery axis.
                // A faster target straight ahead should not make the missile turn away.
                if (cosAngle < 0f && captureDirection.sqrMagnitude < 0.000001f)
                {
                    Vector3 axis = Math.Abs(forward.y) < 0.9f ? Vector3.up : Vector3.right;
                    captureDirection = axis - forward * Vector3.Dot(axis, forward);
                }
                command = command * (1f - capture) + captureDirection.normalized * limits.LateralAcceleration * capture;
            }

            command += accelerationBias;
            command -= forward * Vector3.Dot(command, forward);
            float accelerationLimit = limits.LateralAcceleration;
            if (coastGravitySupport.sqrMagnitude > 0f)
            {
                float headingAccelerationLimit = speed * limits.HeadingDegreesPerSecond * (float)(Math.PI / 180.0);
                accelerationLimit = Math.Min(accelerationLimit, headingAccelerationLimit);
                Vector3 support = coastGravitySupport - forward * Vector3.Dot(coastGravitySupport, forward);
                command = CombineCoastSupport(command, support, accelerationLimit);
            }

            float requested = command.magnitude;
            if (!IsFinite(command) || !IsFinite(requested) || requested < 0.00001f || accelerationLimit <= 0f)
                return forward;
            float acceleration = Math.Min(requested, accelerationLimit);
            float turn = Math.Min((float)Math.PI, Math.Min(acceleration / speed, limits.VelocityRadiansPerSecond) * deltaTime);
            Vector3 result = forward * (float)Math.Cos(turn) + command / requested * (float)Math.Sin(turn);
            return IsFinite(result) ? result.normalized : forward;
        }

        private static Vector3 CombineCoastSupport(Vector3 maneuver, Vector3 support, float limit)
        {
            Vector3 combined = maneuver + support;
            float limitSquared = limit * limit;
            float spareSquared = limitSquared - support.sqrMagnitude;
            float maneuverSquared = maneuver.sqrMagnitude;
            if (spareSquared <= 0f || maneuverSquared <= 0f || combined.sqrMagnitude <= limitSquared)
                return combined;

            // Solve |support + fraction * maneuver| = limit. Keep the gravity
            // correction and scale only the requested maneuver when possible.
            float overlap = Vector3.Dot(support, maneuver);
            float root = (float)Math.Sqrt(overlap * overlap + maneuverSquared * spareSquared);
            float fraction = overlap >= 0f ? spareSquared / (root + overlap) : (root - overlap) / maneuverSquared;
            return support + maneuver * Clamp(fraction, 0f, 1f);
        }

        internal static Vector3 LoftBias(
            Vector3 position, Vector3 targetPosition, Vector3 velocity,
            float initialDistance, float initialLaunchHeight, float loftPercentage)
        {
            if (!IsFinite(position) || !IsFinite(targetPosition) || !IsFinite(velocity) ||
                !IsFinite(initialDistance) || !IsFinite(initialLaunchHeight) || !IsFinite(loftPercentage) ||
                initialDistance <= 2500f || loftPercentage <= 0f) return Vector3.zero;
            float range = (targetPosition - position).magnitude;
            if (!IsFinite(range) || range <= 2000f) return Vector3.zero;
            float phase = Clamp((initialDistance - range) / (initialDistance - 2000f), 0f, 1f);
            float strength = 1f - phase;
            float height = 10000f * Clamp((initialDistance - 2500f) / 12500f, 0f, 1f) * Clamp(loftPercentage, 0f, 1f);
            float waypointHeight = initialLaunchHeight + height * strength;
            if (waypointHeight <= targetPosition.y) return Vector3.zero;
            float lookAhead = Clamp(range / Math.Max(velocity.magnitude, 1f), 2f, 10f);
            float vertical = 2f * (waypointHeight - position.y) / (lookAhead * lookAhead) - 2f * velocity.y / lookAhead;
            // The caller combines loft, gravity and PN before applying ONE limit.
            return IsFinite(vertical) ? Vector3.up * (vertical * strength) : Vector3.zero;
        }

        internal static Vector3 BlendPoweredLaunchDirection(
            Vector3 pnDirection, Vector3 relativePosition, float speed, Vector3 gravity, float thrustAcceleration)
        {
            if (speed >= LaunchCaptureEndSpeed || !IsFinite(thrustAcceleration) || thrustAcceleration <= 0f ||
                !IsFinite(gravity) || relativePosition.sqrMagnitude < 0.0001f)
                return pnDirection;

            // At release the velocity can point down even with a level target.
            // Aim the thrust along the sight line plus the tilt needed to support
            // transverse gravity until velocity is a useful steering reference.
            Vector3 sight = relativePosition.normalized;
            Vector3 lift = sight * Vector3.Dot(gravity, sight) - gravity;
            float liftMagnitude = lift.magnitude;
            Vector3 launchDirection = sight;
            if (liftMagnitude > 0.0001f)
            {
                float sinTilt = Math.Min(0.5f, liftMagnitude / thrustAcceleration);
                launchDirection = sight * (float)Math.Sqrt(1f - sinTilt * sinTilt) + lift * (sinTilt / liftMagnitude);
            }

            const float fullCaptureSpeed = 20f;
            float phase = Clamp((speed - fullCaptureSpeed) / (LaunchCaptureEndSpeed - fullCaptureSpeed), 0f, 1f);
            float weight = 1f - phase * phase * (3f - 2f * phase);
            float angle = (float)Math.Atan2(Vector3.Cross(pnDirection, launchDirection).magnitude,
                Vector3.Dot(pnDirection, launchDirection));
            return TurnVelocity(pnDirection, launchDirection, angle * weight);
        }
    }
}
