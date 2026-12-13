using UnityEngine;

namespace SP2MissileOptimization.Water
{
    internal readonly struct SplashProfile
    {
        internal const float FallSpeed = 12f;
        internal readonly float Height, Width, RiseTime;
        internal float Duration => RiseTime + Height / FallSpeed;

        // Scale only the rendered offsets. Timing and distance compensation use the original profile.
        internal const float VisualScale = 2.5f;
        internal float VisualHeight => Height * VisualScale;
        internal float VisualWidth => Width * VisualScale;

        internal SplashProfile(float length, float diameter, float speed)
        {
            float size = Mathf.Clamp(Mathf.Pow(diameter * diameter * length / (0.25f * 0.25f * 3f), 1f / 3f), 0.5f, 3f);
            float impact = Mathf.Clamp(speed / 40f, 0.25f, 4f);
            Height = 9f * size * Mathf.Pow(impact, 0.65f);
            Width = 2.6f * size * Mathf.Pow(impact, 0.30f);
            RiseTime = 0.45f / Mathf.Clamp(Mathf.Pow(impact, 0.35f) / Mathf.Pow(size, 0.20f), 0.65f, 1.75f);
        }

        internal float DropletHeight(float fraction, float elapsed)
        {
            float peak = fraction * Height;
            if (elapsed >= RiseTime) return Mathf.Max(0f, peak - FallSpeed * (elapsed - RiseTime));
            float remaining = 1f - Mathf.Clamp01(elapsed / RiseTime);
            return peak * (1f - remaining * remaining);
        }
    }

    // Estimate visibility from the peak, so rising and falling spray can still shrink to zero.
    internal readonly struct SplashVisibility
    {
        internal const int FullCount = 48;
        internal const float MaxHeightScale = 12f, MaxWidthScale = 14f, MaxDropletScale = 32f;
        private static readonly SplashVisibility Native = new SplashVisibility(1f, 1f, 1f, 1f, 0f);
        internal readonly float HeightScale, WidthScale, DropletScale, DetailAlpha, PeakPixels;
        internal int DropletCount => DetailAlpha > 0f ? FullCount : FullCount / 2;

        private SplashVisibility(float height, float width, float droplet, float detailAlpha, float peakPixels)
        {
            HeightScale = height;
            WidthScale = width;
            DropletScale = droplet;
            DetailAlpha = detailAlpha;
            PeakPixels = peakPixels;
        }

        private static float Smooth(float fraction)
        {
            float t = Mathf.Clamp01(fraction);
            return t * t * (3f - 2f * t);
        }

        // A quadratic shoulder joins the pixel floor to the native size at twice the floor.
        private static float Scale(float pixels, float floor, float limit, float weight)
        {
            float t = Mathf.Max(0f, 1f - pixels / (2f * floor));
            return 1f + weight * Mathf.Min(limit - 1f, floor * t * t / pixels);
        }

        internal static SplashVisibility Evaluate(SplashProfile profile, float depth, float pixelHeight,
            float verticalProjection, bool orthographic)
        {
            if (!(depth > 0f) || !SplashSweep.Finite(depth)) return Native;
            float pixelsPerMeter = 0.5f * pixelHeight * Mathf.Abs(verticalProjection) / (orthographic ? 1f : depth);
            float height = profile.Height * pixelsPerMeter, width = profile.Width * pixelsPerMeter;
            if (!(height > 0f && width > 0f) || !SplashSweep.Finite(height) || !SplashSweep.Finite(width)) return Native;

            // Even in a small flight inset, leave a close fly-by at its natural size.
            float weight = orthographic ? 1f : Smooth((depth - 100f) / 200f);
            float detail = Smooth((height - 4f) / 6f);
            return new SplashVisibility(Scale(height, 12f, MaxHeightScale, weight),
                Scale(width, 3.8f, MaxWidthScale, weight), Scale(width * 0.25f, 2.5f, MaxDropletScale, weight),
                1f - weight * (1f - detail), height);
        }
    }

    internal enum SplashPoseStep { Ignore, Baseline, Sweep }

    internal static class SplashSweep
    {
        internal const int MaxIntervals = 8;
        internal static bool Finite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);
        internal static bool Finite(Vector3 point) => Finite(point.x) && Finite(point.y) && Finite(point.z);

        internal static SplashPoseStep ClassifyPose(bool hasPose, float previousTime, float time, bool pausedCorrection)
        {
            if (!Finite(time)) return SplashPoseStep.Ignore;
            if (!hasPose || pausedCorrection) return SplashPoseStep.Baseline;
            return time > previousTime ? SplashPoseStep.Sweep : SplashPoseStep.Ignore;
        }

        internal static bool NearSurface(float low, float high, float sea, float amplitude) =>
            low <= sea + amplitude && high >= sea - amplitude;

        internal static int Intervals(Vector3 delta)
        {
            float horizontal = Mathf.Sqrt(delta.x * delta.x + delta.z * delta.z);
            return Mathf.Clamp(Mathf.CeilToInt(horizontal / 3f), 1, MaxIntervals);
        }

        internal static bool Cross(float from, float to, float dt, out float fraction, out float speed)
        {
            fraction = speed = 0f;
            if (!(from > 0f && to <= 0f && dt > 0f) || !Finite(from) || !Finite(to) || !Finite(dt))
                return false;
            fraction = from / (from - to);
            speed = (from - to) / dt;
            return true;
        }
    }
}
