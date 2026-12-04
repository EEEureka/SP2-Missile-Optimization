using System;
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
        private NativeArray<float3> _positions;
        private NativeArray<float3> _velocities;
        private float _untilSample;

        internal void Sample(SmokeTrailHistory history, float3 worldOffset, float deltaTime, float influence)
        {
            int count = history.Sections.Count;
            if (influence <= 0f || count == 0)
            {
                _untilSample = 0f;
                return;
            }
            _untilSample -= deltaTime;
            if (_untilSample > 0f)
                return;
            _untilSample = SampleInterval;

            WindQueryManager manager = WindQueryManager.Instance;
            FlightSceneScript scene = FlightSceneScript.Instance;
            if (manager == null || scene == null || scene.WindManager == null)
            {
                for (int index = 0; index < count; index++)
                    history.SetWind(index, float3.zero);
                return;
            }

            if (!_positions.IsCreated)
            {
                _positions = new NativeArray<float3>(SampleCount, Allocator.Persistent);
                _velocities = new NativeArray<float3>(SampleCount, Allocator.Persistent);
            }
            int samples = math.min(count, SampleCount);
            for (int sample = 0; sample < samples; sample++)
            {
                int index = samples == 1 ? 0 : sample * (count - 1) / (samples - 1);
                _positions[sample] = history.Sections[index].Position - worldOffset;
            }
            manager.QueryWindVelocity(_positions.GetSubArray(0, samples), _velocities.GetSubArray(0, samples));
            history.SetWind(0, _velocities[0]);
            int previousIndex = 0;
            for (int sample = 1; sample < samples; sample++)
            {
                int end = sample * (count - 1) / (samples - 1);
                for (int index = previousIndex + 1; index <= end; index++)
                {
                    float t = (float)(index - previousIndex) / (end - previousIndex);
                    history.SetWind(index, math.lerp(_velocities[sample - 1], _velocities[sample], t));
                }
                previousIndex = end;
            }
        }

        public void Dispose()
        {
            if (_positions.IsCreated)
                _positions.Dispose();
            if (_velocities.IsCreated)
                _velocities.Dispose();
        }
    }
}
