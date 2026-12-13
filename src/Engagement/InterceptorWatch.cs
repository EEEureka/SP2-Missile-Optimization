using System;

namespace SP2MissileOptimization.Engagement
{
    // 一次拦截尝试的飞行状态监测：比能量与弹目距离的短窗趋势。
    //
    // 为什么用比能量（J/kg）而不是速度：高抛弹在爬升段把动能换成势能，速度低但总能量高；
    // 掠海弹贴着海平面，速度也可能不高。单看速度会把这两种情况误判成"失去机动"。
    //
    // 具体能量 e = ½v² + g·h，h 取绝对高度减绝对海平面，两枚弹质量不同也能直接比。
    internal sealed class InterceptorWatch
    {
        // 1 秒窗口、0.25 秒一点，最多 6 点。斜率用最小二乘。
        private const int Capacity = 6;
        private const float SampleInterval = 0.25f;

        private struct Sample
        {
            internal float Time;
            internal float MissileEnergy;
            internal float TargetEnergy;
            internal float Range;
        }

        private readonly Sample[] _samples = new Sample[Capacity];
        private int _count;
        private int _next;

        // 发射时刻，用于宽限期。
        internal float FiredAt;

        // 以下三个是各判据首次成立的时刻，不成立时归零，用来做"连续 N 秒"。
        internal float TurnSince;
        internal float RecedeSince;
        internal float EnergySince;

        // 最近一次趋势。样本不足时为 0，等价于只用瞬时判据。
        internal float MissileEnergyRate;
        internal float TargetEnergyRate;
        internal bool HasTrend;

        internal float LatestRange { get; private set; }

        internal void Reset(float firedAt)
        {
            FiredAt = firedAt;
            TurnSince = 0f;
            RecedeSince = 0f;
            EnergySince = 0f;
            MissileEnergyRate = 0f;
            TargetEnergyRate = 0f;
            HasTrend = false;
            LatestRange = 0f;
            _count = 0;
            _next = 0;
        }

        // 采样。missileEnergy / targetEnergy 是比能量（J/kg），range 是弹目距离（米）。
        internal void Observe(float now, float missileEnergy, float targetEnergy, float range)
        {
            LatestRange = range;
            if (_count > 0 && now - Newest().Time < SampleInterval)
            {
                return;
            }

            _samples[_next] = new Sample
            {
                Time = now,
                MissileEnergy = missileEnergy,
                TargetEnergy = targetEnergy,
                Range = range
            };

            _next = (_next + 1) % Capacity;
            if (_count < Capacity)
            {
                ++_count;
            }

            HasTrend = _count >= 3;
            if (HasTrend)
            {
                MissileEnergyRate = Slope(true);
                TargetEnergyRate = Slope(false);
            }
        }

        // 以最新样本为原点做最小二乘。绝对时间数值很大，先相对化避免精度损失。
        private float Slope(bool missile)
        {
            Sample newest = Newest();
            float st = 0f, sy = 0f, stt = 0f, sty = 0f;
            for (int i = 0; i < _count; i++)
            {
                Sample sample = At(i);
                float t = sample.Time - newest.Time;
                float y = missile ? sample.MissileEnergy : sample.TargetEnergy;
                st += t;
                sy += y;
                stt += t * t;
                sty += t * y;
            }

            float denominator = _count * stt - st * st;
            if (Math.Abs(denominator) < 1e-4f)
            {
                return 0f;
            }

            float slope = (_count * sty - st * sy) / denominator;
            return EngagementMath.IsFinite(slope) ? slope : 0f;
        }

        private Sample Newest() => _samples[(_next - 1 + Capacity) % Capacity];

        private Sample At(int index) =>
            _samples[(_next - _count + index + Capacity * 2) % Capacity];
    }
}
