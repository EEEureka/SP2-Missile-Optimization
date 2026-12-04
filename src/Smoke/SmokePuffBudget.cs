using System;
using Unity.Mathematics;

namespace SP2MissileSmoke
{
    // Each half of a straight grid can be visited from the eye outwards. Merging
    // those ordered runs costs nothing per discarded cell, even on very long spans.
    internal sealed class SmokePuffBudget
    {
        internal const int FadeStart = SmokePuffLayout.SectionBudget * 9 / 10;
        private struct Run
        {
            internal int Source, Cell, Last, Step;
            internal float DistanceSq, Delta, SecondDifference;
        }

        private Run[] _runs = Array.Empty<Run>();
        private int _count;

        internal static float Opacity(int rank)
        {
            return 1f - math.smoothstep((float)FadeStart, SmokePuffLayout.SectionBudget - 1f, rank);
        }

        internal void Clear() => _count = 0;

        internal void Point(int source, float3 offset) =>
            Append(new Run { Source = source, DistanceSq = math.lengthsq(offset) });

        internal void Grid(int source, SmokePuffLayout.Grid grid, float startDistance, float endDistance,
            float3 startFromEye, float3 segment, bool prioritizeLast = false)
        {
            int first = grid.First, last = grid.End - 1;
            if (last < first)
                return;
            if (prioritizeLast)
            {
                Append(new Run { Source = source, Cell = last, Last = last });
                if (--last < first)
                    return;
            }
            float inverseLength = 1f / (endDistance - startDistance);
            float3 step = segment * (grid.Step * inverseLength);
            float3 offset = startFromEye + segment * ((first * grid.Step - startDistance) * inverseLength);
            float stepSq = math.lengthsq(step);
            int split = first;
            if (stepSq > 0f)
                split += (int)math.clamp(math.floor(-math.dot(offset, step) / stepSq), 0f, last - first);
            float3 closest = offset + (split - first) * step;
            AddRun(source, split, first, -1, closest, -step, stepSq);
            if (split < last)
                AddRun(source, split + 1, last, 1, closest + step, step, stepSq);
        }

        private void AddRun(int source, int cell, int last, int direction, float3 offset, float3 step, float stepSq)
        {
            Append(new Run { Source = source, Cell = cell, Last = last, Step = direction,
                DistanceSq = math.lengthsq(offset), Delta = math.max(0f, 2f * math.dot(offset, step) + stepSq),
                SecondDifference = 2f * stepSq });
        }

        private void Append(Run run)
        {
            if (_count == _runs.Length)
                Array.Resize(ref _runs, math.max(16, _count * 2));
            _runs[_count++] = run;
        }

        internal void Begin()
        {
            for (int i = _count / 2 - 1; i >= 0; i--)
                SiftDown(i, _runs[i]);
        }

        internal void TakeNearest(out int source, out int cell)
        {
            Run run = _runs[0];
            source = run.Source;
            cell = run.Cell;
            if (cell == run.Last)
                run = _runs[--_count];
            else
            {
                run.Cell += run.Step;
                run.DistanceSq += run.Delta;
                run.Delta += run.SecondDifference;
            }
            if (_count > 0)
                SiftDown(0, run);
        }

        private static bool Before(in Run a, in Run b) =>
            a.DistanceSq < b.DistanceSq || (a.DistanceSq == b.DistanceSq && (a.Source < b.Source ||
                (a.Source == b.Source && a.Cell < b.Cell)));

        private void SiftDown(int index, Run run)
        {
            for (int child = index * 2 + 1; child < _count; child = index * 2 + 1)
            {
                if (child + 1 < _count && Before(_runs[child + 1], _runs[child]))
                    child++;
                if (!Before(_runs[child], run))
                    break;
                _runs[index] = _runs[child];
                index = child;
            }
            _runs[index] = run;
        }
    }
}
