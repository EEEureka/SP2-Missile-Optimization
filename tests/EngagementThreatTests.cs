using System;
using System.IO;
using System.Reflection;
using UnityEngine;

namespace SP2MissileOptimization.Engagement
{
    // 纯逻辑层回归：不需要 Game.dll，只跑 UnityEngine 的数学类型。
    internal static class EngagementThreatTests
    {
        private static int _checks;

        private static void Check(bool condition, string description)
        {
            if (!condition) throw new InvalidOperationException(description);
            ++_checks;
        }

        private static bool Near(float actual, float expected, float tolerance = 1e-3f) =>
            Math.Abs(actual - expected) <= tolerance;

        private static void IncomingEta()
        {
            var zero = Vector3.zero;
            float eta;

            // 1000 m 正面迎头、相对 200 m/s、保护半径 50 m：精确解 (1000 − 50) / 200 = 4.75 s。
            Check(ThreatMath.TryGetIncomingEta(new Vector3(1000, 0, 0), new Vector3(-200, 0, 0), zero, zero, 50f, out eta) &&
                Near(eta, 4.75f), "head-on ETA matches the quadratic entry time");

            // 本机速度同样进入相对速度：两者各 100 m/s 对开等于 200 m/s 接近。
            Check(ThreatMath.TryGetIncomingEta(new Vector3(1000, 0, 0), new Vector3(-100, 0, 0), zero,
                new Vector3(100, 0, 0), 50f, out eta) && Near(eta, 4.75f),
                "own velocity enters the relative closing rate");

            // 侧向掠过：最近距离 1000 m 远大于保护半径，判别式为负。
            Check(!ThreatMath.TryGetIncomingEta(new Vector3(1000, 0, 500), new Vector3(0, 0, -200), zero, zero, 50f, out eta) &&
                eta == 0f, "a trajectory that grazes past the sphere is not incoming");

            // 已远离：b ≥ 0。
            Check(!ThreatMath.TryGetIncomingEta(new Vector3(2000, 0, 0), new Vector3(300, 0, 0), zero, zero, 50f, out eta),
                "a receding target is not incoming");

            // c ≤ 0 且仍在接近：已在保护圈内，ETA 归零。
            Check(ThreatMath.TryGetIncomingEta(new Vector3(10, 0, 0), new Vector3(-100, 0, 0), zero, zero, 50f, out eta) &&
                eta == 0f, "a closing target already inside the protected sphere reports zero ETA");

            // c ≤ 0 但已在拉开：擦身而过之后仍留在圈内，不算来袭。
            Check(!ThreatMath.TryGetIncomingEta(new Vector3(10, 0, 0), new Vector3(100, 0, 0), zero, zero, 50f, out eta),
                "a target still inside the sphere but opening is not incoming");

            // 窗口外：(5000 − 50) / 100 = 49.5 s，超过默认 10 s；放宽窗口后同一几何可用。
            var far = new Vector3(5000, 0, 0);
            var inbound = new Vector3(-100, 0, 0);
            Check(!ThreatMath.TryGetIncomingEta(far, inbound, zero, zero, 50f, out eta),
                "an ETA beyond the prediction window stays on the normal tier");
            Check(ThreatMath.TryGetIncomingEta(far, inbound, zero, zero, 50f, 60f, out eta) && Near(eta, 49.5f, 1e-2f),
                "widening the window admits the same geometry");

            // 退化输入：零速度差、零距离、NaN、Infinity、负半径、非法窗口一律判否且不产出 NaN。
            Check(!ThreatMath.TryGetIncomingEta(new Vector3(1000, 0, 0), zero, zero, zero, 50f, out eta),
                "zero relative velocity is not decidable");
            Check(!ThreatMath.TryGetIncomingEta(zero, new Vector3(-100, 0, 0), zero, zero, 50f, out eta) && eta == 0f,
                "zero separation leaves the closing rate undecidable without a NaN");
            Check(!ThreatMath.TryGetIncomingEta(new Vector3(float.NaN, 0, 0), new Vector3(-200, 0, 0), zero, zero, 50f, out eta) &&
                eta == 0f, "a NaN target position is rejected");
            Check(!ThreatMath.TryGetIncomingEta(new Vector3(1000, 0, 0), new Vector3(float.PositiveInfinity, 0, 0), zero, zero,
                50f, out eta), "an infinite target velocity is rejected");
            Check(!ThreatMath.TryGetIncomingEta(new Vector3(1000, 0, 0), new Vector3(-200, 0, 0), zero, zero, float.NaN, out eta),
                "a NaN protection radius is rejected");
            Check(!ThreatMath.TryGetIncomingEta(new Vector3(1000, 0, 0), new Vector3(-200, 0, 0), zero, zero, 50f, float.NaN, out eta),
                "a NaN prediction window is rejected");
            Check(!ThreatMath.TryGetIncomingEta(new Vector3(1000, 0, 0), new Vector3(-200, 0, 0), zero, zero, -1f, out eta),
                "a negative protection radius is rejected");
        }

        private static void NormalScore()
        {
            var zero = Vector3.zero;
            const float dref = 5000f;
            const float vref = 300f;

            // 100 m 正面迎头、敌对导弹：近距 0.98、接近饱和、阵营与类型满权。
            float close = ThreatMath.NormalThreatScore(zero, zero, new Vector3(100, 0, 0), new Vector3(-300, 0, 0),
                true, true, dref, vref);
            Check(Near(close, 0.992f), "a close hostile missile head-on scores near the top");

            // 20 km 以外的中立玩家、正在拉开：四项全为 0。
            float distant = ThreatMath.NormalThreatScore(zero, zero, new Vector3(20000, 0, 0), new Vector3(300, 0, 0),
                false, false, dref, vref);
            Check(distant == 0f, "a distant neutral player opening out scores zero");

            // 类型与阵营权重：几何固定，只翻转两个布尔量。
            var position = new Vector3(1000, 0, 0);
            var velocity = new Vector3(-50, 0, 0);
            float plain = ThreatMath.NormalThreatScore(zero, zero, position, velocity, false, false, dref, vref);
            float hostile = ThreatMath.NormalThreatScore(zero, zero, position, velocity, true, false, dref, vref);
            float missile = ThreatMath.NormalThreatScore(zero, zero, position, velocity, false, true, dref, vref);
            float both = ThreatMath.NormalThreatScore(zero, zero, position, velocity, true, true, dref, vref);
            Check(Near(hostile - plain, ThreatMath.HostilityWeight) &&
                Near(missile - plain, ThreatMath.TargetTypeWeight) &&
                Near(both - plain, ThreatMath.HostilityWeight + ThreatMath.TargetTypeWeight),
                "hostility and target type contribute exactly their weights");

            // Dref / Vref 归一化：参考距离越长、参考速度越低，同一几何的分数越高。
            float shortRef = ThreatMath.NormalThreatScore(zero, zero, position, velocity, true, true, 1200f, vref);
            float longRef = ThreatMath.NormalThreatScore(zero, zero, position, velocity, true, true, 12000f, vref);
            Check(longRef > shortRef, "a longer Dref treats the same range as closer");
            float slowRef = ThreatMath.NormalThreatScore(zero, zero, position, velocity, true, true, dref, 40f);
            float fastRef = ThreatMath.NormalThreatScore(zero, zero, position, velocity, true, true, dref, 4000f);
            Check(slowRef > fastRef, "a lower Vref raises the closing score for the same closing speed");

            // 饱和边界：距离为 0 时只有近距分饱和，接近率不可判定。
            float contact = ThreatMath.NormalThreatScore(zero, zero, zero, new Vector3(-500, 0, 0), true, true, dref, vref);
            Check(Near(contact, ThreatMath.DistanceWeight + ThreatMath.HostilityWeight + ThreatMath.TargetTypeWeight),
                "zero range saturates the proximity term alone");
            // 距离正好等于 Dref：近距分归零。
            float edge = ThreatMath.NormalThreatScore(zero, zero, new Vector3(dref, 0, 0), zero, true, true, dref, vref);
            Check(Near(edge, ThreatMath.HostilityWeight + ThreatMath.TargetTypeWeight),
                "range at Dref zeroes the proximity term");
            // 接近速度正好等于 Vref：接近分取满。
            float closingEdge = ThreatMath.NormalThreatScore(zero, zero, new Vector3(1000, 0, 0), new Vector3(-vref, 0, 0),
                false, false, dref, vref);
            Check(Near(closingEdge, ThreatMath.ClosingSpeedWeight + (1f - 1000f / dref) * ThreatMath.DistanceWeight),
                "closing speed at Vref saturates the closing term");

            // 无效参考值与无效位置：不得把 NaN / Infinity 传到输出。
            foreach (float badRef in new[] { 0f, -1f, float.NaN, float.PositiveInfinity })
            {
                float score = ThreatMath.NormalThreatScore(zero, zero, position, velocity, true, true, badRef, badRef);
                Check(EngagementMath.IsFinite(score) && score >= 0f && score <= 1f,
                    "an invalid Dref or Vref cannot leak a NaN score");
            }
            Check(ThreatMath.NormalThreatScore(new Vector3(float.NaN, 0, 0), zero, position, velocity, true, true, dref, vref) == 0f,
                "a non-finite own position yields the lowest score");
            Check(ThreatMath.NormalThreatScore(zero, zero, new Vector3(0, float.PositiveInfinity, 0), velocity, true, true,
                dref, vref) == 0f, "a non-finite target position yields the lowest score");
            Check(ThreatMath.NormalThreatScore(zero, zero, new Vector3(float.NaN, 0, 0), new Vector3(float.NaN, 0, 0), true, true,
                dref, vref) == 0f, "a non-finite target state yields the lowest score");
        }

        private static void SampleConfidence()
        {
            MotionEstimate estimate;
            var track = new ContactTrack();
            var moving = new Vector3(100, 0, 0);

            // 新鲜且自洽的一对样本 → 可靠。
            track.Observe(Vector3.zero, moving, 10f, 300f);
            track.Observe(new Vector3(5, 0, 0), moving, 10.05f, 300f);
            Check(track.TryEstimate(10.05f, out estimate) && estimate.Confidence == ConfidenceTier.Reliable &&
                estimate.HasRecentAcceleration && Near(estimate.SampleAge, 0f),
                "fresh, consistent samples are reliable");

            // 同一份样本，查询时刻往后推：超过 ReliableMaxAge 降级，超过 DegradedMaxAge 失效。
            Check(track.TryEstimate(10.05f + ConfidenceThresholds.ReliableMaxAge + 0.05f, out estimate) &&
                estimate.Confidence == ConfidenceTier.Degraded && !estimate.HasRecentAcceleration,
                "a sample past ReliableMaxAge degrades");
            Check(!track.TryEstimate(10.05f + ConfidenceThresholds.DegradedMaxAge + 0.05f, out estimate) &&
                estimate.Confidence == ConfidenceTier.Invalid,
                "a sample past DegradedMaxAge is invalid");

            // Δt 超过 MaxConsistentDt：不采信差分，退回速度字段并降级。
            track = new ContactTrack();
            track.Observe(Vector3.zero, moving, 0f, 300f);
            track.Observe(new Vector3(90, 0, 0), moving, 0.9f, 300f);
            Check(track.TryEstimate(0.9f, out estimate) && estimate.Confidence == ConfidenceTier.Degraded &&
                Near(estimate.Velocity.x, 100f),
                "a sample gap wider than MaxConsistentDt degrades and falls back to the field");

            // Δt 低于 MinConsistentDt：同样不采信差分。
            track = new ContactTrack();
            track.Observe(Vector3.zero, moving, 1f, 300f);
            track.Observe(new Vector3(1, 0, 0), moving, 1.01f, 300f);
            Check(track.TryEstimate(1.01f, out estimate) && estimate.Confidence == ConfidenceTier.Degraded,
                "a sample gap below MinConsistentDt is not differenced");

            // 跳变（位移远超速度上界）：该段不参与差分，只当位置更新，档次下降。
            track = new ContactTrack();
            track.Observe(Vector3.zero, moving, 0f, 300f);
            track.Observe(new Vector3(5000, 0, 0), moving, 0.05f, 300f);
            Check(track.TryEstimate(0.05f, out estimate) && estimate.Confidence == ConfidenceTier.Degraded &&
                Near(estimate.Velocity.x, 100f) && estimate.Position == new Vector3(5000, 0, 0),
                "a teleport is not read as motion: the segment is rejected, the tier degrades");

            // 跳变之后一帧正常位移：恢复可靠。
            track.Observe(new Vector3(5000, 0, 0), moving, 20f, 300f);
            track.Observe(new Vector3(5005, 0, 0), moving, 20.05f, 300f);
            Check(track.TryEstimate(20.05f, out estimate) && estimate.Confidence == ConfidenceTier.Reliable,
                "a good segment after a teleport restores the reliable tier");

            // 差分与速度字段矛盾：差分照用，但只能降级。
            track = new ContactTrack();
            track.Observe(Vector3.zero, new Vector3(float.NaN, 0, 0), 0f, 300f);
            track.Observe(new Vector3(5, 0, 0), Vector3.zero, 0.05f, 300f);
            Check(track.TryEstimate(0.05f, out estimate) && estimate.Confidence == ConfidenceTier.Degraded &&
                Near(estimate.Velocity.x, 100f),
                "a stale velocity field contradicting the difference degrades the tier, the difference wins");

            // 目标实例重建后清空，不跨实例连样本。
            track.Reset();
            Check(!track.TryEstimate(20.05f, out estimate) && estimate.Confidence == ConfidenceTier.Invalid,
                "a rebuilt target instance starts invalid");
        }

        private static void VelocityEstimation()
        {
            MotionEstimate estimate;

            // 差分正常：三帧等速，与真值 (0, 0, −150) 一致。
            var track = new ContactTrack();
            for (int i = 0; i < 3; i++)
                track.Observe(new Vector3(0, 0, -150f * 0.05f * i), new Vector3(0, 0, -150), 0.05f * i, 400f);
            Check(track.TryEstimate(0.1f, out estimate) && Near(estimate.Velocity.z, -150f) &&
                estimate.Confidence == ConfidenceTier.Reliable,
                "a consistent difference reproduces the true velocity");

            // 只有过期速度字段可用：单帧、字段有效但无从差分 → 降级。
            var stale = new ContactTrack();
            stale.Observe(Vector3.zero, new Vector3(0, 0, -80), 3f, 400f);
            Check(stale.TryEstimate(3f, out estimate) && estimate.Confidence == ConfidenceTier.Degraded &&
                Near(estimate.Velocity.z, -80f), "a lone velocity field is usable but degraded");

            // 乱序样本既不推进时间基准，也不产生假速度。
            Check(!stale.Observe(new Vector3(0, 0, -40), new Vector3(0, 0, -80), 2.5f, 400f),
                "an older frame must not count as a new sample");
            Check(!stale.Observe(Vector3.zero, Vector3.zero, 3f, 400f),
                "a repeated simulation time must not count as a new sample");
            Check(stale.TryEstimate(3f, out estimate) && Near(estimate.Velocity.z, -80f) && Near(estimate.SampleAge, 0f),
                "an out-of-order sample is dropped instead of creating a fake velocity");

            // 两个来源都不可用：单帧、字段非有限 → 失效。
            var blind = new ContactTrack();
            blind.Observe(Vector3.zero, new Vector3(float.NaN, float.NaN, float.NaN), 3f, 400f);
            Check(!blind.TryEstimate(3f, out estimate), "no difference and no field leaves the track invalid");

            // 位置本身非有限时整帧丢弃，不污染已有估计。
            Check(stale.TryEstimate(3f, out estimate) && Near(estimate.Velocity.z, -80f), "the track holds a prior estimate");
            Check(!stale.Observe(new Vector3(float.NaN, 0, 0), new Vector3(0, 0, -80), 3.02f, 400f),
                "a rejected position must not count as a new sample");
            Check(stale.TryEstimate(3f, out estimate) && Near(estimate.SampleAge, 0f),
                "a non-finite position is dropped and does not age the track");
        }

        private static void VelocitySmoothing()
        {
            // 同一目标由 100 m/s 突增到 300 m/s：一阶低通不会一步跳到新的原始差分。
            var track = new ContactTrack();
            var unknown = new Vector3(float.NaN, 0, 0);
            track.Observe(Vector3.zero, unknown, 0f, 400f);
            track.Observe(new Vector3(5, 0, 0), unknown, 0.05f, 400f);
            MotionEstimate estimate;
            Check(track.TryEstimate(0.05f, out estimate) && Near(estimate.Velocity.x, 100f),
                "the first usable difference seeds the filter directly");

            track.Observe(new Vector3(20, 0, 0), unknown, 0.10f, 400f);
            Check(track.TryEstimate(0.10f, out estimate) && estimate.Velocity.x > 100f && estimate.Velocity.x < 300f,
                "the filter never jumps straight to a changed raw velocity");
            float once = 100f + (300f - 100f) * ConfidenceThresholds.VelocitySmoothing;
            Check(Near(estimate.Velocity.x, once, 1e-2f), "a single first-order step toward the new raw velocity");

            track.Observe(new Vector3(35, 0, 0), unknown, 0.15f, 400f);
            Check(track.TryEstimate(0.15f, out estimate) && estimate.Velocity.x > once && estimate.Velocity.x < 300f,
                "repeated raw values keep converging without overshoot");
        }

        public static void Main(string[] directories)
        {
            AppDomain.CurrentDomain.AssemblyResolve += (sender, args) =>
            {
                string path = Path.Combine(directories[0], new AssemblyName(args.Name).Name + ".dll");
                return File.Exists(path) ? Assembly.LoadFrom(path) : null;
            };
            IncomingEta();
            NormalScore();
            SampleConfidence();
            VelocityEstimation();
            VelocitySmoothing();
            Console.WriteLine("PASS engagement threat and contact track checks: " + _checks);
        }
    }
}
