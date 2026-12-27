namespace SP2MissileSmoke
{
    internal static class MissileSmokePreset
    {
        internal const float DefaultDiameter = 0.30f;
        internal const float DefaultEmitterScale = 1f;
        internal const float DefaultEmitterOpacity = 1f;

        internal const float PuffDensity = 2f;
        internal const float PuffRetentionPercent = 40.77f;
        internal const float PuffFadeDeadlinePercent = 5f;
        internal const float WidthScale = 1.49f;
        internal const float FirstStageScale = 16f;
        internal const float ExpansionRate = 16.25f;
        internal const float Density = 1f;
        internal const float LifetimeSeconds = 30f;
        internal const float SegmentLengthMeters = 301.96f;
        internal const float Turbulence = 18.31f;
        internal const float WindInfluence = 1.01f;
        internal const float ExhaustBaseSpeed = 300.78f;
        internal const float ExhaustDeceleration = 2513.08f;
        internal const float GlowReferenceLengthMeters = 50.5f;
        internal const float NozzleLightIntensity = 1000f;
        private const float NozzleSofteningSquared = 48f;

        // URP's range fade uses distance squared times 1/range². Halve the previous
        // coefficient independently of brightness so dimming the lamp keeps its reach.
        internal const float NozzleLightDistanceCoefficient = 0.5f / 27000f;
        internal const float NozzleLightRangeSquared = 1f / NozzleLightDistanceCoefficient;

        internal static float NozzleSmokeEnergy(float distanceSq) =>
            NozzleSmokeEnergy(distanceSq, NozzleLightIntensity, NozzleLightDistanceCoefficient, out _);

        internal static float NozzleSmokeEnergy(float distanceSq, float intensity, float inverseRangeSq,
            out float gradientScale)
        {
            float fraction = distanceSq * inverseRangeSq;
            if (!(fraction < 1f)) { gradientScale = 0f; return 0f; }
            float fade = 1f - fraction * fraction;
            // The finite near-field term keeps smoke at the emitter from blowing out.
            float inv = 1f / (distanceSq + NozzleSofteningSquared);
            float scale = intensity * fade * inv;
            gradientScale = 2f * scale * (fade * inv + 4f * fraction * inverseRangeSq);
            return scale * fade;
        }

        internal static float ResolveDiameter(float diameter) =>
            diameter > 0f && !float.IsInfinity(diameter) ? diameter : DefaultDiameter;
    }
}
