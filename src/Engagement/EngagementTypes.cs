using UnityEngine;

namespace SP2MissileOptimization.Engagement
{
    // 数据可信度。合并设计稿散写在三处的定性判据为单一枚举：
    //   第 100 行「快照时间及新鲜度」、第 137 行「样本过期 / 样本足够稳定 / 采样误差」、
    //   第 175 行「降低机动估计的置信度」。
    internal enum ConfidenceTier
    {
        // 样本不足以支撑估计，相关 ETA 作废，目标跌回普通档。
        Invalid = 0,
        // 样本可用但不稳，先用当前速度预测，需求分加余量，不启用加速度外推。
        Degraded = 1,
        // 样本新鲜且自洽，允许启用短时加速度外推。
        Reliable = 2
    }

    // 纯逻辑层的通用数值工具。设计稿中的 sat() 即 Sat()。
    internal static class EngagementMath
    {
        internal static bool IsFinite(float value) => !float.IsNaN(value) && !float.IsInfinity(value);

        internal static bool IsFinite(Vector3 value) =>
            IsFinite(value.x) && IsFinite(value.y) && IsFinite(value.z);

        // 把数值限制在 0..1。非有限值按 0 处理。
        internal static float Sat(float value) =>
            !IsFinite(value) ? 0f : (value < 0f ? 0f : (value > 1f ? 1f : value));

        internal static float Clamp(float value, float low, float high) =>
            !IsFinite(value) ? low : (value < low ? low : (value > high ? high : value));

        // smoothstep，用于两档之间的平滑过渡。
        internal static float SmoothStep(float edgeLow, float edgeHigh, float value)
        {
            if (!IsFinite(value) || !IsFinite(edgeLow) || !IsFinite(edgeHigh) || edgeHigh <= edgeLow)
                return value >= edgeHigh ? 1f : 0f;
            float t = Sat((value - edgeLow) / (edgeHigh - edgeLow));
            return t * t * (3f - 2f * t);
        }
    }

    // 单个目标的威胁结论。来袭档与普通档互斥：判为来袭时只看 Eta，否则只看 Score。
    internal readonly struct ThreatResult
    {
        internal readonly bool IsIncoming;
        internal readonly float Eta;
        internal readonly float Score;
        internal readonly ConfidenceTier Confidence;

        internal ThreatResult(bool isIncoming, float eta, float score, ConfidenceTier confidence)
        {
            IsIncoming = isIncoming;
            Eta = eta;
            Score = score;
            Confidence = confidence;
        }

        // 排序键：来袭档整体优先于普通档；来袭内部 ETA 越小越急；普通档分数越高越急。
        internal float SortKey => IsIncoming ? -1f - (1f / (Eta + 1f)) : Score;

        internal bool IsUsable => Confidence != ConfidenceTier.Invalid;
    }

    // 三档判定的阈值起点。实机校准前先按这些值实现，校准点集中在同类常量以便整体调整。
    internal static class ConfidenceThresholds
    {
        // 样本年龄（秒）。超过 DegradedMaxAge 视为 Invalid。
        internal const float ReliableMaxAge = 0.35f;
        internal const float DegradedMaxAge = 1.0f;

        // 相邻样本时间差的可接受区间（秒）。
        internal const float MinConsistentDt = 0.02f;
        internal const float MaxConsistentDt = 0.60f;

        // 位移自洽性：单段位移不得超过 (速度上界 × dt × 该系数) + 米级容差。
        internal const float SpeedSlack = 1.5f;
        internal const float PositionSlackMetres = 5f;

        // 速度一阶低通系数。游戏本体不做目标速度平滑，由插件补。
        internal const float VelocitySmoothing = 0.35f;
    }
}
