using System.Collections.Generic;
using System.Linq;
using Assets.Scripts.Settings;
using Assets.Scripts.UI.Settings;
using BepInEx.Configuration;
using HarmonyLib;
using Jundroo.Common.Settings;

namespace SP2MissileSmoke
{
    internal sealed class MissileVisualSettings : SettingsCategory
    {
        private const string Section = "MissileSmoke";
        private readonly ConfigFile _config;
        private readonly ConfigEntry<bool> _customFlame;
        private readonly ConfigEntry<float> _turbulence, _firstStage, _secondStage, _lifetime;

        internal static MissileVisualSettings Instance { get; private set; }
        internal bool CustomFlame => _customFlame.Value;
        internal float Turbulence => Read(_turbulence);
        internal SmokeAppearance Appearance => new SmokeAppearance(Read(_firstStage), Read(_secondStage), Read(_lifetime));

        private BoolSetting FlameToggle { get; set; }
        private NumericSetting<float> TurbulenceSlider { get; set; }
        private NumericSetting<float> FirstStageSlider { get; set; }
        private NumericSetting<float> SecondStageSlider { get; set; }
        private NumericSetting<float> LifetimeSlider { get; set; }

        private MissileVisualSettings(ConfigFile config) : base("导弹优化补丁")
        {
            _config = config;
            _customFlame = config.Bind(Section, "UseMachDiamondFlame", true,
                "开启使用马赫环尾焰，关闭使用游戏原版尾焰。");
            _turbulence = Bind("Turbulence", MissileSmokePreset.Turbulence, 0f, 40f, "烟团的附加乱流风速，单位为米/秒。");
            _firstStage = Bind("FirstStageScale", MissileSmokePreset.FirstStageScale, 1f, 32f,
                "第一阶段结束时的烟团宽度，以喷口处烟团宽度的倍数表示。");
            _secondStage = Bind("ExpansionRate", MissileSmokePreset.ExpansionRate, 0f, 40f,
                "第二阶段的基准扩散速度，单位为倍起始宽度/秒。");
            _lifetime = Bind("LifetimeSeconds", MissileSmokePreset.LifetimeSeconds, 1f, 60f, "烟团的最长寿命，单位为秒。");
            Expanded = true;
        }

        internal static void BindConfig(ConfigFile config) => Instance = new MissileVisualSettings(config);

        internal static void Shutdown() => Instance = null;

        protected override void InitializeSettings()
        {
            FlameToggle = CreateBool("新版马赫环尾焰", "useMachDiamondFlame")
                .SetDefault(CustomFlame).SetDisplayOrder(0).SetDescription(_customFlame.Description.Description);
            TurbulenceSlider = Slider("烟迹乱流风速", _turbulence, 0.01f, " 米/秒", 1);
            FirstStageSlider = Slider("一阶段扩散倍率", _firstStage, 0.25f, "×", 2);
            SecondStageSlider = Slider("二阶段扩散速度", _secondStage, 0.25f, "×/秒", 3);
            LifetimeSlider = Slider("烟雾寿命", _lifetime, 0.5f, " 秒", 4);
        }

        public override void RaiseSettingsChangedEvent()
        {
            bool saveOnChange = _config.SaveOnConfigSet;
            _config.SaveOnConfigSet = false;
            try
            {
                _customFlame.Value = FlameToggle.Value;
                _turbulence.Value = TurbulenceSlider.Value;
                _firstStage.Value = FirstStageSlider.Value;
                _secondStage.Value = SecondStageSlider.Value;
                _lifetime.Value = LifetimeSlider.Value;
                _config.Save();
                HasUnsavedChanges = false;
            }
            finally { _config.SaveOnConfigSet = saveOnChange; }
        }

        private ConfigEntry<float> Bind(string key, float defaultValue, float min, float max, string description) =>
            _config.Bind(Section, key, defaultValue, new ConfigDescription(description, new AcceptableValueRange<float>(min, max)));

        private NumericSetting<float> Slider(string label, ConfigEntry<float> entry, float step, string unit, int order)
        {
            var range = (AcceptableValueRange<float>)entry.Description.AcceptableValues;
            return CreateNumeric(label, range.MinValue, range.MaxValue, step, entry.Definition.Key)
                .SetDefault(Read(entry)).SetDescription(entry.Description.Description)
                .SetDisplayFormatter(value => $"{value:0.##}{unit}").SetDisplayOrder(order);
        }

        private static float Read(ConfigEntry<float> entry) => float.IsNaN(entry.Value) ? (float)entry.DefaultValue : entry.Value;
    }

    [HarmonyPatch(typeof(SettingsDialogScript), "BuildCategories")]
    internal static class MissileVisualSettingsPatch
    {
        private static void Prefix(List<SettingsCategory> categories)
        {
            var visuals = MissileVisualSettings.Instance;
            if (visuals == null || categories.Contains(visuals) || !categories.Any(category => category is GeneralSettings))
                return;

            visuals.Initialize();
            categories.Add(visuals);
        }
    }
}
