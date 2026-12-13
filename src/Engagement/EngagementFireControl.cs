using System.Collections.Generic;
using Assets.Scripts.Craft.Parts.Modifiers.Weapons;
using Assets.Scripts.Craft.Parts.Modifiers.Weapons.Seeker;
using Assets.Scripts.Flight.Combat;

namespace SP2MissileOptimization.Engagement
{
    // 自动交战的发射执行层。
    //
    // 与原版 WeaponSystem 的发射账本完全隔离。原版那一套是给玩家手动操作用的：
    //   · _time        该武器组被选中期间的累计时长（未选中不增长）
    //   · _fireTime    下一次可发射的 _time 阈值，发射后写成 _time + 下一枚弹的 FireDelay
    //   · _activeMissile / _activeWeapon  玩家当前轮到的弹与部件
    //   · _firedContinuousMissiles        原版据此把在飞的 Fox1 重定向到玩家选中的目标
    //
    // 自动交战一处都不读、一处都不写，直接调用 MissileScript.Fire(trackedTarget)。
    // 它自己完成解挂、点火、物理初始化，并由 OnFire 触发 TargetingSystem.OnMissileFired
    // （联网同步依赖这个事件，不能绕过）。组内排空间隔由 WeaponChannel 自己的
    // lastFiredAt + FireDelay 负责，与本类的原版状态无关。
    internal static class EngagementFireControl
    {
        // 用指定弹对指定目标执行一次真实发射。返回 true 表示这枚弹确实离架了。
        //
        // 不走 MissileWeaponSystem.Fire 的三个理由：
        //   1. 它会读写 _time / _fireTime，而这两个字段属于玩家的手动发射节奏；
        //   2. 它会改写 _activeMissile / _activeWeapon，玩家选中的组会因此跳到别的弹；
        //   3. 它会把 ContinuousLock 弹塞进 _firedContinuousMissiles，之后玩家一换目标，
        //      原版 ProcessTarget 就会把自动发射的在飞弹全部重定向过去。
        internal static bool TryFire(MissileWeaponSystem group, MissileScript missile, TrackedTarget track)
        {
            if (group == null || missile == null || track == null || track.Target == null)
            {
                return false;
            }

            if (missile.Fired || missile.Detonated || missile.IsDestroyed || missile.CurrentAmmo <= 0)
            {
                return false;
            }

            WeaponPart part = FindPart(group, missile);
            if (part == null || !part.IsActive)
            {
                return false;
            }

            // 导引兼容复核：激光导引已被排除，这里再用弹自己的判据确认一次。
            IMissileSeeker seeker = missile.Seeker;
            if (seeker == null || !seeker.GetSuitabilityForTarget(track))
            {
                return false;
            }

            missile.Fire(track);
            return missile.Fired;
        }

        internal static WeaponPart FindPart(MissileWeaponSystem group, MissileScript missile)
        {
            if (group == null || missile == null)
            {
                return null;
            }

            foreach (WeaponPart part in group.Weapons)
            {
                if (ReferenceEquals(part.Weapon, missile))
                {
                    return part;
                }
            }

            return null;
        }

        // 该组是否还有可发射的弹药。
        internal static bool HasAmmo(MissileWeaponSystem group)
        {
            if (group == null)
            {
                return false;
            }

            foreach (WeaponPart part in group.Weapons)
            {
                var missile = part.Weapon as MissileScript;
                if (part.IsActive && part.Weapon != null && part.Weapon.CurrentAmmo > 0 &&
                    !(missile != null && missile.Fired))
                {
                    return true;
                }
            }

            return false;
        }

        internal static List<WeaponPart> MountedParts(MissileWeaponSystem group, List<WeaponPart> buffer)
        {
            buffer.Clear();
            if (group == null)
            {
                return buffer;
            }

            foreach (WeaponPart part in group.Weapons)
            {
                var missile = part.Weapon as MissileScript;
                if (missile == null || missile.Fired || missile.CurrentAmmo <= 0)
                {
                    continue;
                }

                if (!part.IsActive || missile.Modifier == null)
                {
                    continue;
                }

                // 激光导引只能锁定激光标记，排除在自动交战之外。
                if (missile.Modifier.Seeker == SeekerType.Laser)
                {
                    continue;
                }

                buffer.Add(part);
            }

            return buffer;
        }
    }
}
