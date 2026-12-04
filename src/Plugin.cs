using System;
using System.IO;
using System.Linq;
using Assets.Scripts.Craft.Parts.Modifiers.Weapons;
using Assets.Scripts.Flight;
using BepInEx;
using BepInEx.Configuration;
using HarmonyLib;
using SP2MissileSmoke;
using UnityEngine;

namespace SP2MissileOptimization
{
    [BepInPlugin(PluginGuid, PluginName, PluginVersion)]
    [BepInDependency(LegacyGameplay, BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency(LegacySmoke, BepInDependency.DependencyFlags.SoftDependency)]
    public sealed class Plugin : BaseUnityPlugin
    {
        public const string PluginGuid = "local.sp2.missileoptimization";
        public const string PluginName = "导弹优化补丁";
        public const string PluginVersion = "1.3.0";
        private const string LegacyGameplay = "local.sp2.gameplaytweaks";
        private const string LegacySmoke = "local.sp2.missilesmoke";

        internal static ConfigEntry<MissileGuidanceMode> MissileGuidance { get; private set; }

        private Harmony _harmony;
        private ConfigEntry<KeyboardShortcut> _guidanceShortcut;
        private WeaponRadarTargetLifecycle _radarTargets;
        private MachDiamondMenu _machDiamondMenu;
        private bool _smokeInstalled;

        private void Awake()
        {
            _harmony = new Harmony(PluginGuid);
            try
            {
                InstallGuidance();
                InstallRadarTargets();
                InstallSmoke();
            }
            catch
            {
                OnDestroy();
                throw;
            }
            Logger.LogInfo($"{PluginName} {PluginVersion} 已加载，游戏版本 {Assets.Scripts.Game.Version}，已挂接 {_harmony.GetPatchedMethods().Count()} 个方法。");
        }

        private void InstallGuidance()
        {
            if (HasPatch(LegacyGameplay, "SP2GameplayTweaks.MissileGuidancePatch", "SP2GameplayTweaks.MissileProximityPatch"))
            {
                Logger.LogWarning("旧版通用插件仍在提供导弹制导补丁。更新通用插件后即可由本插件管理制导方式。");
                return;
            }

            MissileGuidance = Config.Bind("Weapons", "MissileGuidance", ReadLegacyGuidance(),
                "Native 使用游戏原生制导。ProportionalNavigation 使用比例导引。即时作用于本机模拟的有制导导弹。");
            _guidanceShortcut = Config.Bind("Input", "ToggleGuidance", new KeyboardShortcut(KeyCode.F10),
                "在飞行场景中切换导弹制导方式。");
            _harmony.CreateClassProcessor(typeof(MissileGuidancePatch)).Patch();
            _harmony.CreateClassProcessor(typeof(MissileProximityPatch)).Patch();
            _harmony.CreateClassProcessor(typeof(MissileInterceptExplosion)).Patch();
        }

        private void InstallRadarTargets()
        {
            if (HasPatch(LegacyGameplay, "SP2GameplayTweaks.WeaponRadarTargetFirePatch", "SP2GameplayTweaks.ExplosiveWeaponBaseOnUpdatePatch"))
            {
                Logger.LogWarning("旧版通用插件仍在登记离架武器。更新通用插件后即可由本插件登记。");
                return;
            }

            _harmony.CreateClassProcessor(typeof(WeaponRadarTargetFirePatch)).Patch();
            _harmony.CreateClassProcessor(typeof(ExplosiveWeaponBaseOnUpdatePatch)).Patch();
            _radarTargets = gameObject.AddComponent<WeaponRadarTargetLifecycle>();
        }

        private void InstallSmoke()
        {
            if (HasPatch(LegacySmoke, "SP2MissileSmoke.MissileSmokePatch") ||
                HasPatch(LegacyGameplay, "SP2GameplayTweaks.MissileSmokePatch"))
            {
                Logger.LogWarning("旧尾烟补丁已加载。移除独立尾烟插件或更新旧版通用插件后，即可使用本插件的尾烟。");
                return;
            }

            if (AccessTools.DeclaredMethod(typeof(MissileScript), "StartEngineEffectsLocal") == null ||
                AccessTools.DeclaredMethod(typeof(MissileScript), "StopEngineEffectsLocal") == null)
            {
                Logger.LogWarning("当前游戏版本缺少导弹尾烟挂接方法。");
                return;
            }

            _harmony.CreateClassProcessor(typeof(MissileSmokeThrust)).Patch();
            _harmony.CreateClassProcessor(typeof(MissileSmokePatch)).Patch();
            MissileVisualSettings.BindConfig(Config);
            _smokeInstalled = true;
            _harmony.CreateClassProcessor(typeof(MissileVisualSettingsPatch)).Patch();
            MachDiamondSettings.BindConfig(Config);
            _harmony.CreateClassProcessor(typeof(MachDiamondMenuInputPatch)).Patch();
            _machDiamondMenu = gameObject.AddComponent<MachDiamondMenu>();
            _machDiamondMenu.Initialize(MachDiamondSettings.Instance);
            MissileSmokeLayer.Install(_harmony, Logger);
        }

        private MissileGuidanceMode ReadLegacyGuidance()
        {
            string path = Path.Combine(Paths.ConfigPath, LegacyGameplay + ".cfg");
            if (!File.Exists(path)) return MissileGuidanceMode.Native;

            try
            {
                var legacy = new ConfigFile(path, false) { SaveOnConfigSet = false };
                var mode = legacy.Bind("Weapons", "MissileGuidance", MissileGuidanceMode.Native).Value;
                return Enum.IsDefined(typeof(MissileGuidanceMode), mode) ? mode : MissileGuidanceMode.Native;
            }
            catch (Exception ex) when (ex is IOException || ex is UnauthorizedAccessException)
            {
                Logger.LogWarning($"读取旧制导设置失败，使用游戏原生制导作为默认值。{ex.Message}");
                return MissileGuidanceMode.Native;
            }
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

        private void Update()
        {
            var ui = FlightSceneScript.Instance?.FlightUI;
            if (ui == null || _guidanceShortcut == null || !_guidanceShortcut.Value.IsDown()) return;

            bool proportional = MissileGuidance.Value != MissileGuidanceMode.ProportionalNavigation;
            MissileGuidance.Value = proportional ? MissileGuidanceMode.ProportionalNavigation : MissileGuidanceMode.Native;
            ui.ShowMessage(proportional ? "导弹制导方式已切换为比例导引" : "导弹制导方式已切换为游戏原生", 3f);
        }

        private void OnDestroy()
        {
            _guidanceShortcut = null;
            _harmony?.UnpatchSelf();
            _harmony = null;
            MissileGuidance = null;
            if (_radarTargets != null)
            {
                Destroy(_radarTargets);
                _radarTargets = null;
            }
            if (_smokeInstalled)
            {
                _smokeInstalled = false;
                if (_machDiamondMenu != null)
                {
                    _machDiamondMenu.Close();
                    Destroy(_machDiamondMenu);
                    _machDiamondMenu = null;
                }
                MachDiamondSettings.Shutdown();
                MissileVisualSettings.Shutdown();
                MissileSmokeLayer.Shutdown();
                MissileSmokeTrail.Shutdown();
            }
        }
    }
}
