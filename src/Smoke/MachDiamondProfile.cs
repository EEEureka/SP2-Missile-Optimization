using Unity.Mathematics;

namespace SP2MissileSmoke
{
    internal struct MachDiamondBand
    {
        internal int Cells;
        internal float Start, End;
    }

    internal static class MachDiamondProfile
    {
        internal const int MaxCells = 24;
        internal const float MinLength = 0.15f, MaxLength = 120f;
        internal const float WidthMultiplier = 1.5f, LengthMultiplier = 1.5f;
        internal const float MaterialBrightness = 1.65f;
        internal const float BendResponseSeconds = 0.028f;
        internal const float BendPoseHoldSeconds = 0.044f;
        private const float FirstCellStart = 0.095f, LastCellEnd = 0.79f;

        // SP2 visual tuning. The pressure ratio is read from the game atmosphere.
        internal static float LengthPerDiameter(float gameThrust, float ambientPressureRatio, bool jet)
        {
            float thrust = math.isfinite(gameThrust) ? math.max(0f, gameThrust) : SmokeExhaustHeat.ReferenceThrust;
            float power = thrust / (thrust + SmokeExhaustHeat.ReferenceThrust);
            float thinAir = 1f - Pressure(ambientPressureRatio);
            float length = 16f * math.lerp(0.72f, 1.28f, power) * (1f + 0.5f * thinAir);
            return jet ? 0.68f * length : length;
        }

        private static float Pressure(float ratio) => math.isfinite(ratio) ? math.saturate(ratio) : 1f;

        internal static MachDiamondBand RingBand(float length, float diameter, float nozzleDiameter,
            float ambientPressureRatio, bool jet, int previousAuto)
        {
            float pressure = Pressure(ambientPressureRatio);
            // World-space dimensions for the game effect. Extra tail length does not stretch the cells.
            float start = math.min(0.62f * nozzleDiameter, 0.18f * length);
            float limit = math.min(0.71f * length, (jet ? 6.7f : 10.9f) * diameter);
            float spacing = nozzleDiameter * (jet ? 1.58f : 1.9f) * math.lerp(1.35f, 1f, pressure);
            float visibility = math.smoothstep(0.035f, 0.72f, pressure);
            float available = math.max(0f, limit - start);
            float countTarget = visibility * available / spacing;
            int cells = (int)math.clamp(math.floor(countTarget), 0f, MaxCells);
            if (visibility > 0f && previousAuto >= 0 && previousAuto <= MaxCells &&
                countTarget >= previousAuto - 0.14f && countTarget < previousAuto + 1.14f)
                cells = previousAuto;
            float width = math.min(available, (cells == 0 ? 0.68f * nozzleDiameter : cells * spacing));
            return new MachDiamondBand { Cells = cells, Start = start / length, End = (start + width) / length };
        }

        internal static float ResolveLength(float diameter, float lengthPerDiameter) =>
            math.clamp(diameter * lengthPerDiameter * LengthMultiplier, MinLength, MaxLength);

        internal static float Expansion(float ambientPressureRatio, bool jet)
        {
            return (1f - math.smoothstep(0.02f, 1f, Pressure(ambientPressureRatio))) * (jet ? 0.6f : 1f);
        }

        internal static int MeshSteps(int cells) => 24 + cells * 10;

        internal static float CellCoordinate(float distance, int cells)
        {
            // Keep the nozzle transition and diffuse tip independent of the ring count.
            float progress = math.saturate((distance - FirstCellStart) / (LastCellEnd - FirstCellStart));
            return cells * progress * (1.24f - 0.24f * progress);
        }

        // Axial blend coefficients for the core. Outer flame vertices keep their full length.
        internal static float3 CoreAxis(float distance)
        {
            if (distance <= FirstCellStart)
                return new float3(0f, distance / FirstCellStart, 0f);
            if (distance <= LastCellEnd)
            {
                float phase = (distance - FirstCellStart) / (LastCellEnd - FirstCellStart);
                return new float3(0f, 1f - phase, phase);
            }
            float tail = (distance - LastCellEnd) / (1f - LastCellEnd);
            return new float3(tail, 0f, 1f - tail);
        }

        internal static float4 Sample(float distance, int layer, int cells, out float radius, float expansion = 0f)
        {
            float spread = math.smoothstep(0f, 0.30f, distance);
            float shoulder = math.smoothstep(0.38f, 0.83f, distance);
            float narrow = 0.445f + 0.115f * spread - 0.115f * shoulder;
            float wide = 0.445f + 0.685f * spread - 0.17f * shoulder;
            float outerWidth = math.lerp(narrow, wide, expansion);
            float outerTaper = math.pow(1f - math.smoothstep(0.67f, 1f, distance), 0.60f);
            float tailOpacity = 1f - math.smoothstep(0.36f, 0.98f, distance);
            float root = 1f - math.smoothstep(0.008f, FirstCellStart, distance);
            float cool = math.smoothstep(0.12f, 0.96f, distance);

            if (layer == 0)
            {
                radius = outerWidth * outerTaper;
                float alpha = tailOpacity * (0.18f + 0.05f * root - 0.045f * cool);
                return new float4(1f, math.lerp(0.33f, 0.18f, cool), math.lerp(0.13f, 0.06f, cool), alpha);
            }

            float cell = math.frac(CellCoordinate(distance, cells));
            float wave = math.sin(math.PI * cell);
            float diamond = 1f - math.abs(2f * cell - 1f);
            float ringPosition = math.saturate((distance - FirstCellStart) / (LastCellEnd - FirstCellStart));
            float contrast = math.lerp(1f, 0.19f, math.smoothstep(0.07f, 1f, ringPosition));
            float cellWidth = math.lerp(diamond, wave * wave, 0.24f) * math.sqrt(contrast);
            float hotSpot = math.pow(diamond, 1.22f) * contrast;
            float coreTaper = 1f - math.smoothstep(0.66f, 0.96f, distance);
            float coreWidth = math.lerp(narrow, outerWidth, 0.43f) * outerTaper;
            float coreGlow = coreTaper * math.lerp(1f, 0.57f, cool);
            if (layer == 1)
            {
                radius = coreWidth * (0.31f + 0.36f * cellWidth + 0.20f * root);
                return new float4(1f, 0.48f + 0.25f * hotSpot + 0.20f * root - 0.10f * cool,
                    0.18f + 0.41f * hotSpot + 0.34f * root - 0.08f * cool,
                    coreGlow * (0.066f + 0.36f * hotSpot + 0.31f * root));
            }

            radius = coreWidth * (0.14f + 0.24f * cellWidth + 0.25f * root);
            return new float4(1f, 0.72f + 0.24f * hotSpot + 0.24f * root - 0.14f * cool,
                0.42f + 0.49f * hotSpot + 0.50f * root - 0.20f * cool,
                coreGlow * (0.074f + 0.52f * hotSpot + 0.45f * root));
        }

        internal static float RadialOpacity(float circumference, float distance = 0f)
        {
            float angle = circumference * (2f * math.PI);
            float rim = math.pow(math.abs(math.cos(angle)), math.lerp(2.2f, 3.6f, distance));
            float textureWeight = math.smoothstep(0.035f, 0.25f, distance);
            float streams = 0.07f * math.sin(angle * 3f + 22f * distance) +
                0.045f * math.sin(angle * 7f - 68f * distance);
            return math.saturate(rim * (1f - textureWeight * (0.11f + streams)));
        }

        // A small visual waver down the plume, pinned to the nozzle at zero distance.
        internal static float2 Waver(float distance)
        {
            float weight = 0.18f * math.smoothstep(0.12f, 0.95f, distance);
            return new float2(math.sin(6.6f * distance), math.sin(8.4f * distance + 1.4f)) * weight;
        }

        // A display-only bend for game missiles that have no animated nozzle angle.
        internal static float3 TurnBend(float3 previousForward, float3 forward, float dt)
        {
            if (!(dt > 0f) || dt > 0.20f || math.dot(previousForward, forward) < 0.8f)
                return float3.zero;

            float3 tangent = forward * math.dot(previousForward, forward) - previousForward;
            float3 bend = tangent * (0.29f / dt);
            const float maxBend = 0.70f;
            return bend * math.min(1f, maxBend / math.max(math.length(bend), 0.0001f));
        }

        internal static bool NativeNozzleMoved(float3 restAft, float3 nozzleAft) =>
            math.dot(restAft, nozzleAft) < 0.99990f;
    }
}
