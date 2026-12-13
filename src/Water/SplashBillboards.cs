using System.Collections.Generic;
using UnityEngine;

namespace SP2MissileOptimization.Water
{
    // Camera-facing spray in the same floating-origin space as the flight view.
    internal sealed partial class SplashBillboards
    {
        internal readonly List<Vector3> Vertices = new List<Vector3>();
        internal readonly List<Vector2> UV = new List<Vector2>();
        internal readonly List<Color32> Colors = new List<Color32>();
        internal readonly List<int> Indices = new List<int>();

        internal static Color32[] FoamPixels(int size)
        {
            var pixels = new Color32[size * size];
            for (int y = 0; y < size; y++)
            for (int x = 0; x < size; x++)
            {
                float u = (2f * x + 1f) / size - 1f;
                float v = (2f * y + 1f) / size - 1f;
                float ripples = Mathf.Sin(11f * u + 6f * v) * Mathf.Sin(13f * v - 4f * u)
                    + 0.45f * Mathf.Sin(35f * u - 17f * v) * Mathf.Cos(29f * v);
                float r2 = u * u + v * v;
                float edge = Mathf.Clamp01((0.92f - r2) * 1.35f);
                float alpha = edge * edge * (3f - 2f * edge) * Mathf.Clamp01(0.88f + 0.34f * ripples);
                pixels[y * size + x] = new Color32(255, 255, 255, (byte)Mathf.RoundToInt(255f * alpha));
            }
            return pixels;
        }

        internal void Begin()
        {
            Vertices.Clear();
            Colors.Clear();
            UV.Clear();
        }

        private void Quad(Vector3 center, Vector3 x, Vector3 y, Color32 color,
            float left, float bottom, float right, float top)
        {
            if (color.a == 0) return;
            int n = Vertices.Count;
            Vector3 a = x + y, b = x - y;
            Vertices.Add(center - a);
            Vertices.Add(center - b);
            Vertices.Add(center + a);
            Vertices.Add(center + b);
            UV.Add(new Vector2(left, bottom));
            UV.Add(new Vector2(left, top));
            UV.Add(new Vector2(right, top));
            UV.Add(new Vector2(right, bottom));
            for (int i = 0; i < 4; i++) Colors.Add(color);
            // The two triangles have the same winding for every tile. Reuse their indices.
            if (Indices.Count < (n + 4) / 4 * 6)
            {
                Indices.Add(n);
                Indices.Add(n + 1);
                Indices.Add(n + 2);
                Indices.Add(n);
                Indices.Add(n + 2);
                Indices.Add(n + 3);
            }
        }

        internal void AppendClassic(ParticleSystem.Particle[] drops, int count, Vector3 right, Vector3 up, float weight)
        {
            // Elongate the droplets along projected world up. Looking straight down
            // removes this stretch, and rolling the camera leaves the plume upright.
            Vector3 vertical = right * right.y + up * up.y;
            Vector3 x = right + vertical * (0.6f * right.y);
            Vector3 y = up + vertical * (0.6f * up.y);
            for (int i = 0; i < count; i++)
            {
                ref var drop = ref drops[i];
                Vector3 p = drop.position;
                float radius = 0.5f * drop.startSize;
                Color32 color = drop.startColor;
                color.a = (byte)Mathf.RoundToInt(color.a * weight);
                Quad(p, x * radius, y * radius, color, 0f, 0f, 1f, 1f);
            }
        }
    }
}
