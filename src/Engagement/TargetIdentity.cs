using Assets.Scripts.Craft;
using Assets.Scripts.Flight.Combat;
using Assets.Scripts.Flight.WorldObjects.Combat.Targets;
using Assets.Scripts.Multiplayer;

namespace SP2MissileOptimization.Engagement
{
    // 目标实例的稳定标识。
    //
    // 身份来源是游戏自己分配的对象，不是我们自己造的数字：
    //   - Target 对象本身随一次载具生成而创建，重建即换新对象
    //   - (PlayerId, NetworkSpawnId) 在同一次飞行场景内全局唯一，服务器自增分配
    //
    // 因此"同一玩家换载具"表现为 Target 引用变化 + SpawnId 变化，两者都可用于识别。
    // 战果判定只认 TargetDied；本结构用于前后实例的对照。
    internal readonly struct TargetIdentity
    {
        internal readonly Target Target;
        internal readonly int PlayerId;
        internal readonly ushort SpawnId;
        internal readonly bool IsMissile;

        private TargetIdentity(Target target, int playerId, ushort spawnId, bool isMissile)
        {
            Target = target;
            PlayerId = playerId;
            SpawnId = spawnId;
            IsMissile = isMissile;
        }

        internal bool IsValid => Target != null;

        // 有能力识别到所属玩家时才可信；远端导弹与玩家均走同一条网络身份。
        internal bool HasOwner => PlayerId >= 0;

        internal bool SameInstance(TargetIdentity other) => ReferenceEquals(Target, other.Target);

        internal static bool TryBuild(Target target, out TargetIdentity identity)
        {
            identity = default(TargetIdentity);
            if (target == null)
            {
                return false;
            }

            var playerTarget = target as PlayerTarget;
            if (playerTarget != null)
            {
                var player = playerTarget.Player;
                var network = NetworkOf(player != null ? player.Aircraft : null);
                identity = new TargetIdentity(target,
                    network != null ? network.PlayerId : -1,
                    network != null ? network.NetworkSpawnId : (ushort)0,
                    false);
                return true;
            }

            var missileTarget = target as EnemyWeaponMissileTarget;
            if (missileTarget != null)
            {
                var missile = missileTarget.Missile;
                var part = missile != null ? missile.PartScript : null;
                var network = NetworkOf(part != null ? part.Aircraft : null);
                identity = new TargetIdentity(target,
                    network != null ? network.PlayerId : -1,
                    network != null ? network.NetworkSpawnId : (ushort)0,
                    true);
                return true;
            }

            return false;
        }

        private static NetworkAircraftScript NetworkOf(AircraftScript aircraft) =>
            aircraft != null ? aircraft.NetworkAircraft as NetworkAircraftScript : null;
    }
}
