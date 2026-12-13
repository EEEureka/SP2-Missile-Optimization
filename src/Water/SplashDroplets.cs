using UnityEngine;

namespace SP2MissileOptimization.Water
{
    // Generate the particle buffer without accessing scene objects or allocating per droplet.
    internal static class SplashDroplets
    {
        private const int Droplets = SplashVisibility.FullCount;
        private static readonly Vector2[] Offsets = BuildOffsets();

        private static Vector2[] BuildOffsets()
        {
            var offsets = new Vector2[Droplets];
            for (int j = 0; j < Droplets; j++)
            {
                float angle = j * 2.39996f;
                float radius = 0.1f + 0.6f * (1f - (j + 1f) / Droplets);
                offsets[j] = new Vector2(Mathf.Cos(angle), Mathf.Sin(angle)) * radius;
            }
            return offsets;
        }

        internal static int Append(ParticleSystem.Particle[] buffer, int count, Vector3 at, Vector2 rotation,
            SplashProfile profile, float age, SplashVisibility visibility)
        {
            float spread = Mathf.Clamp01(age / profile.RiseTime);
            float fall = Mathf.Max(0f, age - profile.RiseTime);
            Vector2 radial = rotation * (profile.VisualWidth * visibility.WidthScale * (spread + 0.25f * fall));
            float size = profile.VisualWidth * visibility.DropletScale * (0.6f + spread * 0.4f);
            float vertical = SplashProfile.VisualScale * visibility.HeightScale;
            float opacity = 1f + 0.24f * (1f - visibility.DetailAlpha);
            // Fade alternate trajectories before skipping them. Keep the highest droplet in both sets.
            int step = Droplets / visibility.DropletCount;
            for (int j = step - 1; j < Droplets; j += step)
            {
                float f = (j + 1f) / Droplets;
                float height = profile.DropletHeight(f, age);
                if (height <= 0f) continue;
                Vector2 offset = Offsets[j];
                float fade = Mathf.Clamp01(height / (0.2f * profile.Width));
                if ((j & 1) == 0) fade *= visibility.DetailAlpha;
                buffer[count++] = new ParticleSystem.Particle
                {
                    position = at + new Vector3(radial.x * offset.x - radial.y * offset.y,
                        height * vertical, radial.y * offset.x + radial.x * offset.y),
                    startSize = size * (0.25f + 0.18f * (1f - f)),
                    startColor = new Color(0.85f, 0.94f, 1f, (0.60f + 0.2f * f) * fade * opacity),
                    startLifetime = 5f, remainingLifetime = 5f, randomSeed = (uint)(j + 1)
                };
            }
            return count;
        }
    }
}
