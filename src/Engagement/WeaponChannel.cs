using System;
using System.Collections.Generic;

namespace SP2MissileOptimization.Engagement
{
    // 一条武器通道 = 一个原版 WeaponSystem（按武器组）的发射排队。纯逻辑，不引用任何游戏类型。
    //
    // 原版时钟语义（见 MissileWeaponSystem）：WeaponSystem._time 是该武器组被选中期间的累计时长，
    // MissileWeaponSystem._fireTime 是下一次可发射的 _time 阈值。发射成功后
    // _fireTime = _time + 刚选中的下一枚弹的 FireDelay，所以组内每枚弹有各自的间隔。
    // 通道把它们当外部输入：主控从 FieldRef 读出后经 SyncClock / ReportFired 传入，
    // 通道内部不反射、不读 Time.time。取消选中再选回不会清零 _time，因此通道只前进不后退。
    internal sealed class WeaponChannel
    {
        // 浮点时间比较容差。绝对值下限 1e-4 秒，另按数值量级补 1e-6 的相对量（float 精度约 1.2e-7）。
        private const float TimeEpsilon = 1e-4f;

        // 任务在通道里的三种状态。只有 Pending 参与排队；Submitted 的发射事务由原事务完成；
        // Suspended 在恢复时刻之前不占排队位。
        private enum EntryState
        {
            Pending = 0,
            Submitted = 1,
            Suspended = 2
        }

        private sealed class Entry
        {
            internal long TaskId;
            internal EntryState State;
            internal int Threat;
            internal float ReadyAt;
            internal float FireDelay;
            internal long Sequence;
            internal float SuspendUntil;
        }

        private readonly Dictionary<long, Entry> _entries = new Dictionary<long, Entry>();

        // 未提交的任务，始终按（威胁降序, 入队序升序）排列。
        private readonly List<Entry> _pending = new List<Entry>();

        // 暂停中的任务，顺序无意义；恢复时按当时的威胁重新插入。
        private readonly List<Entry> _suspended = new List<Entry>();

        private long _sequence;
        private float _now;
        private bool _hasFired;
        private float _lastFiredAt;
        private float _cooldownUntil;
        private bool _hasSubmission;
        private long _submittedTaskId;

        // 通道仍记住的任务数（待发 + 暂停 + 已提交未回执）。
        internal int Count => _entries.Count;

        // 尚未提交、正在排队的任务数。
        internal int PendingCount => _pending.Count;

        // 是否有已提交但还没回执的发射事务。一条通道同一时刻最多一个。
        internal bool HasSubmission => _hasSubmission;

        // 已提交事务的任务标识；没有时为 0。
        internal long SubmittedTaskId => _hasSubmission ? _submittedTaskId : 0L;

        // 原版仍有效的冷却到期时刻。只前进不后退，与原版 _fireTime 一致。
        internal float CooldownUntil => _cooldownUntil;

        // 最近一次实际发射时刻；还没有发射记录时为 NaN。
        internal float LastFiredAt => _hasFired ? _lastFiredAt : float.NaN;

        // 最近一次 SyncClock 传入的模拟时刻。
        internal float Now => _now;

        // 入队。taskId 是分配单标识，必须为正（0 保留给"没有任务"），重复调用同一个 taskId 是幂等的
        // （返回 false，不改动已有条目）。threat 越大越优先；readyAt 是弹药/锁定就绪时刻；
        // fireDelay 是这枚弹自己的发射间隔。
        internal bool Enqueue(long taskId, int threat, float readyAt, float fireDelay)
        {
            if (taskId <= 0L || _entries.ContainsKey(taskId)) return false;
            var entry = new Entry
            {
                TaskId = taskId,
                State = EntryState.Pending,
                Threat = threat,
                ReadyAt = NormalizeTime(readyAt),
                FireDelay = NormalizeDelay(fireDelay),
                Sequence = ++_sequence
            };
            _entries.Add(taskId, entry);
            InsertPending(entry);
            return true;
        }

        // 上游更新威胁等级。待发任务立即重排并保留原入队序；暂停中的任务只更新记录，
        // 恢复时按新威胁入队。已提交的任务不受影响（事务继续完成）。
        internal bool UpdateThreat(long taskId, int threat)
        {
            Entry entry;
            if (!_entries.TryGetValue(taskId, out entry)) return false;
            if (entry.Threat == threat) return true;
            entry.Threat = threat;
            if (entry.State != EntryState.Pending) return true;
            _pending.Remove(entry);
            InsertPending(entry);
            return true;
        }

        // 目标进入不可发射状态：移出排队，只能由 Resume 恢复。
        internal bool Suspend(long taskId) => Suspend(taskId, float.PositiveInfinity);

        // 同上，并记下恢复时刻 resumeAt（上游的首版 5 秒闸门）。到点后由 TryTakeReady 自动恢复。
        internal bool Suspend(long taskId, float resumeAt)
        {
            Entry entry;
            if (!_entries.TryGetValue(taskId, out entry)) return false;
            // 已提交的发射事务由原事务完成，不因干扰撤销。
            if (entry.State == EntryState.Submitted) return false;
            float until = EngagementMath.IsFinite(resumeAt) ? resumeAt : float.PositiveInfinity;
            if (entry.State == EntryState.Suspended)
            {
                entry.SuspendUntil = until;
                return true;
            }
            _pending.Remove(entry);
            entry.State = EntryState.Suspended;
            entry.SuspendUntil = until;
            _suspended.Add(entry);
            return true;
        }

        // 恢复可发射：按当时的威胁重新入队，入队序取当前时刻，即排在同等威胁的任务之后（不回原位）。
        internal bool Resume(long taskId, float readyAt)
        {
            Entry entry;
            if (!_entries.TryGetValue(taskId, out entry) || entry.State != EntryState.Suspended) return false;
            float ready = NormalizeTime(readyAt);
            if (ready < entry.ReadyAt) ready = entry.ReadyAt;
            _suspended.Remove(entry);
            entry.State = EntryState.Pending;
            entry.ReadyAt = ready;
            entry.SuspendUntil = 0f;
            entry.Sequence = ++_sequence;
            InsertPending(entry);
            return true;
        }

        // 撤销（分配被收回）。已提交的发射事务不可撤销，返回 false。
        internal bool Cancel(long taskId)
        {
            Entry entry;
            if (!_entries.TryGetValue(taskId, out entry)) return false;
            if (entry.State == EntryState.Submitted) return false;
            _pending.Remove(entry);
            _suspended.Remove(entry);
            _entries.Remove(taskId);
            return true;
        }

        // 仅由取走任务的调用方结束未完成的提交，外部 Cancel 仍不能撤销正在处理的任务。
        internal bool RejectSubmission(long taskId)
        {
            if (!_hasSubmission || taskId != _submittedTaskId) return false;
            ClearSubmission(taskId);
            _entries.Remove(taskId);
            return true;
        }

        // 上游提供原版时钟。lastFiredAt 传负值表示原版还没有发射记录；cooldownUntil 是原版仍有效的
        // 冷却到期时刻（原版 _fireTime 换算到同一个模拟时间基准）。
        // 两者都只前进不后退：原版 _time 与 _fireTime 单调，通道据此不会早于原版开火。
        // now 记作最近的观测时刻，ReportFired 缺少有效 firedAt 时用它兜底。
        internal void SyncClock(float now, float lastFiredAt, float cooldownUntil)
        {
            if (EngagementMath.IsFinite(now)) _now = now;
            if (EngagementMath.IsFinite(lastFiredAt) && lastFiredAt >= 0f &&
                (!_hasFired || lastFiredAt > _lastFiredAt))
            {
                _hasFired = true;
                _lastFiredAt = lastFiredAt;
            }
            if (EngagementMath.IsFinite(cooldownUntil) && cooldownUntil > _cooldownUntil)
                _cooldownUntil = cooldownUntil;
        }

        // 取当前可以提交发射的任务（至多一个）。取走后任务进入已提交状态，等 ReportFired 或
        // ReportBlocked 回执；一条通道同一时刻只允许一个发射事务。
        //
        // 取的是队列里第一个真正就绪、且此刻发射不会把更高威胁任务推到它自己最早时刻之后的任务。
        // 队首暂时掉锁时，后面的任务可以使用这段不会推迟它的空档（设计稿第 215 行）。
        internal bool TryTakeReady(float now, out long taskId)
        {
            taskId = 0L;
            if (_hasSubmission) return false;
            ResumeExpired(now);
            // 更高威胁任务留给自己的时段下界。发射会把它们的通道门槛推到 now + 它们自己的间隔，
            // 只有 now 不晚于这个下界才不会抢它们的时段。
            float latestSlot = float.PositiveInfinity;
            for (int i = 0; i < _pending.Count; i++)
            {
                Entry entry = _pending[i];
                float earliest = EarliestFireTime(entry);
                if (earliest <= now + Tolerance(now))
                {
                    if (now > latestSlot + Tolerance(latestSlot)) return false;
                    _pending.RemoveAt(i);
                    entry.State = EntryState.Submitted;
                    _hasSubmission = true;
                    _submittedTaskId = entry.TaskId;
                    taskId = entry.TaskId;
                    return true;
                }
                float slot = earliest - entry.FireDelay;
                if (slot < latestSlot) latestSlot = slot;
            }
            return false;
        }

        // 实际发射结果的回执。firedAt 是实际发射的模拟时刻；nextFireDelay 是原版发射后选中的
        // 下一枚弹的 FireDelay（原版据此写 _fireTime = _time + FireDelay），不是刚发那枚的间隔。
        // 对未知或重复上报的 taskId 只更新通道计时，不会误删其他任务。
        internal void ReportFired(long taskId, float firedAt, float nextFireDelay)
        {
            float fired = EngagementMath.IsFinite(firedAt) ? firedAt : _now;
            if (!_hasFired || fired > _lastFiredAt)
            {
                _hasFired = true;
                _lastFiredAt = fired;
            }
            float nextFireAt = fired + NormalizeDelay(nextFireDelay);
            if (nextFireAt > _cooldownUntil) _cooldownUntil = nextFireAt;

            Entry entry;
            if (!_entries.TryGetValue(taskId, out entry)) return;
            ClearSubmission(taskId);
            _pending.Remove(entry);
            _suspended.Remove(entry);
            _entries.Remove(taskId);
        }

        // 发射条件复核失败的回执：任务回到待发状态。
        internal void ReportBlocked(long taskId) => ReportBlocked(taskId, float.NaN);

        // 同上，并把任务就绪时刻推后到 retryNotBefore，避免每帧重复提交同一个暂时不满足条件的任务。
        internal void ReportBlocked(long taskId, float retryNotBefore)
        {
            Entry entry;
            if (!_entries.TryGetValue(taskId, out entry)) return;
            if (EngagementMath.IsFinite(retryNotBefore) && retryNotBefore > entry.ReadyAt)
                entry.ReadyAt = retryNotBefore;
            if (entry.State != EntryState.Submitted) return;
            entry.State = EntryState.Pending;
            ClearSubmission(taskId);
            InsertPending(entry);
        }

        // 估算某个待发任务的最早发射时刻。暂停与已提交的任务没有排队时刻，返回 false。
        internal bool TryEstimateEarliest(long taskId, out float earliest)
        {
            Entry entry;
            if (!_entries.TryGetValue(taskId, out entry) || entry.State != EntryState.Pending)
            {
                earliest = 0f;
                return false;
            }
            earliest = EarliestFireTime(entry);
            return true;
        }

        // 仍在通道里（待发、暂停或已提交）。Enqueue 的幂等判据即这条。
        internal bool IsQueued(long taskId) => _entries.ContainsKey(taskId);

        // 是否因目标不可发射而被移出排队。
        internal bool IsSuspended(long taskId)
        {
            Entry entry;
            return _entries.TryGetValue(taskId, out entry) && entry.State == EntryState.Suspended;
        }

        // 最早发射时刻 = max(任务就绪时刻, 上次实际发射时刻 + 下一枚弹的 FireDelay, 原版冷却到期时刻)。
        // 三个时刻同一基准：调用方传入的游戏模拟时间。"下一枚弹"就是轮到该任务时要发的那枚，
        // 所以间隔按任务自己的 FireDelay 取，而不是通道固定值。没有上一发记录时只按就绪与冷却。
        private float EarliestFireTime(Entry entry)
        {
            float earliest = entry.ReadyAt;
            if (earliest < _cooldownUntil) earliest = _cooldownUntil;
            if (_hasFired)
            {
                float gate = _lastFiredAt + entry.FireDelay;
                if (earliest < gate) earliest = gate;
            }
            return earliest;
        }

        // 到点自动恢复暂停中的任务。恢复按当时的威胁重新入队，排在同等威胁的任务之后。
        private void ResumeExpired(float now)
        {
            for (int i = 0; i < _suspended.Count; )
            {
                Entry entry = _suspended[i];
                if (entry.SuspendUntil > now + Tolerance(now))
                {
                    i++;
                    continue;
                }
                _suspended.RemoveAt(i);
                entry.State = EntryState.Pending;
                if (entry.ReadyAt < entry.SuspendUntil) entry.ReadyAt = entry.SuspendUntil;
                entry.SuspendUntil = 0f;
                entry.Sequence = ++_sequence;
                InsertPending(entry);
            }
        }

        private void ClearSubmission(long taskId)
        {
            if (!_hasSubmission || _submittedTaskId != taskId) return;
            _hasSubmission = false;
            _submittedTaskId = 0L;
        }

        // 稳定插入：威胁从高到低，同威胁按入队序先后。Sequence 唯一，比较不会落到相等的边界。
        private void InsertPending(Entry entry)
        {
            int index = 0;
            while (index < _pending.Count && Compare(_pending[index], entry) <= 0) index++;
            _pending.Insert(index, entry);
        }

        private static int Compare(Entry left, Entry right)
        {
            if (left.Threat != right.Threat) return right.Threat.CompareTo(left.Threat);
            return left.Sequence.CompareTo(right.Sequence);
        }

        // 非有限的就绪时刻按 0 处理（视为立刻就绪），避免 NaN 污染整条时间线。
        private static float NormalizeTime(float value) => EngagementMath.IsFinite(value) ? value : 0f;

        // 非有限或负的间隔按 0 处理。
        private static float NormalizeDelay(float value) =>
            EngagementMath.IsFinite(value) && value > 0f ? value : 0f;

        // 浮点时间容差。数值越大 float 分辨率越差，按量级补一点相对量。
        private static float Tolerance(float value) => Math.Max(TimeEpsilon, Math.Abs(value) * 1e-6f);
    }
}
