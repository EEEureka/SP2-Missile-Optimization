using System.Collections.Generic;
using System.Linq;
using Assets.Scripts.Settings;
using Assets.Scripts.UI.Settings;
using BepInEx.Configuration;
using HarmonyLib;
using Jundroo.Common.Settings;

namespace SP2MissileOptimization
{
    [HarmonyPatch(typeof(SettingsDialogScript), "BuildCategories")]
    internal sealed class UpdateSettings : SettingsCategory
    {
        internal static UpdateSettings Instance;
        private readonly ConfigEntry<bool> _enabled;
        internal readonly ConfigEntry<string> LastRead;
        internal bool NoticesEnabled => _enabled.Value;
        private BoolSetting ShowNotices { get; set; }

        internal UpdateSettings(ConfigFile config) : base("Plugin Updates")
        {
            Expanded = true;
            _enabled = config.Bind("Updates", "ShowPluginUpdates", true, "Show new versions of Missile Optimization in the main menu news.");
            LastRead = config.Bind("Updates", "LastReadRelease", "", "Most recent plugin release viewed through the main menu news button.");
        }

        protected override void InitializeSettings()
        {
            ShowNotices = CreateBool("Plugin Update Notices", "showPluginUpdates")
                .SetDefault(NoticesEnabled).SetDescription(_enabled.Description.Description);
        }

        public override void RaiseSettingsChangedEvent()
        {
            _enabled.Value = ShowNotices.Value;
            HasUnsavedChanges = false;
            if (PluginNewsPanel.Current != null) PluginNewsPanel.Current.SyncSetting();
        }

        private static void Prefix(List<SettingsCategory> categories)
        {
            if (Instance == null || categories.Contains(Instance) || !categories.Any(x => x is GeneralSettings)) return;
            Instance.Initialize();
            categories.Add(Instance);
        }
    }
}
