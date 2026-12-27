using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Assets.Scripts.Flight;
using Assets.Scripts.Flight.Combat;
using Assets.Scripts.Flight.Combat.Teams;
using Assets.Scripts.Flight.WorldObjects.Combat.Targets;
using Assets.Scripts.Multiplayer;

namespace SP2MissileOptimization.Map
{
    internal interface ILaunchOwner
    {
        FlightScenePlayer LaunchPlayer { get; }
    }

    // FlightScenePlayer is recreated with each scene. A team choice belongs to that
    // local player for as long as the player stays on the same team.
    internal static class ChartStanding
    {
        private sealed class TeamChoices
        {
            internal ushort LocalTeam;
            internal readonly Dictionary<ushort, AggressionLevel> Levels = new Dictionary<ushort, AggressionLevel>();
        }

        private static readonly ConditionalWeakTable<FlightScenePlayer, TeamChoices> Choices =
            new ConditionalWeakTable<FlightScenePlayer, TeamChoices>();

        internal static bool CanSet(FlightScenePlayer local, Target target) =>
            target is PlayerTarget player && player.Player != null && !player.Player.IsUnloaded &&
            !target.IsDead && target.Visible && local != null && !local.IsUnloaded &&
            local != player.Player && local.TeamId != 0 && player.Player.TeamId != 0 && local.TeamId != player.Player.TeamId;

        internal static bool Set(FlightScenePlayer local, Target target, AggressionLevel? level)
        {
            if (!CanSet(local, target) || (level.HasValue && level != AggressionLevel.Friendly &&
                level != AggressionLevel.Neutral && level != AggressionLevel.Hostile)) return false;
            ushort team = ((PlayerTarget)target).Player.TeamId;
            if (!level.HasValue) Forget(local, team);
            else
            {
                var view = Choices.GetOrCreateValue(local);
                if (view.LocalTeam != local.TeamId) view.Levels.Clear();
                view.LocalTeam = local.TeamId;
                view.Levels[team] = level.Value;
            }
            return true;
        }

        internal static void Clear(FlightScenePlayer local)
        {
            if (local != null) Choices.Remove(local);
        }

        internal static void Forget(FlightScenePlayer local, ushort team)
        {
            if (local == null || !Choices.TryGetValue(local, out var view)) return;
            view.Levels.Remove(team);
            if (view.Levels.Count == 0) Choices.Remove(local);
        }

        internal static AggressionLevel? Choice(FlightScenePlayer local, Target target) =>
            local == null || target == null ? null : Between(local, local.TeamId, TeamOf(target));

        internal static AggressionLevel? Between(FlightScenePlayer local, ushort from, ushort to)
        {
            if (local == null || from == to || !Choices.TryGetValue(local, out var view)) return null;
            if (local.IsUnloaded || local.TeamId != view.LocalTeam)
            {
                Choices.Remove(local);
                return null;
            }
            if (from != view.LocalTeam && to != view.LocalTeam) return null;
            ushort other = from == view.LocalTeam ? to : from;
            return view.Levels.TryGetValue(other, out var level) ? level : (AggressionLevel?)null;
        }

        internal static AggressionLevel Read(FlightSceneScript scene, ushort team, Target target,
            AggressionLevel fallback)
        {
            ushort other = TeamOf(target);
            var choice = Between(scene.LocalPlayer, team, other);
            if (choice.HasValue) return choice.Value;
            // Missiles can retain their launch team even after their owner changes team.
            if (other != 0 && other != target.TeamId && scene.TeamAggressionManager != null)
                return scene.TeamAggressionManager.GetAggressionLevel(team, other);
            return fallback;
        }

        internal static ushort TeamOf(Target target)
        {
            var owner = Owner(target);
            if (owner == null) return target.TeamId;
            return owner.IsUnloaded ? (ushort)0 : owner.TeamId;
        }

        private static FlightScenePlayer Owner(Target target)
        {
            if (target is PlayerTarget player) return player.Player;
            if (!(target is EnemyWeaponMissileTarget weapon)) return null;
            if (target is ILaunchOwner launched && launched.LaunchPlayer != null) return launched.LaunchPlayer;
            var missile = weapon.Missile;
            var part = missile != null ? missile.PartScript : null;
            var aircraft = part != null ? part.Aircraft : null;
            return aircraft != null ? aircraft.Player : null;
        }
    }
}
