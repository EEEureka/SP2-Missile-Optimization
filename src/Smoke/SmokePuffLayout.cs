using Unity.Mathematics;

namespace SP2MissileSmoke
{
    internal static class SmokePuffLayout
    {
        internal const float MinDensity = 0.1f;
        internal const float MaxDensity = 2.4f;
        internal const float MinRetention = 25f;
        internal const float MaxRetention = 100f;
        internal const int SectionBudget = 1200;
        internal const float MaxFarSpanPixels = 16f;
        internal const float FarBlockLength = 32f;
        internal const float DefaultLodPercent = 0.6f;

        internal readonly struct ViewportLimit
        {
            private readonly float _eyeDepth, _halfHeightPerMeter, _orthoHalfHeight;

            internal ViewportLimit(float verticalProjectionScale, float eyeDepth, bool orthographic)
            {
                float halfHeight = 1f / math.abs(verticalProjectionScale);
                _eyeDepth = eyeDepth;
                _halfHeightPerMeter = orthographic ? 0f : halfHeight;
                _orthoHalfHeight = orthographic ? halfHeight : 0f;
            }

            // Both the puff and the viewport are measured in half sizes.
            internal float MaxRadius(float sortDepth, float maxParticleSize) =>
                maxParticleSize * (_orthoHalfHeight + _halfHeightPerMeter * math.max(0f, sortDepth - _eyeDepth));

            // Projected diameter / viewport height. Target resolution and render scale cancel.
            internal float DiameterFraction(float radius, float sortDepth) =>
                radius / (_orthoHalfHeight + _halfHeightPerMeter * math.max(0.1f, sortDepth - _eyeDepth));
        }

        internal static float Spacing(float radius, float pixelsPerMeter, float stretch, float density) =>
            math.max(0.42f * radius, 1.10f / math.max(0.0001f, pixelsPerMeter))
                / (math.max(0.5f, stretch) * density);

        internal const float MinDrawRadiusPixels = 1.5f;

        // Below a pixel the atlas and antialiasing already reduce contrast.
        // Keep a visible footprint while leaving source opacity and age fading intact.
        internal static float ScreenCoverage(float radiusPixels)
        {
            if (!(radiusPixels > 0f))
                return 0f;
            float fraction = math.saturate(radiusPixels / 0.75f);
            return 0.8f + 0.2f * fraction * (2f - fraction);
        }

        internal static float DrawRadiusFloor(float radiusPixels) =>
            math.lerp(2.5f, MinDrawRadiusPixels, math.smoothstep(0.75f, 2.2f, radiusPixels));

        internal static float TextureAge(float seconds, float life) =>
            math.saturate(seconds / math.max(0.1f, math.min(11f, 0.75f * life)));

        internal static float PuffRadiusFraction(float age) => 0.29f + 0.35f * math.sqrt(age);

        // Use the first expansion's final puff size for LOD only. Keep the actual
        // radius for geometry, spacing, coverage and opacity throughout the expansion.
        internal static float LodRadiusFloor(in SmokeTrailHistory.Knot a, in SmokeTrailHistory.Knot b) =>
            math.max(FirstStageRadius(in a), FirstStageRadius(in b));

        private static float FirstStageRadius(in SmokeTrailHistory.Knot knot)
        {
            if (knot.Age >= knot.ExhaustStopAge) return 0f;
            float end = math.min(knot.ExhaustStopAge, knot.Profile.Lifetime);
            float width = knot.Profile.WidthAt(end, knot.ExhaustStopAge);
            return width * PuffRadiusFraction(TextureAge(end, knot.Profile.Lifetime));
        }

        internal static float PuffAlphaScale(float age) => 0.46f - 0.27f * age;

        internal static float SoftLayerOpacity(float alpha, float exposure)
        {
            // A soft texel only covers part of its quad. Convert its transmittance
            // back to vertex alpha after accumulating the represented puff layers.
            const float texelAlpha = 0.55f;
            return math.saturate(PuffOpacity(texelAlpha * alpha, exposure) / texelAlpha);
        }

        internal static float MeanThinnedPuffAlpha(float alpha, float detail, float lifeFraction, float retention, float fadeDeadline)
        {
            float earliest = fadeDeadline * (0.24f / 0.49f);
            if (lifeFraction <= earliest || retention >= MaxRetention)
                return alpha;
            // Match the even/odd survivor slots and the same optical-depth compensation
            // as the detailed puffs. Average over seeds to keep distant strips stable.
            float additional = 0.04f * math.max(MinRetention, retention) - 1f;
            float even = 1f + math.saturate(additional - 1f);
            float odd = math.saturate(additional) + math.saturate(additional - 2f);
            float fraction = (even + detail * odd) / (2f + 2f * detail);
            fraction = math.lerp(1f, fraction, math.smoothstep(earliest, fadeDeadline, lifeFraction));
            return fraction * PuffOpacity(alpha, 1f / fraction);
        }

        internal static float StripDrawRadius(float radius, float pixelsPerMeter, float minRadius, float age)
        {
            // The baked strip has transparent margins. Match its visible cross-section
            // to the puff radius plus the spread of the individual puff centres.
            float puffRadius = math.max(minRadius, radius * PuffRadiusFraction(age));
            float radiusPixels = radius * pixelsPerMeter;
            float marginScale = math.lerp(1.72f, 1.42f, math.smoothstep(2f, 7f, radiusPixels));
            float matched = marginScale * (puffRadius + 0.64f * radius);
            float resolved = math.smoothstep(0.35f, 1.5f, radiusPixels);
            return math.lerp(1.12f * minRadius, matched, resolved);
        }

        internal static float StripMaterialWidth(float radiusPixels, float age)
        {
            float small = math.lerp(0.96f, 1f, math.smoothstep(2.2f, 4.2f, radiusPixels));
            float broad = math.smoothstep(3.2f, 7.6f, radiusPixels);
            // The very young and old puffs have broader visible shoulders than
            // the intermediate frames after overlap, lighting and texture fade.
            float young = 1f - math.smoothstep(0.012f, 0.115f, age);
            float old = math.smoothstep(0.33f, 0.98f, age);
            return small * (1f + broad * (0.09f + 0.265f * young + 0.205f * old));
        }

        internal static float StripMaterialOpacity(float radiusPixels, float age) =>
            1f - math.smoothstep(3.4f, 8f, radiusPixels) * math.lerp(0.19f, 0.065f, age);

        internal static float FarWeight(float diameterFraction, float threshold) =>
            1f - math.smoothstep(0.85f * threshold, 1.15f * threshold, diameterFraction);

        internal static float ChordErrorPixels(float2 point, float2 chord, float pixelsPerMeter)
        {
            float squaredLength = math.lengthsq(chord);
            float t = squaredLength > 0f ? math.saturate(math.dot(point, chord) / squaredLength) : 0f;
            return math.length(point - chord * t) * pixelsPerMeter;
        }

        internal static float4 PuffSurvival(uint seed, float seconds, float lifetime, float retention, float fadeDeadline)
        {
            float age = seconds / lifetime;
            float earliest = fadeDeadline * (0.24f / 0.49f);
            if (age <= earliest || retention >= MaxRetention)
                return new float4(1f);

            float fade = math.min(fadeDeadline * (0.11f / 0.49f), 0.9f / lifetime);
            uint plan = math.hash(new uint2(seed, 0xb1121ea7u));
            float4 survival = float4.zero;
            if (age < fadeDeadline)
            {
                var timing = new Unity.Mathematics.Random(plan | 1u);
                float4 onset = timing.NextFloat4(earliest, fadeDeadline - fade);
                survival = 1f - math.smoothstep(onset, onset + fade, age);
            }

            // The first survivor remains visible when screen detail suppresses the odd slots.
            int even = (int)((plan & 1u) << 1);
            int odd = 1 + (int)(plan & 2u);
            float additional = 0.04f * math.max(MinRetention, retention) - 1f;
            float roll = (plan >> 8) * (1f / 16777216f);
            survival[even] = 1f;
            if (roll < additional)
                survival[odd] = 1f;
            if (roll < additional - 1f)
                survival[even ^ 2] = 1f;
            if (roll < additional - 2f)
                survival[odd ^ 2] = 1f;
            return survival;
        }

        internal static float PuffDensityGain(float4 survival, float detail)
        {
            float retained = survival.x + survival.z + detail * (survival.y + survival.w);
            return (2f + 2f * detail) / math.max(1f, retained);
        }

        internal static float PuffOpacity(float original, float exposure)
        {
            if (exposure == 1f)
                return original;
            if (exposure <= 0f)
                return 0f;
            // Scale optical depth so the remaining puffs inherit the fading puffs' opacity.
            float alpha = math.min(0.995f, original);
            if (exposure == 2f)
                return alpha * (2f - alpha);
            if (exposure == 4f)
            {
                float twice = alpha * (2f - alpha);
                return twice * (2f - twice);
            }
            float depth = -math.log(1f - alpha);
            return SmokeProfile.OneMinusExp(depth * exposure);
        }

        internal readonly struct Grid
        {
            internal readonly int First, End;
            internal readonly float Step, MidpointOpacity;

            internal Grid(float begin, float end, float requestedSpacing)
            {
                const float finestStep = 0.25f;
                float coarse = finestStep * math.exp2(math.ceil(math.log2(math.max(2f, requestedSpacing / finestStep))));
                float fine = 0.5f * coarse;
                float midpoint = 1f - math.smoothstep(fine, coarse, requestedSpacing);
                Step = midpoint <= 0.005f ? coarse : fine;
                MidpointOpacity = midpoint <= 0.005f ? 1f : midpoint;
                First = (int)math.ceil(begin / Step);
                End = (int)math.ceil(end / Step);
            }

            internal float OpacityAt(int index) => (index & 1) == 0 ? 1f : MidpointOpacity;

            internal double TotalOpacity
            {
                get
                {
                    int oddCells = (End >> 1) - (First >> 1);
                    return (End - First - oddCells) + (double)oddCells * MidpointOpacity;
                }
            }
        }
    }
}
