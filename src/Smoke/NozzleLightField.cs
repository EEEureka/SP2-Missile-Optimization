using System.Collections.Generic;
using Unity.Mathematics;

namespace SP2MissileSmoke
{
    // All positions are relative to the current floating origin, including lights on
    // other missiles. Index each lamp once in every cell touched by its range.
    internal sealed class NozzleLightField
    {
        private struct Lamp
        {
            internal float3 Position;
            internal float Intensity, InverseRangeSq;
            internal int Next;
        }

        private static readonly float CellSize = math.sqrt(MissileSmokePreset.NozzleLightRangeSquared);
        private static readonly float InverseCellSize = 1f / CellSize;
        private readonly Dictionary<int3, int> _cells = new Dictionary<int3, int>();
        private readonly List<Lamp> _lamps = new List<Lamp>();
        private float3 _min, _max;
        internal bool Empty => _lamps.Count == 0;

        internal void Clear()
        {
            _cells.Clear();
            _lamps.Clear();
        }

        private static int3 CellAt(float3 position) => (int3)math.floor(position * InverseCellSize);

        internal void Add(float3 position, float intensity, float range)
        {
            if (!math.all(math.isfinite(position)) || !math.isfinite(intensity) || intensity <= 0f ||
                !math.isfinite(range) || range < .001f) return;
            range = math.min(range, CellSize);
            _min = Empty ? position - range : math.min(_min, position - range);
            _max = Empty ? position + range : math.max(_max, position + range);
            var lamp = new Lamp { Position = position, Intensity = intensity, InverseRangeSq = 1f / (range * range) };
            int3 min = CellAt(position - range), max = CellAt(position + range);
            for (int z = min.z; z <= max.z; z++)
            for (int y = min.y; y <= max.y; y++)
            for (int x = min.x; x <= max.x; x++)
            {
                var cell = new int3(x, y, z);
                lamp.Next = _cells.TryGetValue(cell, out int index) ? index : -1;
                _cells[cell] = _lamps.Count;
                _lamps.Add(lamp);
            }
        }

        internal float Sample(float3 position) => Evaluate(position, false).w;
        internal float4 Probe(float3 position) => Evaluate(position, true);

        // W is the bounded sum of incident light. XYZ is its spatial derivative,
        // so a wide plume can be brighter on the side facing the engine without
        // walking a list of lamps at every pixel and every ray step.
        private float4 Evaluate(float3 position, bool gradient)
        {
            // Most of a long trail lies well behind every active light.
            if (position.x < _min.x || position.x > _max.x || position.y < _min.y ||
                position.y > _max.y || position.z < _min.z || position.z > _max.z) return default;
            if (!_cells.TryGetValue(CellAt(position), out int index)) return default;
            float3 slope = 0f;
            float energy = 0f;
            while (index >= 0)
            {
                var lamp = _lamps[index];
                index = lamp.Next;
                float3 toward = lamp.Position - position;
                energy += MissileSmokePreset.NozzleSmokeEnergy(math.lengthsq(toward),
                    lamp.Intensity, lamp.InverseRangeSq, out float gain);
                if (gradient) slope += toward * gain;
            }
            float compression = 1f / (1f + energy);
            return new float4(slope * (compression * compression), energy * compression);
        }
    }
}
