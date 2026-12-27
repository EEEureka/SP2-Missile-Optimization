namespace SP2MissileSmoke
{
    internal enum VolumeQuality { Performance = 0, Balanced = 1, High = 2 }

    internal static class SmokeLayerQuality
    {
        // Older atlas frames are already smooth. Thin silhouettes and the hot head
        // keep their original pixel coverage when the camera zooms out.
        internal const float MinimumTextureAge = 0.28f;
        internal const float MinimumDiameterPixels = 24f;
        internal const float MinimumScreenCoverage = 5f;

        // Leave the stock transparent queue and water effects below the exhaust.
        // Even queues hold sorted smoke. Each following odd queue holds a flame.
        internal const int MaxFlameSlots = 497;
        internal static int SmokeQueue(int slot) => 3004 + 2 * slot;

        // The optional layer is composited last. Only neutral smoke in front of
        // every light-emitting sprite and flame can be drawn there.
        internal static bool CanCompositeLast(float depth, float nearestGlow) => depth < nearestGlow;

        // One depth budget per frame, shared by the near and far sides of every flame.
        internal static float SampleScale(VolumeQuality quality) =>
            quality == VolumeQuality.Performance ? .42f : quality == VolumeQuality.Balanced ? .68f : 1f;

        // The existing resolution selector has its own hysteresis. Apply this
        // multiplier only when submitting the layer, never to its stored state.
        internal static float LayerDivisor(VolumeQuality quality, float divisor)
        {
            if (divisor <= 1f) return 1f;
            return divisor * (quality == VolumeQuality.Performance ? 1.5f :
                quality == VolumeQuality.Balanced ? 1.25f : 1f);
        }

        // Long histories incur many depth cuts even when the plume occupies
        // little screen area. Transition to local flame masks earlier on large
        // displays. Retain the normal threshold for subpixel trails.
        internal static bool NeedsTiles(int spans, float area, int pixels, bool active)
        {
            float threshold = 4f;
            if (pixels >= 900000 && spans > 768)
            {
                float weight = System.Math.Min(1f, (spans - 768) / 1024f);
                float thinLimit = 256f * spans / pixels;
                threshold = System.Math.Min(4f, System.Math.Max(4f - 3f * weight, thinLimit));
            }
            return area >= threshold * (active ? .75f : 1f);
        }

        // A long trail can cover the view well before any single span reaches
        // the original 480 px close-up threshold. Accumulate projected work,
        // ignoring thin distant strands. Count overlaps because each is drawn.
        internal static bool NeedsCloseUp(float diameter, ref float area, bool active)
        {
            const float thin = 32f;
            if (diameter > thin) area += diameter * diameter - thin * thin;
            float threshold = active ? 360f : 480f;
            return area >= threshold * threshold - thin * thin;
        }
    }
}
