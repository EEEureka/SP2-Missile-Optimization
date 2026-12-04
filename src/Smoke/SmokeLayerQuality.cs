namespace SP2MissileSmoke
{
    internal static class SmokeLayerQuality
    {
        // Older atlas frames are already smooth. Thin silhouettes and the hot head
        // keep their original pixel coverage when the camera zooms out.
        internal const float MinimumTextureAge = 0.28f;
        internal const float MinimumDiameterPixels = 24f;
        internal const float MinimumScreenCoverage = 5f;
    }
}
