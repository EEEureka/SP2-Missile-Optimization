using UnityEngine;

namespace SP2MissileOptimization.Engagement
{
    // 威胁计算。全部为静态纯函数，输入失效时返回「无威胁」而不是把 NaN 传下去。
    // 算法照抄设计稿「威胁计算与拦截弹分配」第 1 节，不在此处自创变体。
    internal static class ThreatMath
    {
        // 普通档评分权重（设计稿 148 行）。首版调参起点，集中在此便于整体调整。
        internal const float DistanceWeight = 0.40f;
        internal const float ClosingSpeedWeight = 0.30f;
        internal const float HostilityWeight = 0.20f;
        internal const float TargetTypeWeight = 0.10f;

        // 来袭 ETA 的默认预测窗口（模拟秒）。设计稿 137 行「首版可用 10 个模拟秒试调」。
        internal const float DefaultPredictionWindow = 10f;

        // 视线接近率的除零保护。
        private const float MinimumSeparation = 1e-3f;

        // 来袭 ETA：目标从当前位置首次进入保护半径的时间。返回 false 表示不判为来袭，
        // 目标留在普通档（已远离、整条轨迹擦过、运动不可判定、结果落在窗口外）。
        internal static bool TryGetIncomingEta(Vector3 targetPosition, Vector3 targetVelocity,
            Vector3 ownPosition, Vector3 ownVelocity, float protectionRadius, out float eta) =>
            TryGetIncomingEta(targetPosition, targetVelocity, ownPosition, ownVelocity, protectionRadius,
                DefaultPredictionWindow, out eta);

        internal static bool TryGetIncomingEta(Vector3 targetPosition, Vector3 targetVelocity,
            Vector3 ownPosition, Vector3 ownVelocity, float protectionRadius, float predictionWindow, out float eta)
        {
            eta = 0f;
            if (!EngagementMath.IsFinite(targetPosition) || !EngagementMath.IsFinite(targetVelocity) ||
                !EngagementMath.IsFinite(ownPosition) || !EngagementMath.IsFinite(ownVelocity) ||
                !EngagementMath.IsFinite(protectionRadius) || !EngagementMath.IsFinite(predictionWindow))
                return false;
            if (protectionRadius < 0f || predictionWindow <= 0f) return false;

            Vector3 r = targetPosition - ownPosition;
            Vector3 v = targetVelocity - ownVelocity;
            float a = Vector3.Dot(v, v);
            float b = Vector3.Dot(r, v);
            float c = Vector3.Dot(r, r) - protectionRadius * protectionRadius;
            if (!EngagementMath.IsFinite(a) || !EngagementMath.IsFinite(b) || !EngagementMath.IsFinite(c)) return false;

            // c ≤ 0 表示已在保护圈内。只有确认在接近（b < 0）时才算来袭并给 ETA 0；
            // 擦身而过之后仍留在圈内的目标按已远离处理，不能报成 0 秒到达。
            if (c <= 0f)
            {
                if (b >= 0f) return false;
                eta = 0f;
                return true;
            }

            // c > 0：还需要 a > 0（有相对速度）、b < 0（在接近）、判别式 ≥ 0（轨迹真能进圈）。
            if (a <= 0f || b >= 0f) return false;
            float discriminant = b * b - a * c;
            if (!EngagementMath.IsFinite(discriminant) || discriminant < 0f) return false;

            float entry = (-b - Mathf.Sqrt(discriminant)) / a;
            if (!EngagementMath.IsFinite(entry) || entry < 0f) return false;
            // 只采用落在预测窗口内的结果：更晚的到达交给普通档排序。
            if (entry > predictionWindow) return false;

            eta = entry;
            return true;
        }

        // 视线接近速度（米/秒）。正数表示在接近，负数表示在远离。
        // 判断"明确远离"用，不参与评分公式本身。
        internal static float ClosingSpeed(Vector3 targetPosition, Vector3 targetVelocity,
            Vector3 ownPosition, Vector3 ownVelocity)
        {
            if (!EngagementMath.IsFinite(targetPosition) || !EngagementMath.IsFinite(targetVelocity) ||
                !EngagementMath.IsFinite(ownPosition) || !EngagementMath.IsFinite(ownVelocity))
                return 0f;

            Vector3 r = targetPosition - ownPosition;
            Vector3 v = targetVelocity - ownVelocity;
            float range = r.magnitude;
            if (!EngagementMath.IsFinite(range) || range < MinimumSeparation) return 0f;

            float closing = -Vector3.Dot(r, v) / range;
            return EngagementMath.IsFinite(closing) ? closing : 0f;
        }

        // 普通威胁评分，0..1。Dref / Vref 由调用方批量装载时确定，单次飞行内保持稳定。
        internal static float NormalThreatScore(Vector3 ownPosition, Vector3 ownVelocity,
            Vector3 targetPosition, Vector3 targetVelocity, bool hostile, bool isMissile,
            float distanceRef, float speedRef)
        {
            if (!EngagementMath.IsFinite(ownPosition) || !EngagementMath.IsFinite(ownVelocity) ||
                !EngagementMath.IsFinite(targetPosition) || !EngagementMath.IsFinite(targetVelocity))
                return 0f;

            Vector3 r = targetPosition - ownPosition;
            Vector3 v = targetVelocity - ownVelocity;
            float range = r.magnitude;
            if (!EngagementMath.IsFinite(range)) return 0f;

            // 近距分 = 1 − sat(三维距离 / Dref)。Dref 无效时无法归一化，近距分记 0。
            float distanceScore = 0f;
            if (EngagementMath.IsFinite(distanceRef) && distanceRef > 0f)
                distanceScore = 1f - EngagementMath.Sat(range / distanceRef);

            // 接近速度 = max(0, −dot(r, v) / max(|r|, ε))，再按 Vref 饱和。
            float closingScore = 0f;
            if (EngagementMath.IsFinite(speedRef) && speedRef > 0f)
            {
                float closingSpeed = -Vector3.Dot(r, v) / Mathf.Max(range, MinimumSeparation);
                if (EngagementMath.IsFinite(closingSpeed) && closingSpeed > 0f)
                    closingScore = EngagementMath.Sat(closingSpeed / speedRef);
            }

            float score = DistanceWeight * distanceScore +
                ClosingSpeedWeight * closingScore +
                HostilityWeight * (hostile ? 1f : 0f) +
                TargetTypeWeight * (isMissile ? 1f : 0f);
            // 权重和为 1，饱和只是防 NaN / 溢出的兜底。
            return EngagementMath.Sat(score);
        }
    }
}
