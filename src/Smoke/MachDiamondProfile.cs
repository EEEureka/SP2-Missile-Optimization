using Unity.Mathematics;

namespace SP2MissileSmoke
{
    internal static class MachDiamondProfile
    {
        internal const int MaxCells = 24;
        internal const float MinLength = 0.15f, MaxLength = 120f;
        internal const float MinLengthMultiplier = 0.1f, MaxLengthMultiplier = 10f;
        internal const float MaterialBrightness = 1.65f;

        // SP2 visual tuning. The pressure ratio is read from the game atmosphere.
        internal static float2 Shape(float gameThrust, float ambientPressureRatio, bool jet)
        {
            float thrust = math.isfinite(gameThrust) ? math.max(0f, gameThrust) : SmokeExhaustHeat.ReferenceThrust;
            float power = thrust / (thrust + SmokeExhaustHeat.ReferenceThrust);
            float pressure = math.isfinite(ambientPressureRatio) ? math.saturate(ambientPressureRatio) : 1f;
            float thinAir = 1f - pressure;
            float metersPerDiameter = 16f * math.lerp(0.72f, 1.28f, power) * (1f + 0.5f * thinAir);
            float cells = 2.5f + 3.5f * power + 1.5f * thinAir - 3f * thinAir * thinAir;
            return jet ? new float2(0.68f * metersPerDiameter, cells - 1f) : new float2(metersPerDiameter, cells);
        }

        internal static int ResolveCells(float target, int previous = 0)
        {
            if (previous > 0 && math.abs(target - previous) < 0.65f) return previous;
            return (int)math.clamp(math.round(target), 1f, MaxCells);
        }

        internal static float ResolveLength(float diameter, float lengthPerDiameter, float multiplier, float? fixedLength) =>
            math.clamp(fixedLength ?? (diameter * lengthPerDiameter * multiplier), MinLength, MaxLength);

        internal static int MeshSteps(int cells) => 24 + cells * 10;

        internal static float CellCoordinate(float distance, int cells)
        {
            // Reserve a short transition at the nozzle and a clear taper after the final cell.
            float interval = 1f / (cells + 1f);
            float start = 0.32f * interval;
            float end = 1f - 0.60f * interval;
            float progress = math.saturate((distance - start) / (end - start));
            return cells * progress * (1.24f - 0.24f * progress);
        }

        internal static float4 Sample(float distance, int layer, int cells, out float radius)
        {
            float envelope = 1f - math.smoothstep(0.76f, 1f, distance);
            float cell = math.frac(CellCoordinate(distance, cells));
            float wave = math.sin(math.PI * cell);
            float rounded = wave * wave;
            float hotSpot = math.pow(rounded, 1.65f);
            float inlet = 1f - math.smoothstep(0f, 0.42f / (cells + 1f), distance);
            float cool = math.smoothstep(0.12f, 1f, distance);
            float width = (0.86f + 0.24f * math.smoothstep(0f, 0.4f, distance)) * math.sqrt(envelope);
            float glow = math.lerp(1f, 0.34f, cool);

            if (layer == 0)
            {
                radius = 0.56f * width * math.lerp(0.92f, 1f, rounded);
                return new float4(1f, math.lerp(0.36f, 0.20f, cool), math.lerp(0.14f, 0.055f, cool),
                    envelope * glow * (0.095f + 0.026f * rounded + 0.097f * inlet));
            }
            if (layer == 1)
            {
                radius = 0.36f * width * math.lerp(0.47f, 1f, rounded);
                return new float4(1f, 0.43f + 0.34f * hotSpot - 0.09f * cool,
                    0.17f + 0.42f * hotSpot - 0.09f * cool,
                    math.sqrt(envelope) * glow * (0.086f + 0.36f * hotSpot + 0.2f * inlet));
            }

            radius = 0.18f * width * math.lerp(0.54f, 1f, rounded);
            return new float4(1f, 0.77f + 0.20f * hotSpot - 0.12f * cool,
                0.51f + 0.42f * hotSpot - 0.22f * cool,
                math.sqrt(envelope) * glow * (0.076f + 0.58f * hotSpot + 0.36f * inlet));
        }

        // The shell turns about its axis to face the camera. Its projected rim is
        // tangent to the line of sight at one-quarter and three-quarters of the wrap.
        internal static float RadialOpacity(float circumference) =>
            math.pow(math.abs(math.cos(circumference * 2f * math.PI)), 2.35f);

        // A display-only bend for game missiles that have no animated nozzle angle.
        internal static float3 TurnBend(float3 previousForward, float3 forward, float dt)
        {
            if (!(dt > 0f) || dt > 0.20f || math.dot(previousForward, forward) < 0.8f)
                return float3.zero;

            float3 tangent = forward * math.dot(previousForward, forward) - previousForward;
            float3 bend = tangent * (0.17f / dt);
            const float maxBend = 0.445f;
            return bend * math.min(1f, maxBend / math.max(math.length(bend), 0.0001f));
        }
    }
}
