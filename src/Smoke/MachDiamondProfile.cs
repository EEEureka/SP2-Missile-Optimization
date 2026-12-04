using Unity.Mathematics;

namespace SP2MissileSmoke
{
    internal static class MachDiamondProfile
    {
        internal const int MaxCells = 8;
        internal const float CellOverrun = 0.18f;
        internal const float CellStart = 0.02f;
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

        internal static float4 Sample(float distance, int layer, int cells, out float radius)
        {
            float envelope = 1f - math.smoothstep(0.79f, 1f, distance);
            float cell = math.frac((cells + CellOverrun) * distance + CellStart);
            float diamond = 1f - math.abs(2f * cell - 1f);
            float hotSpot = math.pow(diamond, 3.3f);
            float nozzleGlow = 0.24f * (1f - math.smoothstep(0f, 0.052f, distance));
            float width = math.lerp(0.97f, 0.69f, distance) * envelope;
            float glow = math.lerp(1f, 0.22f, distance) * envelope;

            if (layer == 0)
            {
                radius = 0.56f * width * math.lerp(0.84f, 1f, diamond);
                return new float4(1f, 0.23f, 0.055f, glow * (0.065f + 0.045f * diamond + 0.45f * nozzleGlow));
            }
            if (layer == 1)
            {
                radius = 0.37f * width * math.lerp(0.37f, 1f, diamond);
                return new float4(1f, 0.43f + 0.43f * hotSpot, 0.13f + 0.55f * hotSpot,
                    glow * (0.060f + 0.42f * hotSpot + 0.55f * nozzleGlow));
            }

            radius = 0.18f * width * math.lerp(0.49f, 1f, diamond);
            return new float4(1f, 0.72f + 0.28f * hotSpot, 0.46f + 0.50f * hotSpot,
                glow * (0.055f + 0.67f * hotSpot + nozzleGlow));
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
