using System;
using Unity.Mathematics;

namespace SP2MissileSmoke
{
    // Sort a compact key instead of moving a whole puff at every comparison.
    internal sealed class SmokeDepthOrder
    {
        private ulong[] _keys = Array.Empty<ulong>();

        internal int this[int sortedIndex] => (int)_keys[sortedIndex];
        internal uint DepthKey(int sortedIndex) => (uint)(_keys[sortedIndex] >> 32);

        internal void Add(int index, float depth)
        {
            if (index >= _keys.Length)
                Array.Resize(ref _keys, math.max(64, index * 2));

            // Descending float order, including positions behind the world origin.
            // Match Single.CompareTo for equal zeroes and put NaNs last.
            uint bits = depth == 0f ? 0u : math.asuint(depth);
            uint key = (bits & 0x80000000u) == 0u ? bits ^ 0x7fffffffu : bits;
            if (math.isnan(depth))
                key = uint.MaxValue;
            _keys[index] = ((ulong)key << 32) | (uint)index;
        }

        internal void Sort(int count) => Array.Sort(_keys, 0, count);

        private int[] _bins;
        private ulong[] _scratch;

        // Volume spans arrive in index order. A stable radix sort on just
        // the high half preserves the original tie-break for equal depths.
        internal void SortSequential(int count)
        {
            if (count < 1024) { Sort(count); return; }
            if (_bins == null) _bins = new int[256];
            if (_scratch == null || _scratch.Length < count) _scratch = new ulong[_keys.Length];
            var src = _keys;
            var dst = _scratch;
            for (int shift = 32; shift < 64; shift += 8)
            {
                Array.Clear(_bins, 0, 256);
                for (int i = 0; i < count; ++i) ++_bins[(int)(src[i] >> shift) & 255];
                int offset = 0;
                for (int b = 0; b < 256; ++b)
                {
                    int bucket = _bins[b];
                    _bins[b] = offset;
                    offset += bucket;
                }
                for (int i = 0; i < count; ++i)
                {
                    ulong key = src[i];
                    dst[_bins[(int)(key >> shift) & 255]++] = key;
                }
                var swap = src; src = dst; dst = swap;
            }
        }
    }

    // Merge the already sorted trails without sorting all particles again on the main thread.
    // For identical depths the source index breaks ties. Add the flame stream last.
    internal sealed class SmokeDepthMerge
    {
        private struct Cursor
        {
            internal SmokeDepthOrder Order;
            internal int Rank, Count;
        }

        private Cursor[] _streams = new Cursor[16];
        private ulong[] _heap = new ulong[16];
        private int _count;

        internal void Add(SmokeDepthOrder order, int count, int source)
        {
            if (count == 0) return;
            if (source >= _streams.Length)
            {
                int capacity = math.ceilpow2(source + 1);
                Array.Resize(ref _streams, capacity);
                Array.Resize(ref _heap, capacity);
            }
            _streams[source] = new Cursor { Order = order, Count = count };
            ulong key = ((ulong)order.DepthKey(0) << 32) | (uint)source;
            int i = _count++;
            while (i > 0)
            {
                int parent = (i - 1) >> 1;
                if (_heap[parent] <= key) break;
                _heap[i] = _heap[parent];
                i = parent;
            }
            _heap[i] = key;
        }

        internal bool Next(out int source, out int rank)
        {
            if (_count == 0)
            {
                source = rank = -1;
                return false;
            }
            source = (int)_heap[0];
            ref Cursor cursor = ref _streams[source];
            rank = cursor.Rank++;
            ulong key;
            if (cursor.Rank == cursor.Count)
            {
                cursor = default;
                key = _heap[--_count];
                if (_count == 0) return true;
            }
            else key = ((ulong)cursor.Order.DepthKey(cursor.Rank) << 32) | (uint)source;
            int i = 0;
            while (2 * i + 1 < _count)
            {
                int child = 2 * i + 1;
                if (child + 1 < _count && _heap[child + 1] < _heap[child]) child++;
                if (_heap[child] >= key) break;
                _heap[i] = _heap[child];
                i = child;
            }
            _heap[i] = key;
            return true;
        }

        internal void Clear()
        {
            if (_count != 0) Array.Clear(_streams, 0, _streams.Length);
            _count = 0;
        }
    }
}
