using System.Collections.Generic;
using Assets.Scripts.Craft.Parts.Modifiers.Weapons;
using Assets.Scripts.Flight.Combat;
using BepInEx.Configuration;
using SP2MissileOptimization.Engagement;
using UnityEngine;

namespace SP2MissileOptimization.Map
{
    internal sealed partial class TacticalChart
    {
        private EngagementPreferences _preferences;
        private bool _editingEngagement;
        private bool _showWeaponRules;
        private int _airPage, _surfacePage;
        private readonly List<string> _airNames = new List<string>();
        private readonly List<string> _surfaceNames = new List<string>();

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
                _showWeaponRules = false;
                _airPage = _surfacePage = 0;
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
            float start = bounds.x + 7f;
            bool narrow = bounds.width < 640f;
            if (narrow)
            {
                var tab = new Rect(start, anchor.y, Mathf.Min(128f, bounds.width - 268f), anchor.height);
                if (Button(tab, _showWeaponRules ? Local("目标分类", "Targets") : Local("自动用弹", "Missiles"), false))
                    _showWeaponRules = !_showWeaponRules;
            }
            else
                Text(new Rect(start, anchor.y, left - start - gap, anchor.height),
                    Local("自动用弹（可多选）", "Auto missiles (multi-select)"), Ink, true);
            if (!narrow || _showWeaponRules)
            {
                CollectWeaponNames();
                float space = (narrow ? anchor.xMax : left - 10f) - start;
                DrawWeaponRow(new Rect(start, top, space, height), _airNames, false, ref _airPage);
                DrawWeaponRow(new Rect(start, bottom, space, height), _surfaceNames, true, ref _surfacePage);
                if (narrow) return;
            }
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

        private void CollectWeaponNames()
        {
            _airNames.Clear();
            _surfaceNames.Clear();
            foreach (var item in _groups)
            {
                var group = item.Group;
                if (group == null || string.IsNullOrEmpty(group.WeaponPartName)) continue;
                var roles = WeaponFunction.None;
                for (int i = 0; i < item.MountedCount; i++)
                {
                    var mount = _mounts[item.FirstMissile + i];
                    var missile = mount.Instance;
                    if (!mount.IsArmed || missile == null || missile.Modifier == null ||
                        missile.Modifier.Seeker == SeekerType.Laser) continue;
                    roles |= missile.Function & group.WeaponFunction;
                    if (roles == group.WeaponFunction) break;
                }
                string name = group.WeaponPartName;
                if ((roles & WeaponFunction.AirToAir) != 0 && !_airNames.Contains(name)) _airNames.Add(name);
                if ((roles & WeaponFunction.AirToSurface) != 0 && !_surfaceNames.Contains(name)) _surfaceNames.Add(name);
            }
        }

        private void DrawWeaponRow(Rect row, List<string> names, bool surface, ref int page)
        {
            const float gap = 3f, arrow = 24f, minWidth = 112f;
            string title = surface ? Local("对地", "Surf") : Local("对空", "Air");
            var label = new Rect(row.x, row.y, 83f, row.height);
            row.xMin = label.xMax + gap;
            if (names.Count == 0 || _radar == null || _radar.Aircraft == null)
            {
                Text(label, title, Muted);
                Text(row, Local("无可用导弹", "No eligible missiles"), Muted);
                return;
            }

            var selection = _preferences.WeaponsFor(_radar.Aircraft.Aircraft?.Name, surface);
            int selected = 0;
            foreach (string name in names) if (selection.Allows(name)) selected++;
            Text(label, title + " " + selected + "/" + names.Count, selected == 0 ? Muted : Ink);

            bool paged = names.Count * (minWidth + gap) > row.width + gap;
            if (paged) row.width -= 2f * (arrow + gap);
            int capacity = Mathf.Max(1, (int)((row.width + gap) / (minWidth + gap)));
            int pages = (names.Count + capacity - 1) / capacity;
            page = Mathf.Clamp(page, 0, pages - 1);
            if (paged)
            {
                if (Button(new Rect(row.xMax + gap, row.y, arrow, row.height), "<", false))
                    page = (page + pages - 1) % pages;
                if (Button(new Rect(row.xMax + arrow + 2f * gap, row.y, arrow, row.height), ">", false))
                    page = (page + 1) % pages;
            }
            float step = Mathf.Min(166f, (row.width + gap) / Mathf.Min(names.Count, capacity));
            for (int i = 0, index = page * capacity; i < capacity && index < names.Count; i++, index++)
            {
                string name = names[index];
                var button = new Rect(row.x + i * step, row.y, step - gap, row.height);
                if (Button(button, name, selection.Allows(name))) selection.Toggle(name, names);
            }
        }

        private void DrawPreference(Rect slot, string label, ConfigEntry<bool> setting)
        {
            if (Button(slot, label, setting.Value)) setting.Value = !setting.Value;
        }
    }
}
