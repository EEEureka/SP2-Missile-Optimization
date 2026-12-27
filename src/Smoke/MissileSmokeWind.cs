using System;
using System.Collections.Generic;
using Assets.Scripts.Environment.Wind;
using Assets.Scripts.Flight;
using Unity.Collections;
using Unity.Mathematics;

namespace SP2MissileSmoke
{
    internal sealed class MissileSmokeWind : IDisposable
    {
        private const int SampleCount = 9;
        private const float SampleInterval = 0.125f;
        // LateUpdate gathers due trails and resolves them synchronously on the
        // main thread before any history workers read or advance the parcels.
        private static readonly List<SmokeTrailHistory> Pending = new List<SmokeTrailHistory>(64);
        private static NativeArray<float3> _positions, _velocities;
        private static int _samples, _owners;
        private float _untilSample;
        private bool _disabled, _disposed;

        internal MissileSmokeWind() { ++_owners; }

        internal void Sample(SmokeTrailHistory history, float3 worldOffset, float deltaTime, float influence)
        {
            Queue(history, deltaTime, influence);
            Flush(worldOffset);
        }

        internal void Queue(SmokeTrailHistory history, float deltaTime, float influence)
        {
            if (_disposed) return;
            int count = history.Sections.Count;
            if (influence <= 0f || count == 0)
            {
                if (!_disabled && count != 0) ClearWind(history);
                _disabled = count != 0;
                _untilSample = 0f;
                return;
            }
            _disabled = false;
            _untilSample -= deltaTime;
            if (_untilSample > 0f)
                return;
            _untilSample = SampleInterval;
            Pending.Add(history);
            _samples += math.min(count, SampleCount);
        }

        internal static void Flush(float3 worldOffset)
        {
            if (_samples == 0) return;
            try
            {
                WindQueryManager manager = WindQueryManager.Instance;
                FlightSceneScript scene = FlightSceneScript.Instance;
                if (manager == null || scene == null || scene.WindManager == null)
                {
                    foreach (var history in Pending) ClearWind(history);
                    return;
                }

                EnsureCapacity(_samples);
                int offset = 0;
                foreach (var history in Pending)
                {
                    int count = history.Sections.Count;
                    int samples = math.min(count, SampleCount);
                    for (int sample = 0; sample < samples; ++sample)
                    {
                        int index = samples == 1 ? 0 : sample * (count - 1) / (samples - 1);
                        _positions[offset++] = history.Sections[index].Position - worldOffset;
                    }
                }
                manager.QueryWindVelocity(_positions.GetSubArray(0, _samples), _velocities.GetSubArray(0, _samples));
                offset = 0;
                foreach (var history in Pending) offset += Apply(history, offset);
            }
            catch (Exception)
            {
                // A scene change can invalidate the wind manager during a query.
                // Never apply stale or partially written results to a different trail.
                foreach (var history in Pending) ClearWind(history);
            }
            finally
            {
                Clear();
            }
        }

        private static int Apply(SmokeTrailHistory history, int offset)
        {
            int count = history.Sections.Count;
            int samples = math.min(count, SampleCount);
            float3 previous = _velocities[offset];
            history.SetWind(0, previous);
            int previousIndex = 0;
            for (int sample = 1; sample < samples; sample++)
            {
                float3 current = _velocities[offset+sample];
                int end = sample * (count - 1) / (samples - 1);
                for (int index = previousIndex + 1; index <= end; index++)
                {
                    float t = (float)(index - previousIndex) / (end - previousIndex);
                    history.SetWind(index, math.lerp(previous, current, t));
                }
                previous = current;
                previousIndex = end;
            }
            return samples;
        }

        private static void ClearWind(SmokeTrailHistory history)
        {
            for (int i = 0; i < history.Sections.Count; ++i) history.SetWind(i, float3.zero);
        }

        internal static void Clear()
        {
            Pending.Clear();
            _samples = 0;
        }

        private static void EnsureCapacity(int samples)
        {
            if (_positions.IsCreated && _velocities.IsCreated && _positions.Length >= samples) return;
            ReleaseBuffers();
            int size = math.ceilpow2(samples);
            _positions = new NativeArray<float3>(size, Allocator.Persistent);
            try
            {
                _velocities = new NativeArray<float3>(size, Allocator.Persistent);
            }
            catch
            {
                ReleaseBuffers();
                throw;
            }
        }

        private static void ReleaseBuffers()
        {
            if (_positions.IsCreated)
                _positions.Dispose();
            if (_velocities.IsCreated)
                _velocities.Dispose();
        }

        internal static void Shutdown()
        {
            Clear();
            ReleaseBuffers();
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            if (--_owners == 0) Shutdown();
        }
    }
}
