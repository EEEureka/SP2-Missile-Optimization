using System;
using System.Runtime.CompilerServices;
using Assets.Scripts.Craft.Parts.Modifiers.Weapons;
using Assets.Scripts.Craft.Parts.Modifiers.Weapons.Seeker;
using Assets.Scripts.Flight.Combat;
using HarmonyLib;
using UnityEngine;

namespace SP2MissileOptimization.Engagement
{
    // 并行 Fox1（ContinuousLock）的锁定接管。
    //
    // 原版 MaintainLock 对 ContinuousLock 要求 CurrentTarget.IsLocked，而 TrackedTarget.IsLocked
    // 每帧被 TargetingSystem.UpdateTargets 清零、只有"当前选中"的目标才会重新赋值。因此多枚
    // Fox1 打不同目标时，未被选中的那些必然失锁，原版无法并行。
    //
    // 只接管 ContinuousLock。其余型号（StandardLock 等）原生语义是"干扰脱锁即永久"，
    // 由原版 MaintainLock 判定即可，我们放行——这样脱锁概率、时机、随机数全部对齐游戏原版。
    //
    // 目标绑定与制导本来就按弹独立（CurrentTarget 各自持有，UpdatePhysics 读各自的 IsLocked），
    // 所以不需要动 _activeMissile 或 _firedContinuousMissiles。
    [HarmonyPatch(typeof(MissileSeeker), nameof(MissileSeeker.MaintainLock))]
    internal static class AutoEngagementMaintainLockPatch
    {
        private sealed class LockState
        {
            // 已脱锁直到该时刻。期间返回 false 但保留 CurrentTarget，导弹惯性飞行。
            internal float LostUntil;

            // 对应原版 MissileSeeker._lastBreakLockChance。
            // 原版该字段永不衰减（衰减写错了字段），不能照抄，否则 Fox1 被干扰一次就永久失锁。
            internal float LastBreakLockChance;
        }

        // 脱锁后的等待时长，与干扰闸门一致。
        private const float LostSeconds = 5f;

        private static readonly ConditionalWeakTable<MissileScript, LockState> States =
            new ConditionalWeakTable<MissileScript, LockState>();

        private static Func<MissileSeeker, MissileScript> _missileGetter;
        private static bool _lookupFailed;

        private static bool Prefix(MissileSeeker __instance, ref bool __result)
        {
            if (!AutoEngagement.Active || __instance == null)
            {
                return true;
            }

            MissileScript missile = MissileOf(__instance);
            if (missile == null || !AutoEngagementMissiles.WasAutoFired(missile))
            {
                return true;
            }

            // 只接管 Fox1。其他型号交回原版，"干扰脱锁即永久"的语义必须由原版决定。
            if (missile.TargetingStyle != TargetingStyle.ContinuousLock)
            {
                return true;
            }

            __result = Maintain(missile, __instance);
            return false;
        }

        // 自动交战 Fox1 的锁定判定：
        //   目标为空或已死 -> 脱锁并清空绑定
        //   干扰等待中     -> 失锁，但保留绑定（等待结束自动恢复）
        //   命中干扰概率   -> 进入 5 秒等待
        //   否则           -> 保持锁定
        //
        // 触发这一支照抄原版 MaintainLock 的干扰判定式，只把"脱锁即清绑定"换成"保留绑定 + 等待"。
        private static bool Maintain(MissileScript missile, MissileSeeker seeker)
        {
            TrackedTarget trackedTarget = missile.CurrentTarget;
            if (trackedTarget == null)
            {
                return false;
            }

            Target target = trackedTarget.Target;
            if (target == null || target.IsDead)
            {
                // 目标确定失效才解绑，避免把干扰误当成目标消失。
                missile.CurrentTarget = null;
                return false;
            }

            LockState state = States.GetValue(missile, key => new LockState());
            float now = Time.time;
            if (state.LostUntil > 0f)
            {
                if (now < state.LostUntil)
                {
                    return false;
                }

                state.LostUntil = 0f;
            }

            // 原版 MaintainLock 只用 GetBreakLockProbability，不用 EvadeLockProbability
            // （后者属于 AcquireTarget 的预锁定阶段）。
            float chance = target.GetBreakLockProbability(seeker.SignatureType);
            if (chance > state.LastBreakLockChance && missile.IsLocked)
            {
                // 原版判定式：1 - p < Random.Range(0.1, 1) 即脱锁。
                if (1f - chance < UnityEngine.Random.Range(0.1f, 1f))
                {
                    // 偏离原版：原版脱锁后不更新该字段（因为它脱锁即永久）。我们 5 秒后要恢复，
                    // 不更新的话恢复第一帧会用同一个 p 再掷一次，必然立刻再脱锁，变成永久抖动。
                    state.LastBreakLockChance = chance;
                    state.LostUntil = now + LostSeconds;
                    return false;
                }

                state.LastBreakLockChance = chance;
            }

            return true;
        }

        // 版本不匹配时静默失配，不影响手动交战。
        private static MissileScript MissileOf(MissileSeeker seeker)
        {
            if (_missileGetter == null && !_lookupFailed)
            {
                try
                {
                    var getter = AccessTools.PropertyGetter(typeof(MissileSeeker), "Missile");
                    if (getter != null)
                    {
                        _missileGetter = AccessTools.MethodDelegate<Func<MissileSeeker, MissileScript>>(getter);
                    }
                    else
                    {
                        _lookupFailed = true;
                    }
                }
                catch
                {
                    _lookupFailed = true;
                }
            }

            return _missileGetter != null ? _missileGetter(seeker) : null;
        }
    }
}
