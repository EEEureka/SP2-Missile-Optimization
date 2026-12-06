using Unity.Mathematics;

namespace SP2MissileSmoke
{
    internal enum NozzleVisualSource
    {
        BodyEstimate,
        NativeNozzle,
        NativeThrust
    }

    internal struct NozzleVisualTransition
    {
        internal const float Duration = 0.10f;
        private float3 _neutral, _shown, _from;
        private float _elapsed;
        private NozzleVisualSource _source;
        private bool _hasDeflected;

        internal void Reset(float3 neutral)
        {
            _neutral = _shown = _from = neutral;
            _elapsed = Duration;
            _source = NozzleVisualSource.BodyEstimate;
            _hasDeflected = false;
        }

        internal float3 Sample(float3 requested, NozzleVisualSource source, float dt)
        {
            if (!(dt > 0f) || !math.isfinite(dt))
                return _shown;

            bool firstDeflection = !_hasDeflected && MachDiamondProfile.NativeNozzleMoved(_neutral, requested);
            if (firstDeflection || source != _source)
            {
                // Start at the last displayed local angle so body rotation itself never lags.
                _from = _shown;
                _elapsed = 0f;
            }
            _hasDeflected |= firstDeflection;
            _source = source;
            _elapsed = math.min(_elapsed + dt, Duration);
            float blend = math.smoothstep(0f, Duration, _elapsed);
            _shown = _elapsed >= Duration ? requested :
                math.normalizesafe(math.lerp(_from, requested, blend), _from);
            return _shown;
        }
    }
}
