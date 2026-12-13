using UnityEngine;

namespace SP2MissileOptimization.Water
{
    internal static class SplashLayers
    {
        internal const int Cell = 512, Columns = 4, Rows = 2;
        internal const string Resource = "SP2MissileOptimization.Water.SplashV2.png";

        internal static float Smooth(float from, float to, float value)
        {
            float t = Mathf.Clamp01((value - from) / (to - from));
            return t * t * (3f - 2f * t);
        }

        // Use uncompensated peak pixels so detail stays stable throughout a splash.
        internal static float Weight(float pixels) => Smooth(16f, 40f, pixels);
        internal static float Detail(float pixels) => Smooth(40f, 100f, pixels);
        internal static float Duration(SplashProfile profile) => profile.Duration + 0.42f;

        // The reference animation peaks at 0.45 s and reaches the water at 1.20 s.
        // Match both events to this column. Only the residual foam extends past it.
        internal static float Phase(SplashProfile p, float age)
        {
            if (age <= p.RiseTime) return 0.45f * (age / p.RiseTime);
            if (age >= p.Duration) return 1.20f + (age - p.Duration);
            return 0.45f + 0.75f * ((age - p.RiseTime) / (p.Duration - p.RiseTime));
        }
    }

    internal sealed partial class SplashBillboards
    {
        private readonly struct SprayView
        {
            internal readonly Vector3 Right, Up, Forward;
            internal readonly float Vertical;

            internal SprayView(Vector3 right, Vector3 up)
            {
                Forward = Vector3.Cross(right, up);
                Vector3 vertical = right * right.y + up * up.y;
                Vertical = Mathf.Min(1f, vertical.magnitude);
                Up = Vertical > 0.001f ? vertical / Vertical : up;
                Right = Vector3.Cross(Up, Forward);
            }
        }

        // Row zero in the PNG is at the top. Inset each side by two texels.
        private void Tile(int tile, Vector3 center, Vector3 halfX, Vector3 halfY, float alpha, bool mirror)
        {
            if (alpha < 0.002f) return;
            const float du = 2f / (SplashLayers.Columns * SplashLayers.Cell);
            const float dv = 2f / (SplashLayers.Rows * SplashLayers.Cell);
            float u = (tile % SplashLayers.Columns) * 0.25f;
            float v = tile < SplashLayers.Columns ? 0.5f : 0f;
            byte opacity = (byte)Mathf.RoundToInt(255f * Mathf.Clamp01(alpha));
            Quad(center, halfX, halfY, new Color32(255, 255, 255, opacity),
                mirror ? u + 0.25f - du : u + du, v + dv,
                mirror ? u + du : u + 0.25f - du, v + 0.5f - dv);
        }

        private void Spray(in SprayView view, int tile, Vector3 center, float width, float height,
            float alpha, float lean, bool mirror)
        {
            if (alpha < 0.002f || width <= 0f || height <= 0f) return;
            // Looking down, the projected vertical shrinks. Keep a round footprint.
            float h = Mathf.Lerp(width, height, view.Vertical);
            float angle = lean * view.Vertical;
            float c = Mathf.Cos(angle), s = Mathf.Sin(angle);
            Tile(tile, center, (view.Right * c - view.Up * s) * (0.5f * width),
                (view.Up * c + view.Right * s) * (0.5f * h), alpha, mirror);
        }

        internal void AppendLayers(ParticleSystem.Particle[] drops, int count, Vector3 at, Vector2 rotation,
            SplashProfile profile, float age, Vector3 right, Vector3 up, float weight, float detail)
        {
            if (weight <= 0f || age <= 0f || age >= SplashLayers.Duration(profile)) return;
            var view = new SprayView(right, up);
            float phase = SplashLayers.Phase(profile, age);
            float wide = Mathf.Clamp01(phase / 0.45f);
            float fall = Mathf.Clamp01((phase - 0.45f) / 0.4f);
            float start = SplashLayers.Smooth(0f, 0.032f, phase) * weight;
            float scale = profile.VisualWidth / 2.6f;
            float extra = detail * weight;
            SurfaceFoam(at, rotation, scale, phase, weight);
            if (extra > 0f && phase < 1.2f) Fan(in view, at, scale, phase, extra, false);

            for (int i = 0; i < count; i++)
            {
                ref var p = ref drops[i];
                int j = (int)p.randomSeed - 1;
                float f = (j + 1f) / SplashVisibility.FullCount;
                float w = p.startSize;
                Vector3 offset = p.position - at;
                float direction = Vector3.Dot(offset, view.Right) /
                    Mathf.Max(0.001f, Mathf.Sqrt(offset.x * offset.x + offset.z * offset.z));
                float lean = (0.38f - 0.16f * f) * direction * (0.72f + 0.45f * wide);
                float width = w * (1.6f + 0.47f * Mathf.Sin(73.03f * j) + 0.18f * fall);
                float height = w * (2.25f + 0.97f * f + 0.78f * Mathf.Sin(2.41f * j) - 0.66f * fall);
                height = Mathf.Min(height, Mathf.Max(w * 0.06f, offset.y * 2.4f));
                Vector3 pos = p.position + view.Right * (0.03f * width * Mathf.Cos(j * 7f))
                    + view.Up * (0.05f * height * view.Vertical);
                float alpha = p.startColor.a * (start / 255f);
                bool flip = Mathf.Sin(3f * j * 2.39996f + 7.2f) > 0f;
                Spray(in view, (j * 13 + j / 5) % 4, pos, width, height,
                    alpha * (1.19f - 0.37f * fall), lean, flip);
                if (detail > 0f && j % 3 != 2)
                {
                    float halo = 1f + 0.33f * wide + 0.3f * fall;
                    Spray(in view, 4 + j % 2, pos + view.Up * (0.07f * height * view.Vertical),
                        w * 2.5f * halo, height * 1.44f, alpha * 0.85f * detail, lean * 1.3f, !flip);
                }
            }

            if (extra <= 0f) return;
            if (phase < 1.2f) Fan(in view, at, scale, phase, extra, true);
            // Let the slowest fingers fade out rather than cutting the whole crown at once.
            if (phase < 1.12f) Crown(in view, at, scale, phase, start * detail);
            float roll = 4f * wide * (1f - wide);
            Spray(in view, 4, at + Vector3.up * (0.54f * scale), scale * (4.25f + 0.85f * roll + phase),
                scale * (2f + 2f * roll), start * detail * 0.61f * SplashLayers.Smooth(1.37f, 0.75f, phase), 0f, false);
        }

        private void SurfaceFoam(Vector3 at, Vector2 rotation, float scale, float phase, float weight)
        {
            float fade = weight * SplashLayers.Smooth(0f, 0.075f, phase);
            float root = Mathf.Sqrt(phase);
            // Keep the foam horizontal at the sampled wave height, independent of camera roll.
            Vector3 center = at + Vector3.up * 0.035f;
            Vector3 x = new Vector3(rotation.x, 0f, rotation.y) * (0.5f * scale);
            Vector3 z = new Vector3(-rotation.y, 0f, rotation.x) * (0.5f * scale);
            float ring = 0.85f + root * 6.1f, disk = 1f + 4.1f * root;
            float inner = 1.3f + 3.6f * Mathf.Min(1f, phase / 0.38f);
            Tile(7, center, x * ring, z * ring, fade * 0.71f * SplashLayers.Smooth(1.55f, 0.49f, phase), false);
            Tile(6, center, x * disk, z * disk, fade * 0.85f * SplashLayers.Smooth(1.62f, 0.7f, phase), false);
            Tile(6, center, x * inner, z * inner, fade * 0.97f * SplashLayers.Smooth(1.36f, 0.78f, phase), true);
        }

        private void Fan(in SprayView view, Vector3 at, float scale, float phase, float weight, bool front)
        {
            for (int i = 0; i < 18; i++)
            {
                float angle = (i + 0.34f) * 2.39996f;
                Vector3 axis = new Vector3(Mathf.Cos(angle), 0f, Mathf.Sin(angle));
                if ((Vector3.Dot(axis, view.Forward) < 0f) != front) continue;
                float fraction = 0.5f + 0.5f * Mathf.Sin(i * 5.21f + 1.6f);
                float height = 0.83f + 3.85f * fraction * fraction;
                float u = (phase - 0.025f * (i % 4)) / (0.72f + 0.51f * height / 4.7f);
                if (u <= 0f || u >= 0.93f) continue;
                float r = 0.22f + u * (3.48f + 0.33f * height + 1.17f * Mathf.Cos(i * 4.5f));
                float y = height * 4f * u * (1f - u);
                Vector3 center = at + (axis * r + Vector3.up * y) * scale;
                float fade = weight * SplashLayers.Smooth(0f, 0.14f, u) * SplashLayers.Smooth(0.93f, 0.42f, u)
                    * (0.67f + 0.07f * height);
                float w = (0.48f + 0.29f * Mathf.Sin(i * 71f) + u * 1.33f) * scale;
                float h = Mathf.Min(y * 2.04f, 1.93f + 0.61f * height) * scale;
                float lean = Vector3.Dot(axis, view.Right) * 0.51f * (1.29f - 1.41f * SplashLayers.Smooth(0.29f, 0.83f, u));
                Spray(in view, i % 4, center, w * 0.83f, h, 0.78f * SplashLayers.Smooth(0.69f, 0.15f, u) * fade, lean, i % 2 == 1);
                Spray(in view, 5, center, w * 1.9f, h * 1.19f, fade * 0.76f, lean, i % 2 == 0);
                Spray(in view, 4, center, w * 2.3f, h * 1.13f, fade * 0.8f, lean, false);
            }
        }

        private void Crown(in SprayView view, Vector3 at, float scale, float phase, float start)
        {
            for (int j = 0; j < 17; j++)
            {
                float theta = 2f * Mathf.PI * j / 17f + 0.7f, n = j * 3.8231f;
                float t = phase / 0.87f * (1f + 0.22f * Mathf.Sin(n));
                if (t >= 1f) continue;
                float r = 0.33f + Mathf.Pow(t, 0.76f) * (1.85f + 0.55f * Mathf.Sin(j * 7.07f));
                float y = (0.51f + 0.23f * Mathf.Sin(n * 4f)) * 4f * t * (1f - t);
                Vector3 axis = new Vector3(Mathf.Cos(theta), 0f, Mathf.Sin(theta));
                Vector3 center = at + (axis * r + Vector3.up * y) * scale;
                float w = (0.89f + 0.23f * Mathf.Sin(n) + 0.5f * t) * scale, h = y * scale * 2.55f;
                float fade = start * SplashLayers.Smooth(1f, 0.48f, t);
                float lean = Vector3.Dot(axis, view.Right) * (0.42f + 0.34f * t);
                Spray(in view, j % 4, center, w, h, 0.91f * fade, lean, j % 3 == 2);
                Spray(in view, 5, center + Vector3.up * (0.32f * h), w * 1.68f, h * 1.61f, 0.84f * fade, lean, true);
            }
        }
    }
}
