using Assets.Scripts.Flight;
using Assets.Scripts.Flight.UI;
using Assets.Scripts.Flight.Combat;
using Assets.Scripts.Flight.Combat.Teams;
using Assets.Scripts.Flight.WorldObjects.Combat.Targets;
using Assets.Scripts.Multiplayer;
using BepInEx.Configuration;
using SP2MissileOptimization.Map;

namespace SP2MissileOptimization.Engagement
{
    internal static class EngagementSettings
    {
        private const string Section = "Engagement";

        internal const string AutoModeKey = "AutoMode";

        private static EngagementPreferences _preferences;
        internal static EngagementPreferences Preferences => _preferences;
        internal static ConfigEntry<bool> AutoMode { get; private set; }

        internal static void Bind(ConfigFile config)
        {
            if (config == null)
            {
                return;
            }

            _preferences = new EngagementPreferences(config);
            AutoMode = config.Bind(Section, AutoModeKey, false,
                "Automatic engagement. Initial value is manual; the tactical map switch owns this setting.");
        }

        internal static void SyncEnabled()
        {
            AutoEngagement.Enabled = AutoMode != null && AutoMode.Value;
        }

        internal static void SetAutoMode(bool value)
        {
            if (AutoMode != null)
            {
                AutoMode.Value = value;
            }

            SyncEnabled();
        }

        internal static bool IsAuto => AutoMode != null && AutoMode.Value;

        // Keep the stored preference for solo play. The lobby can change before
        // FlightUI refreshes, including when the host is alone in a Steam room.
        internal static bool NeutralPlayersAvailable
        {
            get
            {
                var scene = FlightSceneScript.Instance;
                if (scene == null || scene.FlightUI == null ||
                    scene.FlightUI.MultiplayerState != FlightUIScript.MultiplayerStateType.SinglePlayer) return false;
                var network = Assets.Scripts.Game.Instance?.NetworkGameManager;
                return network == null || (network.SteamLobbyManager?.IsInLobby != true &&
                    network.LocalPlayer == null && network.RemotePlayers.Count == 0);
            }
        }

        internal static bool ProtectedPlayer(Target target, TargetingSystem own)
        {
            if (!(target is PlayerTarget) || NeutralPlayersAvailable) return false;
            var scene = FlightSceneScript.Instance;
            var teams = scene?.TeamAggressionManager;
            // A local classification may protect a player, never override room protection.
            if (own == null || teams == null) return true;
            var native = teams.GetAggressionLevel(own.TeamId, target.TeamId);
            return native != AggressionLevel.Hostile ||
                ChartStanding.Read(scene, own.TeamId, target, native) != AggressionLevel.Hostile;
        }

        internal static bool Allows(Target target, TargetingSystem own)
        {
            if (target == null || target.IsDead || own == null || own.Aircraft == null)
            {
                return false;
            }

            bool player = target is PlayerTarget;
            if (_preferences == null || (!player && !(target is EnemyWeaponMissileTarget)))
            {
                return false;
            }

            var scene = FlightSceneScript.Instance;
            var aggression = scene != null ? scene.TeamAggressionManager : null;
            if (aggression == null)
            {
                return false;
            }

            var native = aggression.GetAggressionLevel(own.TeamId, target.TeamId);
            if (player && native != AggressionLevel.Hostile && !NeutralPlayersAvailable) return false;
            switch (ChartStanding.Read(scene, own.TeamId, target, native))
            {
                case AggressionLevel.Hostile:
                    return (player ? _preferences.HostilePlayers : _preferences.HostileMissiles).Value;
                case AggressionLevel.Neutral:
                    return player ? NeutralPlayersAvailable && _preferences.NeutralPlayers.Value
                        : _preferences.NeutralMissiles.Value;
                default:
                    // 友方与未知不进入自动交战。
                    return false;
            }
        }
    }
}
