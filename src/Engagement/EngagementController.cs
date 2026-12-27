using System.Collections.Generic;
using Assets.Scripts;
using Assets.Scripts.Craft.Parts.Modifiers.Weapons;
using Assets.Scripts.Flight.Combat;
using UnityEngine;

namespace SP2MissileOptimization.Engagement
{
    // 共享决策与武器通道的执行体。
    //
    // 首版是全局限量方案：按威胁顺序逐个目标找一枚可用弹，签分配单，进对应通道排队。
    // 不做设计稿里那种多候选全局搜索，但保留"一枚弹只给一个目标、一个目标只有一个未完成
    // 尝试、已在途的尝试不被抢走"这三条硬约束。
    internal sealed class EngagementController
    {
        private sealed class Assignment
        {
            internal long Ticket;
            internal Target Target;
            internal MissileScript Missile;
            internal MissileWeaponSystem Group;
            internal float IssuedAt;
            internal float BlockedSince = float.NaN;

            // 本次尝试的飞行状态监测。每次 Assign 新建，随尝试结束一起丢弃。
            internal readonly InterceptorWatch Watch = new InterceptorWatch();
        }

        // 锁定等待与失败重试的上限，避免空转。
        private const float BlockedRetrySeconds = 0.25f;
        private const float GiveUpSeconds = 8f;

        private readonly AutoEngagementHost _host;
        private readonly Dictionary<MissileWeaponSystem, WeaponChannel> _channels =
            new Dictionary<MissileWeaponSystem, WeaponChannel>();
        private readonly Dictionary<long, Assignment> _assignments = new Dictionary<long, Assignment>();
        private readonly Dictionary<MissileScript, long> _reserved = new Dictionary<MissileScript, long>();
        private readonly List<EngagementTarget> _order = new List<EngagementTarget>();
        private readonly List<EngagementTarget> _expired = new List<EngagementTarget>();
        private readonly List<long> _stale = new List<long>();
        private readonly List<WeaponPart> _parts = new List<WeaponPart>();
        private long _nextTicket = 1;

        internal EngagementController(AutoEngagementHost host)
        {
            _host = host;
        }

        internal void Reset()
        {
            _assignments.Clear();
            _reserved.Clear();
            _channels.Clear();
            _order.Clear();
            _expired.Clear();
            _stale.Clear();
            _parts.Clear();
        }

        internal bool IsInFlight(EngagementTarget entry)
        {
            if (entry == null || entry.State != OodaState.InFlight || entry.Ticket == 0 ||
                !_assignments.TryGetValue(entry.Ticket, out var task) ||
                !ReferenceEquals(entry.Target, task.Target)) return false;
            return task.Missile != null && !task.Missile.IsDestroyed && !task.Missile.Detonated;
        }

        internal void Step(float now, float deltaTime)
        {
            TargetingSystem radar = _host.Radar;
            if (radar == null)
            {
                return;
            }

            try
            {
                SyncChannels(radar, now);
                Reconcile();
                Collect(now);
                Assign(now);
                Launch(radar, now, deltaTime);
                Expire(radar, now, deltaTime);
            }
            finally
            {
                _order.Clear();
                _expired.Clear();
                _parts.Clear();
            }
        }

        // 目标已从交战表移除（被击毁、退出筛选或场景回收）时，回收它的分配单与弹预留。
        internal void Reconcile()
        {
            _stale.Clear();
            foreach (KeyValuePair<long, Assignment> pair in _assignments)
            {
                var current = _host.Find(pair.Value.Target);
                if (current == null || current.Ticket != pair.Key)
                {
                    _stale.Add(pair.Key);
                }
            }

            for (int i = 0; i < _stale.Count; i++)
            {
                CancelTicket(_stale[i]);
            }
        }

        private void CancelTicket(long ticket)
        {
            Assignment assignment;
            if (!_assignments.TryGetValue(ticket, out assignment))
            {
                return;
            }

            WeaponChannel channel = ChannelFor(assignment.Group, false);
            if (channel != null && !channel.Cancel(ticket)) channel.RejectSubmission(ticket);
            if (!ReferenceEquals(assignment.Missile, null) &&
                _reserved.TryGetValue(assignment.Missile, out var reserved) && reserved == ticket)
                _reserved.Remove(assignment.Missile);
            _assignments.Remove(ticket);
        }

        // 自动管理的通道只用自己的时钟：原版 _time / _fireTime 属于玩家的手动发射节奏，
        // 这里既不读也不写，避免两套节奏互相影响。
        private void SyncChannels(TargetingSystem radar, float now)
        {
            foreach (KeyValuePair<MissileWeaponSystem, WeaponChannel> pair in _channels)
            {
                if (pair.Key == null)
                {
                    continue;
                }

                pair.Value.SyncClock(now, float.NaN, float.NaN);
            }
        }

        private void Collect(float now)
        {
            _order.Clear();
            foreach (KeyValuePair<Target, EngagementTarget> pair in _host.Engagements)
            {
                EngagementTarget engagement = pair.Value;
                if (engagement == null || !engagement.IsAlive)
                {
                    continue;
                }

                TrackTicket(engagement, now);
                // 负威胁表示只观察：继续跟踪，但不参与分配。ThreatRank 为 0 也不打。
                if (engagement.Ticket == 0 && engagement.ThreatRank > 0 && !engagement.Interfered(now) &&
                    now >= engagement.HoldUntil)
                {
                    _order.Add(engagement);
                }
            }

            // 威胁高的先拿资源。同威胁保持字典序（首版不追求更细的公平性）。
            _order.Sort((a, b) => b.ThreatRank.CompareTo(a.ThreatRank));
        }

        // 分配单与目标状态的对应关系：死亡即撤销，干扰即挂起。
        private void TrackTicket(EngagementTarget engagement, float now)
        {
            if (engagement.Ticket == 0)
            {
                return;
            }

            Assignment assignment;
            if (!_assignments.TryGetValue(engagement.Ticket, out assignment))
            {
                engagement.Ticket = 0;
                return;
            }

            if (!ReferenceEquals(assignment.Target, engagement.Target))
            {
                engagement.Ticket = 0;
                return;
            }

            // 排队时间不计入阻塞时长。仅在提交曾被拒绝后启动超时。
            bool timedOut = now - assignment.BlockedSince >= GiveUpSeconds;
            if (engagement.State == OodaState.Queued &&
                (assignment.Missile == null || assignment.Missile.IsDestroyed ||
                 assignment.Missile.Detonated || assignment.Missile.Fired || timedOut ||
                 !Allowed(_host.Radar, assignment.Group, assignment.Missile)))
            {
                Abort(engagement);
                if (timedOut) engagement.HoldUntil = now + GiveUpSeconds;
                return;
            }

            WeaponChannel channel = ChannelFor(assignment.Group, false);
            if (channel == null)
            {
                return;
            }

            if (!engagement.IsAlive)
            {
                Abort(engagement);
                return;
            }

            if (engagement.Interfered(now))
            {
                channel.Suspend(engagement.Ticket, engagement.InterferenceUntil);
            }
            else if (channel.IsSuspended(engagement.Ticket))
            {
                channel.Resume(engagement.Ticket, now);
            }

            // 已发射的尝试由等待窗口管理，不在分配阶段回收。
            if (engagement.State == OodaState.InFlight || engagement.State == OodaState.AwaitResult)
            {
                _reserved.Remove(assignment.Missile);
            }
        }

        private void Assign(float now)
        {
            TargetingSystem radar = _host.Radar;
            for (int i = 0; i < _order.Count; i++)
            {
                EngagementTarget engagement = _order[i];
                if (engagement.Ticket != 0)
                {
                    continue;
                }

                MissileScript missile;
                MissileWeaponSystem group;
                if (!TryPickMissile(radar, engagement, now, out missile, out group))
                {
                    continue;
                }

                long ticket = _nextTicket++;
                WeaponChannel channel = ChannelFor(group, true);
                // 通道按"这枚弹自己的间隔"试排；实际时刻由通道在提交时复核。
                if (!channel.Enqueue(ticket, engagement.ThreatRank, now, missile.FireDelay)) continue;

                _assignments[ticket] = new Assignment
                {
                    Ticket = ticket,
                    Target = engagement.Target,
                    Missile = missile,
                    Group = group,
                    IssuedAt = now
                };
                _reserved[missile] = ticket;

                engagement.Ticket = ticket;
                engagement.Missile = missile;
                engagement.State = OodaState.Queued;
                engagement.StateSince = now;
                engagement.ConfirmUntil = 0f;
            }
        }

        private static WeaponFunction AllowedRole(TargetingSystem radar, MissileWeaponSystem group)
        {
            var preferences = EngagementSettings.Preferences;
            if (preferences == null || group == null || radar == null || radar.Aircraft == null)
                return WeaponFunction.None;

            bool surface = radar.Mode == TargetingSystem.TargetingSystemMode.AirToGround;
            if (!surface && radar.Mode != TargetingSystem.TargetingSystemMode.AirToAir)
                return WeaponFunction.None;

            var role = surface ? WeaponFunction.AirToSurface : WeaponFunction.AirToAir;
            if ((group.WeaponFunction & role) == 0) return WeaponFunction.None;
            var selection = preferences.WeaponsFor(radar.Aircraft.Aircraft?.Name, surface);
            return selection.Allows(group.WeaponPartName) ? role : WeaponFunction.None;
        }

        private static bool Allowed(TargetingSystem radar, MissileWeaponSystem group, MissileScript missile) =>
            missile != null && missile.Modifier != null && (missile.Function & AllowedRole(radar, group)) != 0;

        // 选一枚够用的弹：射程覆盖目标，取可用弹里射程最小的一枚，把余量大的留给远处的目标。
        private bool TryPickMissile(TargetingSystem radar, EngagementTarget engagement, float now,
            out MissileScript missile, out MissileWeaponSystem group)
        {
            missile = null;
            group = null;
            if (radar == null || engagement.Motion.Confidence == ConfidenceTier.Invalid)
            {
                return false;
            }

            Vector3 offset = engagement.Motion.Position - _host.OwnPosition;
            if (!EngagementMath.IsFinite(offset))
            {
                return false;
            }

            float distance = offset.magnitude;
            if (!EngagementMath.IsFinite(distance))
            {
                return false;
            }

            float bestRange = float.MaxValue;

            foreach (WeaponSystem candidate in radar.WeaponSystems)
            {
                var missileGroup = candidate as MissileWeaponSystem;
                var role = AllowedRole(radar, missileGroup);
                if (role == WeaponFunction.None)
                {
                    continue;
                }

                EngagementFireControl.MountedParts(missileGroup, _parts);
                for (int i = 0; i < _parts.Count; i++)
                {
                    var part = _parts[i];
                    var mounted = part.Weapon as MissileScript;
                    if (mounted == null || mounted.Modifier == null || (mounted.Function & role) == 0 ||
                        _reserved.ContainsKey(mounted))
                    {
                        continue;
                    }

                    if (mounted.MaxRange > 0f && distance > mounted.MaxRange)
                    {
                        continue;
                    }

                    if (mounted.MinRange > 0f && distance < mounted.MinRange)
                    {
                        continue;
                    }

                    // 同一名称的武器可能有不同导引头，所以兼容性也按弹体实例判。
                    // 这里只筛不发射：到提交时再判会白占一次通道并进入重试。
                    var seeker = mounted.Seeker;
                    if (seeker == null || !seeker.GetSuitabilityForTarget(engagement.Track))
                    {
                        continue;
                    }

                    // 上一次因能量/转弯不足失效时，这次要求更强的弹，别用同一种再试一遍。
                    var data = mounted.Modifier;
                    if (engagement.MinMissileSpeed > 0f && data.MaxSpeed < engagement.MinMissileSpeed)
                    {
                        continue;
                    }

                    if (engagement.MinMissileTurnRate > 0f &&
                        data.MaxHeadingAngleAdjustmentRate + data.MaxThrustVectoringRate <
                        engagement.MinMissileTurnRate)
                    {
                        continue;
                    }

                    float range = mounted.MaxRange > 0f ? mounted.MaxRange : float.MaxValue;
                    if (range >= bestRange)
                    {
                        continue;
                    }

                    bestRange = range;
                    missile = mounted;
                    group = missileGroup;
                }
            }

            return missile != null && group != null;
        }

        private void Launch(TargetingSystem radar, float now, float deltaTime)
        {
            foreach (KeyValuePair<MissileWeaponSystem, WeaponChannel> pair in _channels)
            {
                MissileWeaponSystem group = pair.Key;
                WeaponChannel channel = pair.Value;
                if (group == null)
                {
                    continue;
                }

                long ticket;
                if (!channel.TryTakeReady(now, out ticket))
                {
                    continue;
                }

                try
                {
                    Assignment assignment;
                    if (!_assignments.TryGetValue(ticket, out assignment))
                    {
                        channel.RejectSubmission(ticket);
                        continue;
                    }

                    EngagementTarget engagement = _host.Find(assignment.Target);
                    if (engagement == null || engagement.Ticket != ticket)
                    {
                        CancelTicket(ticket);
                        continue;
                    }

                    if (!engagement.IsAlive || !Allowed(radar, group, assignment.Missile))
                    {
                        Abort(engagement);
                        continue;
                    }

                    if (engagement.ObserveOnly)
                    {
                        // 排队期间转成只观察（落水或开始远离）就撤销这次分配，别把弹药打出去。
                        Abort(engagement);
                        continue;
                    }

                    if (engagement.Interfered(now))
                    {
                        channel.ReportBlocked(ticket, engagement.InterferenceUntil);
                        channel.Suspend(ticket, engagement.InterferenceUntil);
                        continue;
                    }

                    // 用自动交战自己的选择器，不读也不写雷达上玩家那一份。
                    TrackedTarget track = engagement.Track;
                    if (track == null)
                    {
                        if (float.IsNaN(assignment.BlockedSince)) assignment.BlockedSince = now;
                        channel.ReportBlocked(ticket, now + BlockedRetrySeconds);
                        continue;
                    }

                    // 排队期间目标可能已经飞出射程，提交前用当前运动估计复核一次。
                    float range = assignment.Missile.MaxRange;
                    Vector3 offset = engagement.Motion.Position - _host.OwnPosition;
                    float distance = EngagementMath.IsFinite(offset) ? offset.magnitude : float.PositiveInfinity;
                    if (!EngagementMath.IsFinite(distance) || (range > 0f && distance > range))
                    {
                        // 撤销分配，让更远射程的弹有机会接手。
                        Abort(engagement);
                        continue;
                    }

                    track.Distance = distance;

                    // 发射不要求锁定，只要求目标有效。
                    if (!EngagementFireControl.TryFire(group, assignment.Missile, track))
                    {
                        if (float.IsNaN(assignment.BlockedSince)) assignment.BlockedSince = now;
                        channel.ReportBlocked(ticket, now + BlockedRetrySeconds);
                        continue;
                    }

                    AutoEngagementMissiles.MarkAutoFired(assignment.Missile);
                    assignment.Watch.Reset(now);
                    // 组内间隔由通道按"这枚弹自己的 FireDelay"排队，这里不再叠加原版冷却。
                    channel.ReportFired(ticket, now, 0f);
                    _reserved.Remove(assignment.Missile);

                    engagement.State = OodaState.InFlight;
                    engagement.StateSince = now;
                    engagement.ResultDeadline = now + MaxFlightSeconds;
                }
                finally
                {
                    // 处理异常或提前退出也必须结束本次提交，不能占住队列。
                    if (channel.SubmittedTaskId == ticket)
                    {
                        channel.RejectSubmission(ticket);
                        var owner = _assignments.TryGetValue(ticket, out var pending) ? _host.Find(pending.Target) : null;
                        if (owner != null && owner.Ticket == ticket) Abort(owner);
                        else CancelTicket(ticket);
                    }
                }
            }
        }

        // 兜底飞行上限。正常情况下由导弹自身的 Detonated 信号判定本次尝试结束；
        // 这里只是防止导弹永不引爆时卡死，**不是命中判定窗口**。
        // 早期版本把"战果确认窗口"错用在这个位置，导致发射后 4 秒就判失败并重复补射。
        private const float MaxFlightSeconds = 120f;

        // 导弹结束后的战果确认窗口。窗口内目标若消失即判定命中，不补射；
        // 窗口到期目标仍在才允许补射。缺 RTT 测量时先用固定值。
        private const float ConfirmSeconds = 2f;

        // 连续几次「导弹打完、目标仍在」就暂停对它交战，避免在打不掉的目标上把弹药打光。
        private const int MaxFailedAttempts = 3;
        private const float HoldSeconds = 30f;

        // 发射后宽限期：点火延迟与初速建立阶段不判失效。
        private const float LaunchGraceSeconds = 0.6f;

        // 能量判据。k 是要求的能量余量，H 是预测horizon。
        private const float EnergyAdvantage = 1.10f;
        private const float EnergyHorizonSeconds = 2f;
        private const float EnergyLossSeconds = 2f;

        // 转弯能力判据。
        private const float TurnLossSeconds = 1f;

        // 油尽后持续拉开的兜底。
        private const float RecedeSeconds = 6f;

        // 近炸半径的保护倍数：进到这么近就不判能量，小幅亏欠仍可能近炸命中。
        private const float ProximityGuardFactor = 2f;

        // 失效后对下一次选弹的要求。
        private const float MinSpeedFactor = 1.25f;
        private const float MinTurnFactor = 1.10f;

        // 拦截结果判定，按顺序：
        //
        //   目标死亡                -> 交给 PruneTargets / CleanOrphans，不在这里处理
        //   落水 / 永久脱锁 / 能量不足 / 转弯能力不足 / 油尽后持续拉开
        //                           -> 本次尝试失效，立即回收资源（无确认窗口）
        //   导弹引爆或销毁           -> 2 秒战果确认窗口（可能命中）
        //   超过飞行上限             -> 判失败
        //
        // 失效判定排在引爆之前：弹已经落水或失去拦截能力时，即使随后自毁也不该再等确认窗口。
        private void Expire(TargetingSystem radar, float now, float deltaTime)
        {
            _expired.Clear();
            foreach (KeyValuePair<Target, EngagementTarget> pair in _host.Engagements)
            {
                EngagementTarget engagement = pair.Value;
                if (engagement == null || engagement.Ticket == 0)
                {
                    continue;
                }

                if (engagement.State != OodaState.InFlight && engagement.State != OodaState.AwaitResult)
                {
                    continue;
                }

                Assignment assignment;
                if (!_assignments.TryGetValue(engagement.Ticket, out assignment))
                {
                    continue;
                }

                MissileScript missile = assignment.Missile;
                bool spent = missile == null || missile.Detonated || missile.IsDestroyed;
                bool expired = false;

                if (spent)
                {
                    // 导弹结束不等于没打中。命中与打空在导弹一侧完全一样，
                    // 差别只在目标会不会紧接着消失，所以先静默等一个确认窗口再决定补射。
                    if (engagement.ConfirmUntil <= 0f)
                    {
                        engagement.ConfirmUntil = now + ConfirmSeconds;
                        engagement.State = OodaState.AwaitResult;
                        engagement.StateSince = now;
                        continue;
                    }

                    if (now < engagement.ConfirmUntil)
                    {
                        continue;
                    }

                    NoteFailure(engagement, now);
                    expired = true;
                }
                else
                {
                    if (now - assignment.Watch.FiredAt >= LaunchGraceSeconds &&
                        HasFailed(engagement, assignment, missile, now))
                    {
                        NoteFailure(engagement, now);
                        expired = true;
                    }
                    else if (now >= engagement.ResultDeadline)
                    {
                        expired = true;
                    }
                }

                if (expired)
                {
                    _expired.Add(engagement);
                }
            }

            for (int i = 0; i < _expired.Count; i++)
            {
                Abort(_expired[i]);
            }
        }

        // 判定这次拦截是否已经不可能命中。
        //
        // 只在动力段结束后判能量与转弯：推力还在时能量能补回来，这时候下结论会误杀。
        private bool HasFailed(EngagementTarget engagement, Assignment assignment, MissileScript missile, float now)
        {
            var part = missile.PartScript;
            var body = part != null && part.Body != null ? part.Body.RigidBody : null;
            if (body == null)
            {
                return true;
            }

            Vector3 missilePosition = Utility.ConvertFloatingOriginToAbsolutePosition(body.position);
            Vector3 missileVelocity = body.velocity;
            float seaLevel = _host.SeaLevelAbsoluteY;

            if (missilePosition.y < seaLevel - EngagementTarget.SubmergedMargin)
            {
                return true;
            }

            // 原版一旦清空 CurrentTarget 就不会再赋回来，所以 null 即永久。
            // Fox1 由 AutoEngagementMaintainLockPatch 保留绑定，不会走到这里。
            if (missile.CurrentTarget == null)
            {
                return true;
            }

            if (engagement.Motion.Confidence == ConfidenceTier.Invalid)
            {
                return false;
            }

            Vector3 targetPosition = engagement.Motion.Position;
            Vector3 targetVelocity = engagement.Motion.Velocity;
            Vector3 offset = targetPosition - missilePosition;
            float range = offset.magnitude;
            if (!EngagementMath.IsFinite(range) || range < 1f)
            {
                return false;
            }

            Vector3 lineOfSight = offset / range;
            Vector3 relative = targetVelocity - missileVelocity;
            float rangeRate = Vector3.Dot(relative, lineOfSight);

            float gravity = Physics.gravity.magnitude;
            if (!EngagementMath.IsFinite(gravity) || gravity <= 0f)
            {
                gravity = 9.81f;
            }

            assignment.Watch.Observe(now,
                SpecificEnergy(missilePosition, missileVelocity, seaLevel, gravity),
                SpecificEnergy(targetPosition, targetVelocity, seaLevel, gravity),
                range);

            bool opening = rangeRate > 0f;
            if (!opening)
            {
                assignment.Watch.RecedeSince = 0f;
            }
            else if (assignment.Watch.RecedeSince <= 0f)
            {
                assignment.Watch.RecedeSince = now;
            }

            if (!missile.OutOfFuel)
            {
                assignment.Watch.EnergySince = 0f;
                assignment.Watch.TurnSince = 0f;
                return false;
            }

            // 兜底：油尽后一直在拉开距离，能量判据对几何问题不敏感，这条补上。
            if (assignment.Watch.RecedeSince > 0f && now - assignment.Watch.RecedeSince >= RecedeSeconds)
            {
                return true;
            }

            // 转弯能力：所需转向角速度超过额定值，说明追不回来了。
            Vector3 transverse = relative - Vector3.Dot(relative, lineOfSight) * lineOfSight;
            float requiredDegrees = transverse.magnitude / range * Mathf.Rad2Deg;
            float ratedDegrees = RatedTurnRate(missile, missileVelocity.magnitude);
            if (ratedDegrees > 0f && requiredDegrees > ratedDegrees)
            {
                if (assignment.Watch.TurnSince <= 0f)
                {
                    assignment.Watch.TurnSince = now;
                }

                if (now - assignment.Watch.TurnSince >= TurnLossSeconds)
                {
                    engagement.MinMissileTurnRate =
                        Mathf.Max(engagement.MinMissileTurnRate, requiredDegrees * MinTurnFactor);
                    return true;
                }
            }
            else
            {
                assignment.Watch.TurnSince = 0f;
            }

            // 近炸半径内不判能量：小幅亏欠仍可能靠近炸命中。
            float proximity = missile.Modifier != null ? missile.Modifier.ProximityDetonationRangeMax : 0f;
            if (proximity > 0f && range < proximity * ProximityGuardFactor)
            {
                assignment.Watch.EnergySince = 0f;
                return false;
            }

            // 能量：预测 H 秒后仍没有余量，且正在拉开距离。
            float projected = assignment.Watch.MissileEnergyRate * EnergyHorizonSeconds;
            float projectedTarget = assignment.Watch.TargetEnergyRate * EnergyHorizonSeconds;
            bool deficit = assignment.Watch.HasTrend
                ? (SpecificEnergy(missilePosition, missileVelocity, seaLevel, gravity) + projected <
                   EnergyAdvantage * (SpecificEnergy(targetPosition, targetVelocity, seaLevel, gravity) + projectedTarget))
                : false;

            if (deficit && opening)
            {
                if (assignment.Watch.EnergySince <= 0f)
                {
                    assignment.Watch.EnergySince = now;
                }

                if (now - assignment.Watch.EnergySince >= EnergyLossSeconds)
                {
                    engagement.MinMissileSpeed =
                        Mathf.Max(engagement.MinMissileSpeed, targetVelocity.magnitude * MinSpeedFactor);
                    return true;
                }
            }
            else
            {
                assignment.Watch.EnergySince = 0f;
            }

            return false;
        }

        // 比能量（J/kg）。用绝对高度减绝对海平面，与落水判据同一基准。
        private static float SpecificEnergy(Vector3 position, Vector3 velocity, float seaLevel, float gravity)
        {
            return 0.5f * velocity.sqrMagnitude + gravity * (position.y - seaLevel);
        }

        // 额定转向角速度（度/秒）。照抄原版 MissileFlightPhysicsLegacy 的算法：
        // 可达角速度随当前速度/最大速度线性衰减，下限 0.3，再加上推力矢量项。
        private static float RatedTurnRate(MissileScript missile, float speed)
        {
            var data = missile != null ? missile.Modifier : null;
            if (data == null)
            {
                return 0f;
            }

            float scale = data.MaxSpeed > 0f ? Mathf.Clamp(speed / data.MaxSpeed, 0.3f, 1f) : 1f;
            return data.MaxHeadingAngleAdjustmentRate * scale + data.MaxThrustVectoringRate;
        }

        private void NoteFailure(EngagementTarget engagement, float now)
        {
            engagement.FailedAttempts++;
            if (engagement.FailedAttempts < MaxFailedAttempts)
            {
                return;
            }

            engagement.FailedAttempts = 0;
            engagement.HoldUntil = now + HoldSeconds;
        }
        private void Abort(EngagementTarget engagement)
        {
            if (engagement == null || engagement.Ticket == 0)
            {
                return;
            }

            CancelTicket(engagement.Ticket);

            engagement.Ticket = 0;
            engagement.Missile = null;
            engagement.State = OodaState.Track;
            engagement.StateSince = _host.PhysicsTime;
            engagement.ResultDeadline = 0f;
            engagement.ConfirmUntil = 0f;
        }

        private WeaponChannel ChannelFor(MissileWeaponSystem group, bool create)
        {
            if (group == null)
            {
                return null;
            }

            WeaponChannel channel;
            if (_channels.TryGetValue(group, out channel))
            {
                return channel;
            }

            if (!create)
            {
                return null;
            }

            channel = new WeaponChannel();
            _channels.Add(group, channel);
            return channel;
        }

        internal int AssignmentCount => _assignments.Count;
    }
}
