using Unity.Mathematics;

namespace SP2MissileSmoke
{
    internal static class MachDiamondProfile
    {
        internal const int MaxCells = 8;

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

        internal static float4 Sample(float distance, int layer, int cells, out float radius)
        {
            float envelope = 1f - math.smoothstep(0.86f, 1f, distance);
            float cell = 1f - math.abs(2f * math.frac((cells + 0.35f) * distance + 0.035f) - 1f);
            float compression = math.pow(1f - cell, 4f);
            float diameter = math.lerp(0.94f, 0.62f, distance) * envelope;
            float coreStrength = math.lerp(1f, 0.24f, distance) * envelope;

            if (layer == 0)
            {
                radius = 0.56f * diameter * math.lerp(0.65f, 1f, cell);
                return new float4(1f, 0.25f, 0.048f, coreStrength * (0.16f + 0.10f * cell));
            }
            if (layer == 1)
            {
                radius = 0.39f * diameter * math.lerp(0.34f, 1f, cell);
                return new float4(1f, 0.53f + 0.35f * compression, 0.18f + 0.64f * compression,
                    coreStrength * (0.23f + 0.30f * compression));
            }

            radius = 0.20f * diameter * math.lerp(0.62f, 1f, cell);
            return new float4(0.83f + 0.17f * compression, 0.76f + 0.24f * compression, 1f,
                coreStrength * (0.29f + 0.39f * compression));
        }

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
