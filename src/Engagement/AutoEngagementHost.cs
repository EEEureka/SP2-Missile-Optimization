using System.Collections.Generic;
using Assets.Scripts;
using Assets.Scripts.Craft;
using Assets.Scripts.Craft.Parts;
using Assets.Scripts.Craft.Parts.Modifiers.Weapons;
using Assets.Scripts.Flight;
using Assets.Scripts.Flight.Combat;
using Assets.Scripts.Flight.Combat.Teams;
using Assets.Scripts.Flight.WorldObjects.Combat.Targets;
using Assets.Scripts.Multiplayer;
using SP2MissileOptimization.Map;
using UnityEngine;

namespace SP2MissileOptimization.Engagement
{
    // 自动交战的运行时宿主。随飞行场景创建与销毁，所有逐帧工作集中在这里。
    //
    // 不挂在 ChartWindow 上：ChartWindow 在弹窗打开或应用失焦时会整体 early return，
    // 自动交战不能跟着停摆。
    [DefaultExecutionOrder(-19500)]
    internal sealed class AutoEngagementHost : MonoBehaviour
    {
        // 本机保护半径的起点。后续可改为读实际碰撞包围体。
        private const float ProtectionRadius = 150f;
        // 目标速度上界兜底，用于位移自洽性检查。
        private const float DefaultSpeedBound = 500f;
        private const float MissileSpeedBoundFactor = 1.5f;
        // 干扰弹造成的"不可发射"时长与判定阈值。
        private const float InterferenceSeconds = 5f;
        private const float InterferenceThreshold = 0.01f;

        private static AutoEngagementHost _instance;

        private readonly Dictionary<Target, EngagementTarget> _engagements =
            new Dictionary<Target, EngagementTarget>();
        private readonly List<Target> _targets = new List<Target>();
        private readonly List<Target> _stale = new List<Target>();
        private readonly HashSet<Target> _present = new HashSet<Target>();
        private readonly HashSet<Target> _unregistered = new HashSet<Target>();
        private float _lastTick = float.NaN;
        private bool _silent;
        private AircraftScript _aircraft;

        private FlightSceneScript _scene;
        private TargetLifecycle _lifecycle;
        private TargetingSystem _radar;
        private EngagementController _controller;

        private Vector3 _ownPosition;
        private Vector3 _ownVelocity;

        // 威胁评分的归一化参考。第一次算出后整场冻结，避免弹药消耗过程中参考值跟着缩小。
        private const float DefaultDistanceRef = 20000f;
        private const float DefaultSpeedRef = 1000f;
        private float _distanceRef;
        private float _speedRef;

        internal static AutoEngagementHost Instance => _instance;

        internal bool IsRunning => _lifecycle != null && _radar != null;

        internal TargetingSystem Radar => _radar;

        // 游戏模拟时间。所有样本时刻与发射时序都以此为准，不用 Time.time。
        internal float PhysicsTime
        {
            get
            {
                FlightSceneNetworkScript network = _scene != null ? _scene.FlightSceneNetwork : null;
                return network != null && network.IsClientInitialized ? network.PhysicsTime : 0f;
            }
        }

        private void Awake() => _instance = this;

        private void Update()
        {
            FlightSceneScript scene = FlightSceneScript.Instance;
            if (scene == null || scene.TargetRegistry == null)
            {
                CloseScene();
                return;
            }

            if (!ReferenceEquals(scene, _scene) || _lifecycle == null || !_lifecycle.Matches(scene))
            {
                CloseScene();
                OpenScene(scene);
            }

            if (_lifecycle == null)
            {
                return;
            }

            AircraftScript aircraft = scene.LocalPlayer != null ? scene.LocalPlayer.Aircraft : null;
            TargetingSystem radar = aircraft != null ? aircraft.TargetingSystem : null;
            if (!ReferenceEquals(aircraft, _aircraft) || !ReferenceEquals(radar, _radar))
            {
                SuspendAll();
                _aircraft = aircraft;
                _radar = radar;
                _distanceRef = _speedRef = 0f;
            }

            if (!AutoEngagement.Active || aircraft == null || _radar == null)
            {
                if (_engagements.Count != 0 || _controller.AssignmentCount != 0 || !float.IsNaN(_lastTick))
                    SuspendAll();
                return;
            }

            bool silent = _radar.Mode == TargetingSystem.TargetingSystemMode.Off;
            if (silent && !_silent)
            {
                _targets.Clear();
                _present.Clear();
                RetainInFlightOnly();
                _controller.Reconcile();
            }
            _silent = silent;
            if (PauseManager.Paused || (!_radar.Active && !silent)) return;

            Tick();
        }

        private void OnDestroy()
        {
            if (ReferenceEquals(_instance, this))
            {
                _instance = null;
            }

            CloseScene();
        }

        private void OpenScene(FlightSceneScript scene)
        {
            _scene = scene;
            _lifecycle = new TargetLifecycle(scene, CanAdmit);
            _lifecycle.Removed += OnUnregistered;
            _aircraft = scene.LocalPlayer != null ? scene.LocalPlayer.Aircraft : null;
            _radar = _aircraft != null ? _aircraft.TargetingSystem : null;
            _controller = new EngagementController(this);
            // 新场景重新取参考值。
            _distanceRef = 0f;
            _speedRef = 0f;
        }

        private void OnUnregistered(Target target)
        {
            // 通知可能在处理本帧时到达，统一在下一次快照边界清理。
            if (target != null && _engagements.ContainsKey(target)) _unregistered.Add(target);
        }

        internal Dictionary<Target, EngagementTarget> Engagements => _engagements;

        internal Vector3 OwnPosition => _ownPosition;

        internal Vector3 OwnVelocity => _ownVelocity;

        private void CloseScene()
        {
            if (_lifecycle != null)
            {
                _lifecycle.Removed -= OnUnregistered;
                _lifecycle.Dispose();
                _lifecycle = null;
            }

            SuspendAll();
            _aircraft = null;
            _radar = null;
            _controller = null;
            _scene = null;
        }

        private void Tick()
        {
            float now = PhysicsTime;
            if (!EngagementMath.IsFinite(now) || now <= 0f || now <= _lastTick || _radar.Aircraft == null)
            {
                return;
            }

            _lastTick = now;
            SyncOwnMotion();
            _present.Clear();
            if (_silent)
            {
                RetainInFlightOnly();
                _targets.Clear();
                foreach (var target in _engagements.Keys) _targets.Add(target);
            }
            else
            {
                _lifecycle.ReadTargets(_targets);
                for (int i = 0; i < _targets.Count; i++) _present.Add(_targets[i]);
            }
            PruneTargets();
            StepTargets(now);
            if (_silent) _controller.Reconcile();
            else StepEngagements(now);
        }

        // 目标必须还有真实存在的实体才有位置可言。
        //
        // PlayerTarget 在"玩家已注册但载具尚未生成"时依然 IsDead=false，而它的 Position 走
        // FlightScenePlayer.FramePosition：Aircraft 为空时退到 Avatar，Avatar 也没有就返回
        // Vector3.zero。那是**浮动原点**，而浮动原点就跟着本机走，于是算出来的距离接近 0，
        // 任何射程都会通过校验——这就是 HHQ10A 会对着十几公里外目标开火的真正原因。
        internal static bool HasBody(Target target)
        {
            var playerTarget = target as PlayerTarget;
            if (playerTarget != null)
            {
                var player = playerTarget.Player;
                return player != null && player.Aircraft != null;
            }

            // 此处只接收场景登记表中的对象，复用登记表清理时的有效性判断。
            return target is EnemyWeaponMissileTarget missileTarget && WeaponTargetValidity.IsLiveMissile(missileTarget);
        }

        // 绝对坐标下的绝对海平面高度。能量判据与落水判据共用这一个基准。
        internal float SeaLevelAbsoluteY
        {
            get
            {
                GameWorld world = GameWorld.Instance;
                float? seaLevel = world != null ? world.FloatingOriginSeaLevel : null;
                if (!seaLevel.HasValue)
                {
                    return 0f;
                }

                return Utility.ConvertFloatingOriginToAbsolutePosition(new Vector3(0f, seaLevel.Value, 0f)).y;
            }
        }

        // 绝对坐标下的目标是否低于海平面 3 米以上。
        internal static bool IsSubmerged(Vector3 absolutePosition)
        {
            GameWorld world = GameWorld.Instance;
            float? seaLevel = world != null ? world.FloatingOriginSeaLevel : null;
            if (!seaLevel.HasValue)
            {
                return false;
            }

            float seaLevelAbsolute =
                Utility.ConvertFloatingOriginToAbsolutePosition(new Vector3(0f, seaLevel.Value, 0f)).y;
            return absolutePosition.y < seaLevelAbsolute - EngagementTarget.SubmergedMargin;
        }

        private void SyncOwnMotion()
        {
            AircraftScript aircraft = _radar != null ? _radar.Aircraft : null;
            if (aircraft == null)
            {
                return;
            }

            _ownPosition = Utility.ConvertFloatingOriginToAbsolutePosition(aircraft.Position);
            _ownVelocity = aircraft.Velocity;

            // 只算一次。参考值必须整场稳定：如果每帧按"仍在挂载的导弹"重算，
            // 打掉一枚远程弹就会让所有威胁分的量纲跟着变，同一目标前后不可比。
            if (_distanceRef <= 0f)
            {
                _distanceRef = ComputeDistanceRef();
            }

            if (_speedRef <= 0f)
            {
                _speedRef = ComputeSpeedRef();
            }
        }

        // 参考值取本机初始挂载里最大的射程与限速，只用于威胁分归一化，不参与射程判定。
        private float ComputeDistanceRef()
        {
            float best = MaxMountedModifier(false);
            return best > 0f ? best : DefaultDistanceRef;
        }

        private float ComputeSpeedRef()
        {
            float best = MaxMountedModifier(true);
            return best > 0f ? best : DefaultSpeedRef;
        }

        private float MaxMountedModifier(bool speed)
        {
            if (_radar == null || _radar.WeaponSystems == null)
            {
                return 0f;
            }

            float best = 0f;
            foreach (WeaponSystem group in _radar.WeaponSystems)
            {
                var missileGroup = group as MissileWeaponSystem;
                if (missileGroup == null)
                {
                    continue;
                }

                foreach (WeaponPart part in missileGroup.Weapons)
                {
                    var missile = part.Weapon as MissileScript;
                    if (missile == null || missile.Fired || missile.Modifier == null)
                    {
                        continue;
                    }

                    float value = speed ? missile.Modifier.MaxSpeed : missile.Modifier.MaxRange;
                    if (value > best)
                    {
                        best = value;
                    }
                }
            }

            return best;
        }

        private void PruneTargets()
        {
            _stale.Clear();
            foreach (KeyValuePair<Target, EngagementTarget> pair in _engagements)
            {
                if (_unregistered.Contains(pair.Key) || (!_silent && !_present.Contains(pair.Key)) ||
                    pair.Value == null || !pair.Value.IsAlive || OwnerChanged(pair.Value))
                {
                    _stale.Add(pair.Key);
                }
            }

            for (int i = 0; i < _stale.Count; i++)
            {
                _engagements.Remove(_stale[i]);
            }

            _stale.Clear();
            _unregistered.Clear();
        }

        private static bool OwnerChanged(EngagementTarget entry)
        {
            // 玩家对象有可能跨载具复用。仅在两次都取得网络身份时比较生成编号。
            var previous = entry.Identity;
            if (!(entry.Target is PlayerTarget) || !previous.HasOwner ||
                !TargetIdentity.TryBuild(entry.Target, out var current) || !current.HasOwner) return false;
            return previous.PlayerId != current.PlayerId || previous.SpawnId != current.SpawnId;
        }

        // OODA 的 Observe + Orient：只更新目标自身状态，不申请资源。
        private void StepTargets(float now)
        {
            for (int i = 0; i < _targets.Count; i++)
            {
                Target target = _targets[i];
                if (target == null)
                {
                    continue;
                }

                if (!_silent && !EngagementSettings.Allows(target, _radar))
                {
                    _engagements.Remove(target);
                    continue;
                }

                if (!HasBody(target))
                {
                    _engagements.Remove(target);
                    continue;
                }

                EngagementTarget engagement;
                if (!_engagements.TryGetValue(target, out engagement))
                {
                    if (_silent) continue;
                    TargetIdentity identity;
                    if (!TargetIdentity.TryBuild(target, out identity))
                    {
                        continue;
                    }

                    engagement = new EngagementTarget(target, identity);
                    _engagements.Add(target, engagement);
                }

                Vector3 position = Utility.ConvertFloatingOriginToAbsolutePosition(target.Position);
                engagement.Observe(position, target.Velocity, now, SpeedBoundOf(target));
                engagement.Evaluate(now, _ownPosition, _ownVelocity, ProtectionRadius,
                    _distanceRef, _speedRef, IsHostile(target), target is EnemyWeaponMissileTarget,
                    IsSubmerged(position));

                // 干扰弹在目标身上留下的是按签名的概率，原版没有"一段时间内不可发射"的概念，
                // 由交战系统按目标自建闸门。干扰持续期间每帧续期，衰减到阈值以下后 5 秒解除。
                if (IsInterfered(target))
                {
                    engagement.InterferenceUntil = now + InterferenceSeconds;
                }
            }
        }

        private static bool IsInterfered(Target target)
        {
            var player = target as PlayerTarget;
            if (player == null)
            {
                return false;
            }

            return player.GetBreakLockProbability(SignatureType.Radar) > InterferenceThreshold ||
                player.GetBreakLockProbability(SignatureType.Infrared) > InterferenceThreshold ||
                player.GetEvadeLockProbability(SignatureType.Radar) > InterferenceThreshold ||
                player.GetEvadeLockProbability(SignatureType.Infrared) > InterferenceThreshold;
        }

        // 分配、排队与发射。
        private void StepEngagements(float now)
        {
            if (_controller != null)
            {
                _controller.Step(now, Time.deltaTime);
            }
        }

        private bool IsHostile(Target target)
        {
            var scene = FlightSceneScript.Instance;
            var aggression = scene != null ? scene.TeamAggressionManager : null;
            return aggression != null &&
                ChartStanding.Read(scene, _radar.TeamId, target,
                    aggression.GetAggressionLevel(_radar.TeamId, target.TeamId)) == AggressionLevel.Hostile;
        }

        private static float SpeedBoundOf(Target target)
        {
            var missileTarget = target as EnemyWeaponMissileTarget;
            if (missileTarget != null)
            {
                var missile = missileTarget.Missile;
                if (missile != null && missile.Modifier != null && missile.Modifier.MaxSpeed > 0f)
                {
                    return Mathf.Max(missile.Modifier.MaxSpeed * MissileSpeedBoundFactor, 100f);
                }

                return 1200f;
            }

            return DefaultSpeedBound;
        }

        private bool CanAdmit(Target target) => !EngagementSettings.ProtectedPlayer(target, _radar) &&
            ChartStanding.Choice(_scene.LocalPlayer, target) != AggressionLevel.Friendly;

        private void RetainInFlightOnly()
        {
            _stale.Clear();
            foreach (var pair in _engagements)
                if (!CanAdmit(pair.Key) || !_controller.IsInFlight(pair.Value)) _stale.Add(pair.Key);
            for (int i = 0; i < _stale.Count; i++) _engagements.Remove(_stale[i]);
            _stale.Clear();
        }

        internal void SuspendAll()
        {
            _controller?.Reset();
            _lastTick = float.NaN;
            _silent = false;
            _targets.Clear();
            _stale.Clear();
            _present.Clear();
            _unregistered.Clear();
            _engagements.Clear();
        }

        internal EngagementTarget Find(Target target)
        {
            EngagementTarget engagement;
            return target != null && _engagements.TryGetValue(target, out engagement) && CanAdmit(target)
                ? engagement : null;
        }

        internal int Count => _engagements.Count;
    }
}
