using System;
using System.Linq;
using Assets.Scripts.UI;
using Assets.Scripts.UI.Settings;
using HarmonyLib;
using Jundroo.Common.Settings;
using Jundroo.Juicy.Widgets;

namespace SP2MissileSmoke
{
    // SettingsDialog normally cycles enum values. Keep its row, tooltip and Apply/Discard
    // handling, but let the player see all three trails in the game's dropdown.
    [HarmonyPatch(typeof(SettingsDialogScript), "CreateSettingsWidget")]
    internal static class SmokeTrailDropdownPatch
    {
        private static void Postfix(SettingsDialogScript __instance, Setting setting, object __result)
        {
            if (!(setting is EnumSetting<SmokeTrailStyle> trail) || __result == null) return;
            Widget control = null;
            try
            {
                var row = AccessTools.Property(__result.GetType(), "Widget")?.GetValue(__result) as Widget;
                var slot = row?.FindWidget("setting");
                var spinner = slot?.Widgets.FirstOrDefault();
                if (spinner == null || slot.Stylesheet.GetTemplate("control-dropdown") == null) return;

                var changed = AccessTools.MethodDelegate<Action<SettingsDialogScript, Setting>>(
                    AccessTools.Method(typeof(SettingsDialogScript), "OnSettingChanged", new[] { typeof(Setting) }));
                control = slot.Context.CreateWidgetFromTemplate("control-dropdown", slot);
                control.FindWidget<TextWidget>("label-text").Text = trail.DisplayName;
                var dropdown = control.GetComponentInChildren<DropdownScript>(true);
                dropdown.SetOptions(trail.AvailableValues.Select(value =>
                    new DropdownOption(value.ToString(), MissileVisualSettings.TrailName(value))));
                dropdown.SelectedId = trail.Value.ToString();
                dropdown.ValueChanged += (_, option) =>
                {
                    if (option == null || option.Id == trail.Value.ToString()) return;
                    trail.SetStringValue(option.Id);
                    changed(__instance, trail);
                };
                spinner.Visible = false;
                spinner.Destroy();
            }
            catch (Exception)
            {
                // Leave the stock selector usable if a later game build changes the template.
                if (control != null) control.Destroy();
            }
        }
    }
}
