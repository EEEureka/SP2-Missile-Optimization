using BepInEx.Configuration;

namespace SP2MissileOptimization.Engagement
{
    // The chart and the game share the same entries through ConfigFile.Bind.
    internal sealed class EngagementPreferences
    {
        private const string Section = "Engagement";
        internal readonly ConfigEntry<bool> HostilePlayers;
        internal readonly ConfigEntry<bool> HostileMissiles;
        internal readonly ConfigEntry<bool> NeutralPlayers;
        internal readonly ConfigEntry<bool> NeutralMissiles;

        internal EngagementPreferences(ConfigFile config)
        {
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
    }
}
