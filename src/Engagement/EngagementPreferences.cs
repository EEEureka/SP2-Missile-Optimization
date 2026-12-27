using System;
using System.Collections.Generic;
using BepInEx.Configuration;

namespace SP2MissileOptimization.Engagement
{
    // The chart and the game share the same entries through ConfigFile.Bind.
    internal sealed class EngagementPreferences
    {
        private const string Section = "Engagement";
        private readonly ConfigFile _config;
        private string _craft;
        private WeaponSelection _air, _surface;
        internal readonly ConfigEntry<bool> HostilePlayers;
        internal readonly ConfigEntry<bool> HostileMissiles;
        internal readonly ConfigEntry<bool> NeutralPlayers;
        internal readonly ConfigEntry<bool> NeutralMissiles;

        internal EngagementPreferences(ConfigFile config)
        {
            _config = config;
            // Each old choice was the intersection of a row and a column. Bind uses
            // this fallback only when that particular new key has never been saved.
            bool hostile = config.Bind(Section, "Hostile", true, "Legacy affiliation used during migration.").Value;
            bool neutral = config.Bind(Section, "Neutral", false, "Legacy affiliation used during migration.").Value;
            bool players = config.Bind(Section, "Players", false, "Legacy contact type used during migration.").Value;
            bool missiles = config.Bind(Section, "Missiles", true, "Legacy contact type used during migration.").Value;
            HostilePlayers = config.Bind(Section, "HostilePlayers", hostile && players, "Include hostile players.");
            HostileMissiles = config.Bind(Section, "HostileMissiles", hostile && missiles, "Include hostile missiles.");
            NeutralPlayers = config.Bind(Section, "NeutralPlayers", neutral && players, "Include neutral players in single-player only.");
            NeutralMissiles = config.Bind(Section, "NeutralMissiles", neutral && missiles, "Include neutral missiles.");
        }

        internal WeaponSelection WeaponsFor(string craftName, bool surface)
        {
            craftName = craftName ?? "";
            if (_craft != craftName)
            {
                string key = Uri.EscapeDataString(craftName);
                _air = new WeaponSelection(_config.Bind(Section, "AutoAirWeapons." + key, "*",
                    "Automatic air engagements. * allows all compatible missiles. An empty list disables launches."));
                _surface = new WeaponSelection(_config.Bind(Section, "AutoSurfaceWeapons." + key, "*",
                    "Automatic surface engagements. * allows all compatible missiles. An empty list disables launches."));
                _craft = craftName;
            }
            return surface ? _surface : _air;
        }
    }

    internal sealed class WeaponSelection
    {
        private readonly ConfigEntry<string> _entry;
        private readonly HashSet<string> _selected = new HashSet<string>(StringComparer.Ordinal);
        private string _snapshot;

        internal WeaponSelection(ConfigEntry<string> entry) => _entry = entry;

        internal bool Allows(string name)
        {
            if (string.IsNullOrEmpty(name)) return false;
            string value = _entry.Value;
            if (value == "*") return true;
            if (value != _snapshot)
            {
                _selected.Clear();
                if (!string.IsNullOrEmpty(value))
                    foreach (string token in value.Split(','))
                        _selected.Add(Uri.UnescapeDataString(token));
                _snapshot = value;
            }
            return _selected.Contains(name);
        }

        internal void Toggle(string name, List<string> available)
        {
            bool enabled = Allows(name);
            // The first edit freezes this craft's list. New weapon types then require an explicit opt-in.
            if (_entry.Value == "*")
            {
                _selected.Clear();
                _selected.UnionWith(available);
            }
            if (enabled) _selected.Remove(name);
            else _selected.Add(name);
            var escaped = new List<string>(_selected.Count);
            foreach (string item in _selected)
                escaped.Add(Uri.EscapeDataString(item).Replace("*", "%2A"));
            escaped.Sort(StringComparer.Ordinal);
            _entry.Value = string.Join(",", escaped);
            _snapshot = _entry.Value;
        }
    }
}
