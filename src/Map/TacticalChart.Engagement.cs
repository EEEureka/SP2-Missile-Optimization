using BepInEx.Configuration;
using SP2MissileOptimization.Engagement;
using UnityEngine;

namespace SP2MissileOptimization.Map
{
    internal sealed partial class TacticalChart
    {
        private EngagementPreferences _preferences;
        private bool _editingEngagement;

        private void BindEngagementPreferences(ConfigFile config)
        {
            _preferences = new EngagementPreferences(config);
        }

        // 地图右下角一行三格：手动交战 / 自动交战 / 交战设置。
        // 交战规则本身就是两个可直接点的选项，不再藏进展开面板。
        private static void RuleRects(Rect bounds, out Rect manual, out Rect auto, out Rect settings)
        {
            float unit = Mathf.Min(80f, (bounds.width - 15f) / 3f);
            const float gap = 3f;
            float right = bounds.xMax - 7f;
            float y = bounds.y + 2f;
            settings = new Rect(right - unit, y, unit, 21f);
            auto = new Rect(settings.x - gap - unit, y, unit, 21f);
            manual = new Rect(auto.x - gap - unit, y, unit, 21f);
        }

        private bool DrawEngagementControls(Rect bounds)
        {
            Rect manual, auto, settings;
            RuleRects(bounds, out manual, out auto, out settings);
            bool isAuto = EngagementSettings.IsAuto;

            if (Button(manual, Local("手动交战", "Manual"), !isAuto))
            {
                EngagementSettings.SetAutoMode(false);
            }

            if (Button(auto, Local("自动交战", "Auto"), isAuto))
            {
                EngagementSettings.SetAutoMode(true);
            }

            if (Button(settings, _editingEngagement ? Local("返回", "Back") : Local("交战设置", "Rules"),
                    _editingEngagement))
            {
                _editingEngagement = !_editingEngagement;
                // The toolbar will reserve the expanded height on the next GUI event.
                return _editingEngagement;
            }

            if (!_editingEngagement)
            {
                return false;
            }

            DrawEngagementPreferences(bounds, settings);
            return true;
        }

        private void DrawEngagementPreferences(Rect bounds, Rect anchor)
        {
            const float gap = 3f;
            float top = anchor.yMax + gap;
            float height = Mathf.Min(24f, (bounds.yMax - top - 2 * gap) * .5f);
            if (height <= 0) return;
            float width = Mathf.Min(148f, (bounds.width - 14f - gap) * .5f);
            float left = anchor.xMax - 2 * width - gap;
            float right = left + width + gap;
            float bottom = top + height + gap;
            if (left - bounds.x >= 150f)
                Text(new Rect(left - 146f, top, 142f, height * 2 + gap), Local("自动交战范围", "Auto engagement"), Muted, true);
            DrawPreference(new Rect(left, top, width, height), Local("敌对玩家", "Hostile players"), _preferences.HostilePlayers);
            DrawPreference(new Rect(right, top, width, height), Local("敌对导弹", "Hostile missiles"), _preferences.HostileMissiles);
            var neutralSlot = new Rect(left, bottom, width, height);
            string neutralLabel = Local("中立玩家", "Neutral players");
            if (EngagementSettings.NeutralPlayersAvailable)
                DrawPreference(neutralSlot, neutralLabel, _preferences.NeutralPlayers);
            else
                LabelAligned(neutralSlot, neutralLabel, new Color32(116, 121, 129, 255), TextAnchor.MiddleCenter);
            DrawPreference(new Rect(right, bottom, width, height), Local("中立导弹", "Neutral missiles"), _preferences.NeutralMissiles);
        }

        private void DrawPreference(Rect slot, string label, ConfigEntry<bool> setting)
        {
            if (Button(slot, label, setting.Value)) setting.Value = !setting.Value;
        }
    }
}
