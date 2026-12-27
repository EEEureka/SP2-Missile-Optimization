using System;
using System.Linq;
using Assets.Scripts.Craft.Parts.Modifiers.Weapons;
using Assets.Scripts.Multiplayer;
using BepInEx;
using HarmonyLib;
using SP2MissileSmoke;
using UnityEngine;

[assembly: System.Reflection.AssemblyInformationalVersion(SP2MissileOptimization.Plugin.ReleaseVersion)]

namespace SP2MissileOptimization
{
    [BepInPlugin(PluginGuid, PluginName, PluginVersion)]
    [BepInDependency(LegacyGameplay, BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency(LegacySmoke, BepInDependency.DependencyFlags.SoftDependency)]
    public sealed class Plugin : BaseUnityPlugin
    {
        public const string PluginGuid = "local.sp2.missileoptimization";
        public const string PluginName = "Missile Optimization";
        internal const string DevelopmentBaseVersion = "1.5.0";
        public const string PluginVersion = BuildRelease.CoreVersion;
        internal const string ReleaseVersion = BuildRelease.Label;
        private const string LegacyGameplay = "local.sp2.gameplaytweaks";
        private const string LegacySmoke = "local.sp2.missilesmoke";

        internal static bool GuidanceInstalled { get; private set; }

        private Harmony _harmony;
        private Harmony _newsHarmony;
        private Map.ChartWindow _chartWindow;
        private Water.MissileSplashHost _splash;
        private WeaponRadarTargetLifecycle _radarTargets;
        private MissileRelayHost _missileRelay;
        private bool _smokeInstalled;

        private void Awake()
        {
            _harmony = new Harmony(PluginGuid);
            try
            {
                InstallGuidance();
                InstallRadarTargets();
                InstallFiredMissileDamage();
                _harmony.CreateClassProcessor(typeof(DetachedWeaponBulletDamagePatch)).Patch();
                InstallSmoke();
            }
            catch
            {
                OnDestroy();
                throw;
            }
            _newsHarmony = PluginNewsPatches.Install(Config);
#if SP2_SMOKE_MONITOR
            if (_smokeInstalled) TryInstall(() => gameObject.AddComponent<SmokeMonitor>());
#endif
            TryInstall(() => _harmony.CreateClassProcessor(typeof(Hud.MissileHudPatch)).Patch());
            TryInstall(() => _harmony.CreateClassProcessor(typeof(Map.ChartInsetBinding)).Patch());
            TryInstall(() =>
            {
                _harmony.CreateClassProcessor(typeof(Map.ChartCameraHooks)).Patch();
                _harmony.CreateClassProcessor(typeof(Map.ChartPointerHooks)).Patch();
                _harmony.CreateClassProcessor(typeof(Map.ChartWeaponSelectionPatch)).Patch();
                _chartWindow = gameObject.AddComponent<Map.ChartWindow>();
                _chartWindow.Initialize(Config);
            });
            TryInstall(() => _splash = Water.MissileSplashHost.Install(gameObject, _harmony));
            TryInstall(() => _harmony.CreateClassProcessor(typeof(Engagement.PlayerReputationPatch)).Patch());
            TryInstall(() => _harmony.CreateClassProcessor(typeof(Engagement.HitReputationPatch)).Patch());
            TryInstall(() => _harmony.CreateClassProcessor(typeof(Map.ChartStandingPatch)).Patch());
            TryInstall(InstallEngagement);
            TryInstall(() =>
            {
                _harmony.CreateClassProcessor(typeof(Engagement.LocalAiEventDelivery)).Patch();
                Engagement.LocalAiEventDelivery.Enabled = true;
            });
        }

        private static void TryInstall(Action install)
        {
            try { install(); }
            catch (Exception)
            {
                // An unavailable optional feature must not prevent other modules from starting.
            }
        }

        // 自动交战的补丁与宿主。全部挂在同一个 Harmony 实例上，OnDestroy 时随 UnpatchSelf 一并撤销。
        // 这些补丁内部都以 AutoEngagement.Active 门控，关闭时逐字退回原版行为。
        private void InstallEngagement()
        {
            Engagement.EngagementSettings.Bind(Config);
            Engagement.EngagementSettings.SyncEnabled();
            // 目标选择、武器通道与发射都走自动交战自己的状态，不需要改原版的锁定、
            // CanFire 或 ProcessTarget。玩家声望规则在手动和自动模式下都生效。
            _harmony.CreateClassProcessor(typeof(Engagement.AutoEngagementMaintainLockPatch)).Patch();
            gameObject.AddComponent<Engagement.AutoEngagementHost>();
        }

        private void InstallGuidance()
        {
            if (HasPatch(LegacyGameplay, "SP2GameplayTweaks.MissileGuidancePatch", "SP2GameplayTweaks.MissileProximityPatch"))
            {
                return;
            }

            _harmony.CreateClassProcessor(typeof(MissileGuidancePatch)).Patch();
            _harmony.CreateClassProcessor(typeof(MissileProximityPatch)).Patch();
            _harmony.CreateClassProcessor(typeof(MissileInterceptExplosion)).Patch();
            GuidanceInstalled = true;
        }

        private void InstallRadarTargets()
        {
            _harmony.CreateClassProcessor(typeof(MissileTargetLockPatch)).Patch();
            if (HasPatch(LegacyGameplay, "SP2GameplayTweaks.WeaponRadarTargetFirePatch", "SP2GameplayTweaks.ExplosiveWeaponBaseOnUpdatePatch"))
            {
                return;
            }

            _harmony.CreateClassProcessor(typeof(WeaponRadarTargetFirePatch)).Patch();
            _harmony.CreateClassProcessor(typeof(ExplosiveWeaponBaseOnUpdatePatch)).Patch();
            _radarTargets = gameObject.AddComponent<WeaponRadarTargetLifecycle>();
        }

        private void InstallFiredMissileDamage()
        {
            bool ownsBlast = !HasPatch(LegacyGameplay, "SP2GameplayTweaks.FiredMissileExplosionDamagePatch");
            if (ownsBlast)
                _harmony.CreateClassProcessor(typeof(FiredMissileExplosionDamagePatch)).Patch();
            if (!HasPatch(LegacyGameplay, "SP2GameplayTweaks.FiredMissileExplosiveForcePatch"))
                _harmony.CreateClassProcessor(typeof(FiredMissileExplosiveForcePatch)).Patch();
            if (ownsBlast && _radarTargets != null)
            {
                if (Enum.IsDefined(typeof(FlightSceneClientRpcType), MissileRelayHost.RelayType) ||
                    MissileRelayHooks.BlastHook.TargetMethod() == null)
                {
                    return;
                }
                _harmony.CreateClassProcessor(typeof(MissileRelayHooks)).Patch();
                _harmony.CreateClassProcessor(typeof(MissileRelayHooks.BlastHook)).Patch();
                _missileRelay = gameObject.AddComponent<MissileRelayHost>();
            }
        }

        private void Start()
        {
            if (_smokeInstalled && SystemInfo.graphicsDeviceType != UnityEngine.Rendering.GraphicsDeviceType.Null)
                SmokePuffMesh.PrewarmAtlas();
        }

        private void InstallSmoke()
        {
            if (HasPatch(LegacySmoke, "SP2MissileSmoke.MissileSmokePatch") ||
                HasPatch(LegacyGameplay, "SP2GameplayTweaks.MissileSmokePatch"))
            {
                return;
            }

            if (AccessTools.DeclaredMethod(typeof(MissileScript), "StartEngineEffectsLocal") == null ||
                AccessTools.DeclaredMethod(typeof(MissileScript), "StopEngineEffectsLocal") == null)
            {
                return;
            }

            _harmony.CreateClassProcessor(typeof(MissileSmokeThrust)).Patch();
            _harmony.CreateClassProcessor(typeof(MissileSmokePatch)).Patch();
            MissileVisualSettings.BindConfig(Config);
            _smokeInstalled = true;
            _harmony.CreateClassProcessor(typeof(MissileVisualSettingsPatch)).Patch();
            TryInstall(() => _harmony.CreateClassProcessor(typeof(SmokeTrailDropdownPatch)).Patch());
            MissileSmokeLayer.Install(_harmony);
        }

        private static bool HasPatch(string owner, params string[] patchTypes)
        {
            foreach (var method in Harmony.GetAllPatchedMethods())
            {
                var patches = Harmony.GetPatchInfo(method);
                if (patches == null || !patches.Owners.Contains(owner)) continue;
                if (patches.Prefixes.Concat(patches.Postfixes).Concat(patches.Transpilers)
                    .Any(patch => patch.owner == owner && patchTypes.Contains(patch.PatchMethod.DeclaringType?.FullName)))
                    return true;
            }
            return false;
        }

        private void OnDestroy()
        {
#if SP2_SMOKE_MONITOR
            SmokeMonitor.Shutdown();
#endif
            if (_chartWindow != null) { _chartWindow.enabled = false; Destroy(_chartWindow); _chartWindow = null; }
            if (_splash != null) { _splash.enabled = false; Destroy(_splash); _splash = null; }
            if (_newsHarmony != null) PluginNewsPatches.Shutdown(_newsHarmony);
            Engagement.LocalAiEventDelivery.Enabled = false;
            Map.ChartStanding.Clear(Assets.Scripts.Flight.FlightSceneScript.Instance?.LocalPlayer);
            GuidanceInstalled = false;
            _harmony?.UnpatchSelf();
            _harmony = null;
            Hud.MissileHudPatch.Shutdown();
            if (_missileRelay != null)
            {
                Destroy(_missileRelay);
                _missileRelay = null;
            }
            if (_radarTargets != null)
            {
                Destroy(_radarTargets);
                _radarTargets = null;
            }
            if (_smokeInstalled)
            {
                _smokeInstalled = false;
                MissileVisualSettings.Shutdown();
                MissileSmokeLayer.Shutdown();
                MissileSmokeTrail.Shutdown();
            }
        }
    }
}
