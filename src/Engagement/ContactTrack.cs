using UnityEngine;

namespace SP2MissileOptimization.Engagement
{
    // 单个目标的位置样本管道：把目标接口逐帧给的原始快照整理成可用的运动估计。
    // 三条真实约束（源码核实，不是假设）：
    //   · 样本时刻必须用调用方传入的模拟时间（FlightSceneNetworkScript.PhysicsTime），
    //     不能用 Time.time：暂停、变速和网络补帧都会让两者分叉。
    //   · 远端玩家位置被 LERP 吸附：跳变 > 100m 时游戏直接瞬移，其余按速度相关系数插值，
    //     所以单帧位移可能不连续，不能无条件当成速度。
    //   · Aircraft.Velocity 走 Unreliable 通道，丢包时一直返回旧值，且游戏本体不做平滑，
    //     所以速度字段只能兜底，并且必须与差分公司交叉校验。
    // 浮动原点切换会改写所有 transform 位置。调用方传入的已是绝对坐标，本类不做转换，
    // 只用位移自洽性检查兜住：坐标系整体跳变造成的位移只当位置更新，不参与差分并降档。
    internal sealed class ContactTrack
    {
        // 差分只需要相邻两帧，多留几帧给丢包后的重连；超出按环形缓冲滚掉。
        private const int SampleCapacity = 8;

        // 差分与速度字段的交叉校验容差：偏差超过 max(绝对下限, 相对系数 × 速度) 即判不自洽。
        // 差分仍然优先使用，但这次观测不能报可靠（决策文档第三节要求两个来源相互校验）。
        private const float FieldAgreementAbsolute = 15f;
        private const float FieldAgreementRelative = 0.5f;

        // 一个观测样本。Continuous 表示它与前一样本之间的位移落在速度上界内。
        private struct Sample
        {
            internal float Time;
            internal Vector3 Position;
            internal Vector3 ReportedVelocity;
            internal bool HasReportedVelocity;
            internal bool Continuous;
        }

        private readonly Sample[] _samples = new Sample[SampleCapacity];
        private int _count, _next;
        private Vector3 _velocity;
        private bool _hasVelocity;
        // 最近一次观测自己能达到的档次。查询时再按样本年龄往下调。
        private ConfidenceTier _observedTier;

        // 追加一次观测。absolutePosition 为绝对坐标，reportedVelocity 是目标接口给的速度
        // （Unreliable 通道，可能过期），maxSpeedBound 是该目标类型的速度上界，用于位移自洽性检查。
        internal bool Observe(Vector3 absolutePosition, Vector3 reportedVelocity, float physicsTime, float maxSpeedBound)
        {
            if (!EngagementMath.IsFinite(absolutePosition) || !EngagementMath.IsFinite(physicsTime)) return false;

            var sample = new Sample();
            sample.Time = physicsTime;
            sample.Position = absolutePosition;
            sample.HasReportedVelocity = EngagementMath.IsFinite(reportedVelocity);
            sample.ReportedVelocity = sample.HasReportedVelocity ? reportedVelocity : Vector3.zero;

            bool hasPrevious = _count > 0;
            Sample previous = hasPrevious ? Newest() : default(Sample);
            float dt = 0f;
            if (hasPrevious)
            {
                dt = physicsTime - previous.Time;
                // 乱序或重复到达的样本直接丢弃：既不参与差分，也不推进时间基准。
                if (dt <= 0f) return false;
                // 断链超过失效时长后重新起平滑，避免拿十几秒前的速度当低通起点。
                if (dt > ConfidenceThresholds.DegradedMaxAge) _hasVelocity = false;
                sample.Continuous = IsDisplacementConsistent(previous.Position, absolutePosition, dt, maxSpeedBound);
            }

            Push(sample);
            Fuse(previous, sample, dt, hasPrevious);
            return true;
        }

        // 取当前估计。样本不足或全部失效时返回 false，调用方按失效档处理。
        internal bool TryEstimate(float physicsTime, out MotionEstimate estimate)
        {
            estimate = default(MotionEstimate);
            if (!EngagementMath.IsFinite(physicsTime) || _count == 0 || !_hasVelocity) return false;

            Sample newest = Newest();
            float age = physicsTime - newest.Time;
            if (!EngagementMath.IsFinite(age)) return false;
            // 查询时刻早于最近样本（调用方乱序）时按刚采样处理，不产生负数年龄。
            if (age < 0f) age = 0f;
            // 判据一（新鲜度，对应决策文档第三节「样本过期」→ 失效，设计稿 137 行）：
            // 最近的可用样本超过 DegradedMaxAge 直接失效，整条 ETA 作废。
            if (age > ConfidenceThresholds.DegradedMaxAge) return false;

            // 同一条新鲜度判据的另一段：超过 ReliableMaxAge 但仍在 DegradedMaxAge 内降级
            // （决策文档第三节「降级：先用当前速度预测」）。
            ConfidenceTier tier = age > ConfidenceThresholds.ReliableMaxAge ? ConfidenceTier.Degraded : _observedTier;
            if (tier == ConfidenceTier.Invalid) return false;

            estimate = new MotionEstimate(newest.Position, _velocity, tier, age, tier == ConfidenceTier.Reliable);
            return true;
        }

        // 目标实例更换（换载具、重载）时清空，不跨实例连样本。
        internal void Reset()
        {
            _count = 0;
            _next = 0;
            _velocity = Vector3.zero;
            _hasVelocity = false;
            _observedTier = ConfidenceTier.Invalid;
        }

        // 速度融合：差分优先、字段兜底，并对可用速度做一阶低通。
        // 决策文档第三节的三条判据在这里落地：Δt 的一致性、位移与速度字段的自洽性、以及
        // （在 TryEstimate 里的）样本新鲜度。任一不满足就至少降到降级档。
        private void Fuse(Sample previous, Sample sample, float dt, bool hasPrevious)
        {
            // 判据二（Δt 一致性）：Δt 落在 [MinConsistentDt, MaxConsistentDt] 之外时不采信差分。
            // 判据三（位移自洽性）：位移超出速度上界的样本（LERP 瞬移、浮动原点跳变）同样不采信。
            bool segmentUsable = hasPrevious && sample.Continuous &&
                dt >= ConfidenceThresholds.MinConsistentDt && dt <= ConfidenceThresholds.MaxConsistentDt;

            Vector3 raw;
            ConfidenceTier tier;
            if (segmentUsable)
            {
                raw = (sample.Position - previous.Position) / dt;
                tier = ConfidenceTier.Reliable;
                // 决策文档第三节要求差分与 Aircraft.Velocity 相互校验、不能只依赖其中一个：
                // 两者矛盾时差分照用，但这次观测只能算降级。
                if (sample.HasReportedVelocity && !Agrees(raw, sample.ReportedVelocity)) tier = ConfidenceTier.Degraded;
            }
            else if (sample.HasReportedVelocity)
            {
                // 差分不可用（首帧、跳变、Δt 越界、乱序已丢），退回字段，只能是降级档。
                raw = sample.ReportedVelocity;
                tier = ConfidenceTier.Degraded;
            }
            else
            {
                // 两个来源都不可用：不更新速度。已有旧速度时降档，没有则维持失效。
                if (_hasVelocity) _observedTier = ConfidenceTier.Degraded;
                return;
            }

            // 一阶低通：游戏本体不做目标速度平滑，由这里补上；首个值直接取用，不从零起平滑。
            _velocity = _hasVelocity ? _velocity + (raw - _velocity) * ConfidenceThresholds.VelocitySmoothing : raw;
            _hasVelocity = true;
            _observedTier = tier;
        }

        // 位移自洽性：单段位移不得超过 (速度上界 × dt × SpeedSlack) + 米级容差。
        // 兜住 LERP 瞬移和浮动原点跳变，避免坐标系跳变被当成运动。
        private static bool IsDisplacementConsistent(Vector3 from, Vector3 to, float dt, float maxSpeedBound)
        {
            // 没有速度上界就无从判定，按自洽处理。
            if (!EngagementMath.IsFinite(maxSpeedBound) || maxSpeedBound <= 0f) return true;
            float limit = maxSpeedBound * dt * ConfidenceThresholds.SpeedSlack + ConfidenceThresholds.PositionSlackMetres;
            if (!EngagementMath.IsFinite(limit)) return false;
            return (to - from).magnitude <= limit;
        }

        private static bool Agrees(Vector3 a, Vector3 b)
        {
            float difference = (a - b).magnitude;
            if (!EngagementMath.IsFinite(difference)) return false;
            float scale = Mathf.Max(a.magnitude, b.magnitude);
            return difference <= FieldAgreementAbsolute + FieldAgreementRelative * scale;
        }

        private void Push(Sample sample)
        {
            _samples[_next] = sample;
            _next = (_next + 1) % SampleCapacity;
            if (_count < SampleCapacity) ++_count;
        }

        private Sample Newest() => _samples[(_next - 1 + SampleCapacity) % SampleCapacity];
    }

    // 目标的平滑运动估计。Position 是最近一次采纳样本的绝对坐标（不外推），SampleAge 是它的年龄，
    // 外推由下游按自己的预测窗口决定，避免在失效边缘把误差放大。
    internal readonly struct MotionEstimate
    {
        internal readonly Vector3 Position;
        internal readonly Vector3 Velocity;
        internal readonly ConfidenceTier Confidence;
        internal readonly float SampleAge;
        // 是否允许加速度外推：按决策文档第三节，只有可靠档才放开。
        internal readonly bool HasRecentAcceleration;

        internal MotionEstimate(Vector3 position, Vector3 velocity, ConfidenceTier confidence, float sampleAge,
            bool hasRecentAcceleration)
        {
            Position = position;
            Velocity = velocity;
            Confidence = confidence;
            SampleAge = sampleAge;
            HasRecentAcceleration = hasRecentAcceleration;
        }
    }
}
