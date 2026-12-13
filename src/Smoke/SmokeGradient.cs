using Unity.Mathematics;

namespace SP2MissileSmoke
{
    // Gradient of the 3D simplex field used by Unity.Mathematics.noise.snoise.
    // Only lattice permutations and corner directions repeat. Keep the original
    // unrounded position and evaluate the four corner weights for every puff.
    internal static class SmokeGradient
    {
        private const int Period = 289;
        private static readonly int[] Permutation = new int[2 * Period];
        private static readonly float3[] Directions = new float3[Period];

        static SmokeGradient()
        {
            for (int i = 0; i < Period; i++)
            {
                Permutation[i] = Permutation[i + Period] = ((34 * i + 1) * i) % Period;
                // Map a 7 by 7 grid onto an octahedron, then apply the same
                // normalization as the reference field.
                int cell = i % 49;
                const float bias = .5f / 7f - 1f;
                float u = (cell / 7) * (2f / 7f) + bias;
                float v = (cell % 7) * (2f / 7f) + bias;
                float h = 1f - math.abs(u) - math.abs(v);
                if (h <= 0f)
                {
                    u += u < 0f ? 1f : -1f;
                    v += v < 0f ? 1f : -1f;
                }
                var g = new float3(u, v, h);
                Directions[i] = g * (1.7928429f - .85373473f * math.dot(g, g));
            }
        }

        private static int Wrap(float cell) => (int)(cell - math.floor(cell * (1f / Period)) * Period);

        private static float3 Direction(int x, int y, int z) =>
            Directions[Permutation[x + Permutation[y + Permutation[z]]]];

        internal static float3 At(float3 position)
        {
            const float skew = 1f / 3f, unskew = 1f / 6f;
            float3 cell = math.floor(position + math.dot(position, new float3(skew)));
            int x = Wrap(cell.x), y = Wrap(cell.y), z = Wrap(cell.z);
            if ((uint)x >= Period || (uint)y >= Period || (uint)z >= Period)
            {
                noise.snoise(position, out float3 original);
                return original;
            }

            float3 a = (position - cell) + math.dot(cell, new float3(unskew));
            // Preserve step() tie-breaking on edges and at the origin.
            int xy = a.x >= a.y ? 1 : 0, yz = a.y >= a.z ? 1 : 0, zx = a.z >= a.x ? 1 : 0;
            int bx = xy & (1 - zx), by = yz & (1 - xy), bz = zx & (1 - yz);
            int cx = xy | (1 - zx), cy = yz | (1 - xy), cz = zx | (1 - yz);
            float3 b = (a - new float3(bx, by, bz)) + unskew;
            float3 c = (a - new float3(cx, cy, cz)) + skew;
            float3 d = a - .5f;
            float3 ga = Direction(x, y, z);
            float3 gb = Direction(x + bx, y + by, z + bz);
            float3 gc = Direction(x + cx, y + cy, z + cz);
            float3 gd = Direction(x + 1, y + 1, z + 1);

            // Differentiate the fourth-power kernel. Accumulate the two terms
            // separately to keep floating point evaluation in the original order.
            float4 w = math.max(.6f - new float4(math.dot(a,a), math.dot(b,b), math.dot(c,c), math.dot(d,d)), 0f);
            float4 w2 = w * w, w4 = w2 * w2;
            float4 slope = w2 * w * new float4(math.dot(ga,a), math.dot(gb,b), math.dot(gc,c), math.dot(gd,d));
            float3 derivative = -8f * (slope.x * a + slope.y * b + slope.z * c + slope.w * d);
            derivative += w4.x * ga + w4.y * gb + w4.z * gc + w4.w * gd;
            return derivative * 42f;
        }
    }
}
