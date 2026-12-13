using Assets.Scripts.Craft.Parts.Modifiers.Weapons;
using Assets.Scripts.Flight.Combat;
using Assets.Scripts.Flight.Combat.Teams;
using UnityEngine;

namespace SP2MissileOptimization.Engagement
{
    // OODA 生命周期状态。对应设计稿的单目标状态图。
    internal enum OodaState
    {
        // 观察与判断中，等待交战条件。
        Track = 0,
        // 已提交资源申请，等待作战系统签发分配单。
        Allocate = 1,
        // 持分配单在武器通道排队。
        Queued = 2,
        // 通道确认已实际发射。
        InFlight = 3,
        // 等待远端战果。
        AwaitResult = 4,
        // 结束，等待复核释放占用。
        Closed = 5
    }

    // 一个目标实例的 OODA。同一个实例贯穿多轮拦截。
    //
    // 汇报点在 Orient 之后：Observe 读到的事实与 Orient 得出的判断一起交给作战系统。
    // 资源申请是独立动作，只有确实需要一轮新拦截时才发起。
    internal sealed class EngagementTarget
    {
        internal readonly Target Target;

        // 自动交战自己的目标选择器。
        //
        // 雷达 TargetingSystem.Targets 里那些 TrackedTarget 是玩家手动操作的选择器，
        // 带有锁定进度、选中态和视场角度。自动交战如果复用它们，无论怎么写都会让玩家
        // 看到锁定状态跳动；所以这里每个目标各持一个独立实例，只服务于自动交战，
        // 发射时交给导弹的也是它。两边互不可见。
        internal readonly TrackedTarget Track;

        internal TargetIdentity Identity;
        internal OodaState State;
        internal MotionEstimate Motion;
        internal ThreatResult Threat;

        // 干扰弹闸门：该时刻之前不能对这个目标发射。
        internal float InterferenceUntil;

        // 当前分配单。0 表示没有。
        internal long Ticket;
        internal MissileScript Missile;

        internal float StateSince;
        internal float ResultDeadline;

        // 导弹已经结束（引爆或销毁）后，等目标是否随之死亡的时刻。0 表示还没进入确认窗口。
        // 命中与"打空"在导弹一侧看起来完全一样，只能靠目标是否随后消失来区分。
        internal float ConfirmUntil;

        internal float LastObservedAt;

        // 只跟踪、不交战。用负威胁表达，目标是继续留在交战表里：
        // 落水的弹可能重新跃出水面，正在远离的弹也可能回头，直接不跟踪会漏掉这些情况。
        internal bool ObserveOnly;

        // 上一次拦截因能量/转弯不足失效后，对下一次选弹的要求。0 表示没有要求。
        internal float MinMissileSpeed;
        internal float MinMissileTurnRate;

        // 上一轮是否已判定为静止。带迟滞，避免速度在门限附近抖动时每帧翻转观察状态。
        internal bool Stationary;

        // 已累积的观测样本数。样本不足时速度估计是 0，不能当成"目标静止"。
        internal int Samples;

        // 连续多少次「导弹打完了但目标还在」。用来在打不掉的目标上止损。
        internal int FailedAttempts;

        // 这个时刻之前不再对它发起新一轮拦截。0 表示没有限制。
        internal float HoldUntil;

        private readonly ContactTrack _track = new ContactTrack();

        internal EngagementTarget(Target target, TargetIdentity identity)
        {
            Target = target;
            Identity = identity;
            State = OodaState.Track;

            Track = new TrackedTarget(target, AggressionLevel.Hostile);
            // 发射不要求锁定（已确认规格），射程与导引兼容由配对阶段复核，
            // 所以这里直接视为可交战目标，不再走原版的锁定进度。
            // Angle 保持 0：门槛只看射程，不看导引头视场。
            Track.IsLocked = true;
            Track.LockPercentage = 1f;
            Track.IsTracking = true;
        }

        internal bool IsAlive => Target != null && !Target.IsDead;

        internal bool Interfered(float now) => now < InterferenceUntil;

        internal void Observe(Vector3 absolutePosition, Vector3 reportedVelocity, float physicsTime, float speedBound)
        {
            if (!_track.Observe(absolutePosition, reportedVelocity, physicsTime, speedBound)) return;
            LastObservedAt = physicsTime;
            if (Samples < int.MaxValue)
            {
                Samples++;
            }
        }

        internal bool Orient(float physicsTime) => _track.TryEstimate(physicsTime, out Motion);

        internal void ResetMotion()
        {
            _track.Reset();
            LastObservedAt = 0f;
            Samples = 0;
        }

        // Observe + Orient 的结果合成单目标威胁结论。
        internal void Evaluate(float physicsTime, Vector3 ownPosition, Vector3 ownVelocity,
            float protectRadius, float distanceRef, float speedRef, bool hostile, bool isMissile,
            bool submerged)
        {
            ObserveOnly = false;

            if (!Orient(physicsTime))
            {
                Threat = new ThreatResult(false, 0f, 0f, ConfidenceTier.Invalid);
                return;
            }

            // 供导引头做射程复核。原版 CanAcquireTarget 会读 Distance 对 MinRange/MaxRange 再判一次，
            // 与配对阶段的射程筛选保持一致，不额外放宽。
            Track.Distance = Vector3.Distance(ownPosition, Motion.Position);

            float eta;
            bool incoming = ThreatMath.TryGetIncomingEta(Motion.Position, Motion.Velocity, ownPosition,
                ownVelocity, protectRadius, out eta);
            if (incoming)
            {
                Threat = new ThreatResult(true, eta, 0f, Motion.Confidence);
            }
            else
            {
                float score = ThreatMath.NormalThreatScore(ownPosition, ownVelocity, Motion.Position,
                    Motion.Velocity, hostile, isMissile, distanceRef, speedRef);
                Threat = new ThreatResult(false, 0f, score, Motion.Confidence);
            }

            // 只对导弹生效：落水的弹可能重新跃出水面，明确远离的弹也可能回头。
            // 两者都继续跟踪，只是不消耗弹药。
            if (!isMissile)
            {
                return;
            }

            if (submerged)
            {
                ObserveOnly = true;
                return;
            }

            // 观测样本不足时 `Motion.Velocity` 是 0，那不是"目标不动"，是"还算不出速度"。
            // 用它去算威胁分和距离率结论全是错的，先攒够样本再说。
            if (Samples < MinSamples)
            {
                ObserveOnly = true;
                return;
            }

            // 速度接近 0 的导弹目标不是威胁，是落地/被打坏的弹体残骸、或者投放了却没飞起来的弹。
            // 它仍会留在雷达目标表里（注册表只看 Fired/Launched 与实体是否还在），
            // 不挡掉就会对着一个静止坐标反复开火。
            float speed = Motion.Velocity.magnitude;
            if (Stationary ? speed <= StationaryReleaseSpeed : speed < StationarySpeed)
            {
                Stationary = true;
                ObserveOnly = true;
                return;
            }

            Stationary = false;

            if (!incoming)
            {
                float closing = ThreatMath.ClosingSpeed(Motion.Position, Motion.Velocity, ownPosition, ownVelocity);
                if (closing < -RecedeSpeed)
                {
                    ObserveOnly = true;
                }
            }
        }

        // 判断"明确远离"的视线接近速度门槛（米/秒）。低于负值即视为在远离。
        internal const float RecedeSpeed = 50f;

        // 低于海平面多少米算落水。
        internal const float SubmergedMargin = 3f;

        // 分配拦截弹前至少要攒到的观测样本数。少于此值速度估计不可用。
        internal const int MinSamples = 3;

        // 导弹目标低于 StationarySpeed 判为静止残骸；已判定后要涨过 StationaryReleaseSpeed 才解除。
        internal const float StationarySpeed = 25f;
        internal const float StationaryReleaseSpeed = 60f;

        // 威胁排序用的整数键。数值越大越急，便于通道直接比较。
        // 只观察的目标给负数，永远排在最前（实际不会进入分配）。
        internal int ThreatRank
        {
            get
            {
                if (ObserveOnly)
                {
                    return -1;
                }

                if (!Threat.IsUsable)
                {
                    return 0;
                }

                if (Threat.IsIncoming)
                {
                    // 来袭档整体高于普通档，ETA 越小时差值越大。
                    float urgency = 1f / (Threat.Eta + 1f);
                    return 2000000 + Mathf.RoundToInt(EngagementMath.Sat(urgency) * 1000000f);
                }

                return Mathf.RoundToInt(EngagementMath.Sat(Threat.Score) * 1000000f);
            }
        }
    }
}
