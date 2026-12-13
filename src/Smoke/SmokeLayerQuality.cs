namespace SP2MissileSmoke
{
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
    }
}
