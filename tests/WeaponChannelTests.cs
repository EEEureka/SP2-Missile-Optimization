using System;

namespace SP2MissileOptimization.Engagement
{
    internal static class WeaponChannelTests
    {
        private static int _checks;

        private static void Check(bool condition, string description)
        {
            if (!condition) throw new InvalidOperationException(description);
            _checks++;
        }

        private static bool Near(float actual, float expected, float tolerance = 1e-3f) =>
            Math.Abs(actual - expected) <= tolerance;

        private static void Take(WeaponChannel channel, float now, long expected, string description)
        {
            long taskId;
            Check(channel.TryTakeReady(now, out taskId) && taskId == expected, description);
        }

        private static void Idle(WeaponChannel channel, float now, string description)
        {
            long taskId;
            Check(!channel.TryTakeReady(now, out taskId) && taskId == 0, description);
        }

        // 基础排队：低威胁先入队，高威胁后入队，取出的顺序是高威胁先。
        private static void ThreatOrder()
        {
            var channel = new WeaponChannel();
            Check(channel.Enqueue(1, 1, 0f, 2f), "the low-threat task is accepted first");
            Check(channel.Enqueue(2, 9, 0f, 2f), "the high-threat task is accepted later");
            Check(channel.Count == 2 && channel.PendingCount == 2, "both tasks wait in the queue");
            Take(channel, 0f, 2, "the later high-threat task is taken first");
            Check(channel.HasSubmission && channel.SubmittedTaskId == 2, "the taken task becomes the transaction");
            channel.ReportFired(2, 0f, 2f);
            Check(Near(channel.LastFiredAt, 0f) && Near(channel.CooldownUntil, 2f),
                "the receipt sets the channel clock and the original cooldown");
            Check(channel.Count == 1 && !channel.HasSubmission, "the fired task leaves the channel");
            Take(channel, 2f, 1, "the low-threat task follows on the shared clock");
        }

        // 同威胁先来后到。
        private static void SameThreatFifo()
        {
            var channel = new WeaponChannel();
            channel.Enqueue(7, 4, 0f, 2f);
            channel.Enqueue(8, 4, 0f, 2f);
            channel.Enqueue(9, 4, 0f, 2f);
            Take(channel, 0f, 7, "the first of three equal threats is taken first");
            channel.ReportFired(7, 0f, 2f);
            Take(channel, 2f, 8, "the second of three equal threats follows");
            channel.ReportFired(8, 2f, 2f);
            Take(channel, 4f, 9, "the third of three equal threats follows");
        }

        // 中威胁插队：已有高、低两个未提交任务时插入中威胁，顺序变为高 → 中 → 低。
        // 顺带核对上游更新威胁后的重排与同威胁次序。
        private static void ThreatInsertion()
        {
            var channel = new WeaponChannel();
            channel.Enqueue(1, 1, 0f, 2f);
            channel.Enqueue(2, 9, 0f, 2f);
            channel.Enqueue(3, 5, 0f, 2f);
            Take(channel, 0f, 2, "a new middle threat queues between the high and the low one (high)");
            channel.ReportFired(2, 0f, 2f);
            Take(channel, 2f, 3, "a new middle threat queues between the high and the low one (middle)");
            channel.ReportFired(3, 2f, 2f);
            Take(channel, 4f, 1, "a new middle threat queues between the high and the low one (low)");

            var raised = new WeaponChannel();
            raised.Enqueue(1, 1, 0f, 2f);
            raised.Enqueue(2, 5, 0f, 2f);
            Check(raised.UpdateThreat(1, 8), "raising a threat is accepted");
            Take(raised, 0f, 1, "raising a threat re-sorts the un-submitted queue");

            var tied = new WeaponChannel();
            tied.Enqueue(1, 4, 0f, 2f);
            tied.Enqueue(2, 4, 0f, 2f);
            tied.Enqueue(3, 2, 0f, 2f);
            Check(tied.UpdateThreat(1, 2) && tied.UpdateThreat(3, 4), "threat updates are accepted");
            Take(tied, 0f, 2, "equal threats keep the original enqueue order after a re-sort");
        }

        // 已提交不受插队影响：取走队首提交后，剩余队列重排不影响已提交的那个。
        private static void SubmittedTransaction()
        {
            var channel = new WeaponChannel();
            channel.Enqueue(1, 9, 0f, 2f);
            channel.Enqueue(2, 1, 0f, 2f);
            Take(channel, 0f, 1, "the high-threat head is committed");
            Idle(channel, 0f, "a channel commits one transaction at a time");
            Check(channel.Enqueue(3, 5, 0f, 2f), "a new task may queue behind a committed transaction");
            Check(channel.UpdateThreat(2, 8), "the remaining queue accepts a threat update");
            Check(channel.UpdateThreat(1, 100), "the committed task accepts a threat update");
            Check(channel.HasSubmission && channel.SubmittedTaskId == 1 && channel.PendingCount == 2,
                "re-sorting and new arrivals leave the committed task untouched");
            Idle(channel, 10f, "the committed transaction still blocks the channel");
            channel.ReportFired(1, 0f, 2f);
            Check(!channel.IsQueued(1), "the committed task leaves the channel when its receipt arrives");
            Take(channel, 2f, 2, "the re-sorted queue decides the shot after the receipt");
            channel.ReportFired(2, 2f, 2f);
            Take(channel, 4f, 3, "the remaining task follows");
        }

        // 同组异间隔：A 间隔 1 秒、B 间隔 3 秒，双向各测一次。
        private static void PerMissileIntervals()
        {
            var forward = new WeaponChannel();
            forward.Enqueue(1, 5, 0f, 1f);
            forward.Enqueue(2, 5, 0f, 3f);
            Take(forward, 10f, 1, "missile A with the one-second interval fires first");
            forward.ReportFired(1, 10f, 3f);
            float estimate;
            Check(forward.TryEstimateEarliest(2, out estimate) && Near(estimate, 13f),
                "the next missile B waits its own three-second interval");
            Idle(forward, 12.5f, "B is not ready before its own interval elapses");
            Take(forward, 13f, 2, "B fires at t=13 after A fired at t=10");

            var reverse = new WeaponChannel();
            reverse.Enqueue(2, 5, 0f, 3f);
            reverse.Enqueue(1, 5, 0f, 1f);
            Take(reverse, 10f, 2, "missile B with the three-second interval fires first");
            reverse.ReportFired(2, 10f, 1f);
            Check(reverse.TryEstimateEarliest(1, out estimate) && Near(estimate, 11f),
                "the next missile A waits its own one-second interval");
            Idle(reverse, 10.5f, "A is not ready before its own interval elapses");
            Take(reverse, 11f, 1, "A fires at t=11 after B fired at t=10");
        }

        // 冷却不清零：重排、换目标、Cancel 之后 SyncClock 传入的 cooldownUntil 仍然生效。
        private static void CooldownSurvives()
        {
            var channel = new WeaponChannel();
            channel.SyncClock(0f, -1f, 25f);
            Check(Near(channel.CooldownUntil, 25f) && float.IsNaN(channel.LastFiredAt),
                "the original cooldown is adopted while there is no fire record");
            channel.Enqueue(1, 9, 0f, 2f);
            channel.Enqueue(2, 5, 0f, 2f);
            Idle(channel, 24.5f, "the original cooldown gates the whole channel");
            Check(channel.UpdateThreat(1, 2), "a threat update is accepted while cooling down");
            Check(channel.Cancel(2), "a withdrawn allocation is accepted while cooling down");
            channel.Enqueue(3, 7, 0f, 2f);
            Idle(channel, 24.5f, "reordering, cancelling and retargeting keep the original cooldown");
            Take(channel, 25f, 3, "the synced cooldown still expires at its own time");
            channel.ReportFired(3, 25f, 2f);
            channel.SyncClock(25f, 25f, 30f);
            Idle(channel, 29.5f, "a later original cooldown read still applies after a fire");
            Take(channel, 30f, 1, "the channel fires when the original clock allows");
        }

        // 干扰弹闸门：Suspend 后不再被取出，期间其他任务照常发射且不吃掉它的排队位。
        private static void JamGate()
        {
            var channel = new WeaponChannel();
            channel.Enqueue(1, 9, 0f, 2f);
            channel.Enqueue(2, 5, 0f, 2f);
            channel.Enqueue(3, 1, 0f, 2f);
            Check(channel.Suspend(1), "the jammed target is withdrawn");
            Check(channel.IsSuspended(1) && channel.IsQueued(1), "the withdrawn task stays known to the channel");
            Check(channel.PendingCount == 2 && channel.Count == 3, "the withdrawn task no longer occupies a queue slot");
            Take(channel, 0f, 2, "the next threat fires at t=0 while the jam lasts");
            channel.ReportFired(2, 0f, 2f);
            Take(channel, 2f, 3, "the lowest threat fires on the following channel slot");
            channel.ReportFired(3, 2f, 2f);
            Idle(channel, 1000f, "an open-ended jam never becomes ready on its own");
        }

        // 干扰闸门：Resume 后按当时威胁重新入队，不回到原位。
        private static void JamResumeOrder()
        {
            var channel = new WeaponChannel();
            channel.Enqueue(1, 9, 0f, 2f);
            Check(channel.Suspend(1), "the jammed high-threat task is withdrawn");
            channel.Enqueue(2, 9, 0f, 2f);
            channel.Enqueue(3, 4, 0f, 2f);
            Check(channel.Resume(1, 5f), "the jammed task returns");
            Check(!channel.IsSuspended(1) && channel.IsQueued(1), "the resumed task is back in the queue");
            Take(channel, 5f, 2, "a peer that queued during the jam keeps the earlier equal-threat slot");
            channel.ReportFired(2, 5f, 2f);
            Take(channel, 7f, 1, "the resumed task follows at its own threat");
            Check(!channel.Resume(3, 0f), "a task that is not suspended cannot be resumed");

            var raised = new WeaponChannel();
            raised.Enqueue(1, 2, 0f, 2f);
            Check(raised.Suspend(1), "a low-threat task is withdrawn");
            raised.Enqueue(2, 5, 0f, 2f);
            Check(raised.UpdateThreat(1, 8), "a withdrawn task still accepts a threat update");
            Check(raised.Resume(1, 0f), "the withdrawn task returns");
            Take(raised, 0f, 1, "a resumed task is ranked by the threat it has at resume time");
        }

        // 干扰闸门带恢复时刻：到点自动恢复，恢复前不占排队位。
        private static void JamExpiry()
        {
            var channel = new WeaponChannel();
            channel.Enqueue(1, 9, 0f, 2f);
            channel.Enqueue(2, 1, 0f, 2f);
            Check(channel.Suspend(1, 5f), "the jam records the five-second recovery time");
            Take(channel, 0f, 2, "the other target fires during the jam");
            channel.ReportFired(2, 0f, 2f);
            Idle(channel, 4.5f, "the jam still holds the task out before its recovery time");
            Take(channel, 5f, 1, "the task returns at its own recovery time");
        }

        // 幂等：同一 taskId 重复 Enqueue 不产生两条。
        private static void IdempotentEnqueue()
        {
            var channel = new WeaponChannel();
            Check(channel.Enqueue(1, 5, 0f, 2f), "the first enqueue is accepted");
            Check(!channel.Enqueue(1, 9, 0f, 1f), "a repeated enqueue of the same allocation is rejected");
            Check(channel.Count == 1 && channel.PendingCount == 1, "a repeated enqueue does not duplicate the task");
            float earliest;
            Check(channel.TryEstimateEarliest(1, out earliest) && Near(earliest, 0f),
                "a repeated enqueue does not overwrite the original parameters");
            Take(channel, 0f, 1, "the single task is taken once");
            Check(!channel.Enqueue(1, 1, 0f, 1f), "a committed task id cannot be enqueued again");
            Check(!channel.IsQueued(99), "an unknown task id is not reported as queued");
        }

        // 空通道：TryTakeReady 返回 false 不抛异常，未知标识的操作不抛异常。
        private static void EmptyChannel()
        {
            var channel = new WeaponChannel();
            Idle(channel, 0f, "an empty channel has nothing to submit");
            Check(channel.Count == 0 && channel.PendingCount == 0 && !channel.HasSubmission &&
                channel.SubmittedTaskId == 0, "an empty channel reports an empty state");
            Check(!channel.Cancel(1) && !channel.UpdateThreat(1, 2) && !channel.Suspend(1) &&
                !channel.Resume(1, 0f), "unknown task ids are rejected without throwing");
            float earliest;
            Check(!channel.TryEstimateEarliest(1, out earliest), "an unknown task has no estimate");
            channel.SyncClock(1f, -1f, 0f);
            Check(float.IsNaN(channel.LastFiredAt), "a negative last-fire input means no fire record");
            channel.ReportFired(1, 1f, 2f);
            channel.ReportBlocked(1);
            Idle(channel, 1f, "a receipt for an unknown task does not invent a queue entry");
        }

        // ReportBlocked：任务回到待发状态，可再次被取出；可选的重试时刻把它挡在门外。
        private static void BlockedReceipt()
        {
            var channel = new WeaponChannel();
            channel.Enqueue(1, 5, 0f, 2f);
            Take(channel, 0f, 1, "the head task is committed");
            channel.ReportBlocked(1);
            Check(!channel.HasSubmission && channel.SubmittedTaskId == 0, "a blocked receipt clears the transaction");
            Check(channel.IsQueued(1) && channel.PendingCount == 1, "the blocked task returns to the pending queue");
            Take(channel, 0f, 1, "the blocked task can be submitted again once it is rechecked");
            channel.ReportBlocked(1, 5f);
            Idle(channel, 4.5f, "a retry time keeps the blocked task out of the next frames");
            Take(channel, 5f, 1, "the blocked task returns when its retry time arrives");
        }

        // 队首暂时掉锁时，后面的任务可以使用不会推迟它的空档（设计稿第 215 行）。
        private static void GapSlot()
        {
            var channel = new WeaponChannel();
            channel.Enqueue(1, 9, 100f, 2f);
            channel.Enqueue(2, 1, 0f, 1f);
            Take(channel, 0f, 2, "a ready low-threat task uses a gap that does not delay the head");
            channel.ReportFired(2, 0f, 1f);
            float earliest;
            Check(channel.TryEstimateEarliest(1, out earliest) && Near(earliest, 100f),
                "the gap shot leaves the high-threat estimate at its own readiness");

            var refused = new WeaponChannel();
            refused.Enqueue(1, 9, 100f, 200f);
            refused.Enqueue(2, 1, 0f, 1f);
            Idle(refused, 0f, "a gap shot that would push the head past its own time is refused");
        }

        // 手动/地图发射等外部出弹经 SyncClock 更新共用时钟。
        private static void ExternalFire()
        {
            var channel = new WeaponChannel();
            channel.SyncClock(10f, 8f, 9f);
            channel.Enqueue(1, 5, 0f, 3f);
            Check(Near(channel.LastFiredAt, 8f), "an external shot sets the shared last-fire time");
            float earliest;
            Check(channel.TryEstimateEarliest(1, out earliest) && Near(earliest, 11f),
                "the external shot's own interval gates the next shot");
        }

        private static void RejectedSubmission()
        {
            var channel = new WeaponChannel();
            channel.Enqueue(1, 2, 0f, 1f);
            channel.Enqueue(2, 1, 0f, 1f);
            Take(channel, 0f, 1, "first submission");
            Check(!channel.Cancel(1) && !channel.RejectSubmission(2), "outside cancellation and stale receipt refused");
            Check(channel.HasSubmission && channel.Count == 2, "other task remains intact");
            Check(channel.RejectSubmission(1) && !channel.RejectSubmission(1), "one terminal receipt per task");
            Take(channel, 0f, 2, "next task can proceed after rejection");
            Check(!channel.RejectSubmission(1) && channel.SubmittedTaskId == 2, "late receipt ignored");
            channel.ReportBlocked(2, 1f);
            Check(channel.Cancel(2) && channel.Count == 0 && !channel.HasSubmission, "blocked task can be cleared");
        }

        public static void Main(string[] args)
        {
            RejectedSubmission();
            ThreatOrder();
            SameThreatFifo();
            ThreatInsertion();
            SubmittedTransaction();
            PerMissileIntervals();
            CooldownSurvives();
            JamGate();
            JamResumeOrder();
            JamExpiry();
            IdempotentEnqueue();
            EmptyChannel();
            BlockedReceipt();
            GapSlot();
            ExternalFire();
            Console.WriteLine("PASS weapon channel checks: " + _checks);
        }
    }
}
