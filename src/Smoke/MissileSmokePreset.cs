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
        internal const float NozzleLightIntensity = 1500f;

        internal static float ResolveDiameter(float diameter) =>
            diameter > 0f && !float.IsInfinity(diameter) ? diameter : DefaultDiameter;
    }
}
