using System.Collections.Generic;
using System.Linq;
using Assets.Scripts.Settings;
using Assets.Scripts.UI.Settings;
using BepInEx.Configuration;
using HarmonyLib;
using Jundroo.Common.Settings;
using SP2MissileOptimization;

namespace SP2MissileSmoke
{
    internal sealed class MissileVisualSettings : SettingsCategory
    {
        private const string Section = "MissileSmoke";
        private readonly ConfigFile _config;
        private readonly ConfigEntry<bool> _customFlame;
        private readonly ConfigEntry<float> _turbulence, _firstStage, _secondStage, _lifetime, _lodPercent;

        internal static MissileVisualSettings Instance { get; private set; }
        internal bool CustomFlame => _customFlame.Value;
        internal float Turbulence => Read(_turbulence);
        internal float LodThreshold => Read(_lodPercent) * 0.01f;
        internal SmokeAppearance Appearance => new SmokeAppearance(Read(_firstStage), Read(_secondStage), Read(_lifetime));

        private BoolSetting FlameToggle { get; set; }
        private NumericSetting<float> TurbulenceSlider { get; set; }
        private NumericSetting<float> FirstStageSlider { get; set; }
        private NumericSetting<float> SecondStageSlider { get; set; }
        private NumericSetting<float> LifetimeSlider { get; set; }
        private NumericSetting<float> LodSlider { get; set; }

        private MissileVisualSettings(ConfigFile config) : base(Plugin.PluginName)
        {
            _config = config;
            _customFlame = config.Bind(Section, "UseMachDiamondFlame", true,
                "Use the Mach diamond exhaust flame. Turn off to use the game's default flame.");
            _turbulence = Bind("Turbulence", MissileSmokePreset.Turbulence, 0f, 40f, "Additional turbulence speed for smoke puffs, in meters per second.");
            _firstStage = Bind("FirstStageScale", MissileSmokePreset.FirstStageScale, 1f, 32f,
                "Each unit sets two initial puff widths at the end of stage 1.");
            _secondStage = Bind("ExpansionRate", MissileSmokePreset.ExpansionRate, 0f, 40f,
                "Each unit adds two initial puff widths per second to the base growth rate in stage 2.");
            _lifetime = Bind("LifetimeSeconds", MissileSmokePreset.LifetimeSeconds, 1f, 60f, "Maximum lifetime of a smoke puff, in seconds.");
            _lodPercent = Bind("LodViewportPercent", SmokePuffLayout.DefaultLodPercent, 0.05f, 5f,
                "Smoke puff diameter as a percentage of viewport height at the transition to soft distant smoke.");
            Expanded = true;
        }

        internal static void BindConfig(ConfigFile config) => Instance = new MissileVisualSettings(config);

        internal static void Shutdown() => Instance = null;

        protected override void InitializeSettings()
        {
            FlameToggle = CreateBool("Mach Diamond Flame", "useMachDiamondFlame")
                .SetDefault(CustomFlame).SetDisplayOrder(0).SetDescription(_customFlame.Description.Description);
            TurbulenceSlider = Slider("Smoke Turbulence", _turbulence, 0.01f, " m/s", 1);
            FirstStageSlider = Slider("Stage 1 Scale", _firstStage, 0.25f, "×", 2);
            SecondStageSlider = Slider("Stage 2 Growth Rate", _secondStage, 0.25f, "×/s", 3);
            LifetimeSlider = Slider("Smoke Lifetime", _lifetime, 0.5f, " s", 4);
            LodSlider = Slider("Smoke LOD Threshold", _lodPercent, 0.05f, "%", 5);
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
                _lodPercent.Value = LodSlider.Value;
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
