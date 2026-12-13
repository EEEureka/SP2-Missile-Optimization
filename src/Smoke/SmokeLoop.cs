using Unity.Mathematics;

namespace SP2MissileSmoke
{
    // Each row ends with a copy of its first frame. URP can interpolate 24 -> 0
    // without fetching a different sequence, including on the CPU mesh path.
    internal static class SmokeLoop
    {
        internal const int Frames = 25, Columns = Frames + 1, Rows = 4;
        internal const float LongStart = 0.1f, MaxShortLife = 0.8f;
        internal const float OpeningSeconds = .20f;

        // Both the history and atlas start small. Give the veil a single visual
        // opening curve so that multiplying those two ramps cannot pinch the core.
        internal static float OpeningRadius(float seconds, float travel, float baseWidth, float stageScale)
        {
            float expanded = baseWidth * math.max(1f, stageScale);
            float progress = math.max(seconds / .14f, travel / math.max(.01f, 10f * expanded));
            float remaining = 1f - math.saturate(progress);
            return .60f * baseWidth + .52f * (expanded - baseWidth) *
                (1f - remaining * remaining * remaining);
        }

        internal static float OpeningDetail(float seconds) => math.smoothstep(.035f, OpeningSeconds, seconds);

        // Samples at 0, 20, 30, 40, 50, 60, 80 and 100 percent of layer life.
        // Components are spatial distortion, radius and opacity.
        private static readonly float3[] Short = {
            new float3(.002f,.311f,.008f), new float3(.773f,.610f,.847f),
            new float3(1f,.720f,.784f), new float3(1f,.801f,.610f),
            new float3(1f,.860f,.397f), new float3(1f,.905f,.217f),
            new float3(1f,.963f,.040f), new float3(1f,1f,0f)
        };
        private static readonly float3[] Long = {
            new float3(.009f,.485f,0f), new float3(.009f,.718f,1f),
            new float3(.370f,.798f,1f), new float3(.728f,.856f,1f),
            new float3(.963f,.899f,1f), new float3(1f,.930f,.567f),
            new float3(1f,.973f,.093f), new float3(1f,1f,0f)
        };

        internal static float3 Envelope(bool shortLayer, float age, float seconds)
        {
            float u = math.saturate(age);
            float index = u < .2f ? 5f * u : u < .6f ? 10f * u - 1f : 5f * u + 2f;
            int start = math.clamp((int)index, 0, 6);
            var curve = shortLayer ? Short : Long;
            float3 value = math.lerp(curve[start], curve[start + 1], index - start);
            // A long user-selected lifetime must not leave a gap when the short layer fades.
            if (!shortLayer && u < .2f)
                value.z = math.max(value.z, math.smoothstep(0f, .55f, seconds));
            return value;
        }

        internal readonly struct Pattern
        {
            internal readonly float Life, Rate, Phase, Size, Twist;
            internal readonly float2 Scatter;
            internal readonly int Variant;
            internal readonly bool MirrorX, MirrorY;

            internal Pattern(uint stripSeed, float distance, bool shortLayer, float lifetime)
            {
                uint seed = math.hash(new uint3(stripSeed, math.asuint(distance), shortLayer ? 1u : 2u));
                var random = new Unity.Mathematics.Random(seed | 1u);
                Life = shortLayer ? math.min(lifetime, random.NextFloat(.7f, MaxShortLife)) : lifetime;
                Rate = shortLayer ? random.NextFloat(1.5f, 2f) : random.NextFloat(2f, 4f);
                Phase = random.NextFloat();
                Size = shortLayer ? random.NextFloat(.8f, 1.2f) : random.NextFloat(.9f, 1.1f);
                Twist = random.NextFloat(-.36f, .36f);
                Variant = random.NextInt(2);
                MirrorX = random.NextBool();
                MirrorY = !shortLayer && random.NextBool();
                Scatter = random.NextFloat2(-.28f, .28f);
            }

            internal float Frame(bool shortLayer, float age)
            {
                float time = shortLayer ? age * (1.35f - .35f * age) : age;
                return math.frac(Phase + time * Rate) * Frames;
            }
        }

        internal static float3 Offset(float3 absolutePosition, bool shortLayer, float strength, float limit)
        {
            if (strength <= 0f || limit <= 0f)
                return float3.zero;
            float3 gradient = SmokeGradient.At(absolutePosition * (shortLayer ? .05f : .01f));
            float3 offset = gradient * (strength * (shortLayer ? .15f : 1.5f));
            return offset * math.min(1f, limit * math.rsqrt(math.max(1e-8f, math.lengthsq(offset))));
        }
    }
}
