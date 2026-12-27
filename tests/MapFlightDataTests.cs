using System;
using System.Collections.Generic;
using Assets.Scripts;
using Assets.Scripts.Craft.Parts.Modifiers.Weapons;
using Assets.Scripts.Flight;
using Assets.Scripts.Flight.Combat;
using Assets.Scripts.Flight.Combat.Teams;
using Assets.Scripts.Flight.WorldObjects.Combat.Targets;
using Assets.Scripts.Multiplayer;
using SP2MissileOptimization.Map;
using UnityEngine;

internal static class MapFlightDataTests
{
    private static int _assertions;

    private static void Check(bool ok, string description)
    {
        if (!ok) throw new InvalidOperationException(description);
        _assertions++;
    }

    private static void Main()
    {
        var scene = new FlightSceneScript();
        var craft = new Aircraft { Position = new Vector3(1, 2, 3) };
        scene.Load(craft);
        var reader = new MapFlightData(scene);
        try
        {
            CheckContacts(reader, scene, craft);
            CheckStanding();
            CheckLinkSources(craft);
            CheckInventory(reader, craft.TargetingSystem);
            CheckFlightChanges(reader, scene, craft);
            ChartTrackTests.Run(Check);
        }
        finally { reader.Dispose(); }
        Console.WriteLine("PASS map flight data ({0} assertions)", _assertions);
    }

    private static void CheckContacts(MapFlightData reader, FlightSceneScript scene, Aircraft craft)
    {
        Utility.Offset = new Vector3(100, 0, 200);
        var player = new PlayerTarget { Name = "Pilot", Position = new Vector3(4, 6, 3) };
        var missile = new EnemyWeaponMissileTarget { Name = "Missile" };
        var bomb = new EnemyWeaponBombTarget { Name = "Bomb" };
        var otherLife = new PlayerTarget { Name = "Pilot" };
        var radar = craft.TargetingSystem;
        radar.Targets.Add(new TrackedTarget { Target = player, AggressionLevel = AggressionLevel.Hostile });
        radar.Targets.Add(new TrackedTarget { Target = missile });
        radar.Targets.Add(new TrackedTarget { Target = bomb, AggressionLevel = AggressionLevel.Neutral });
        radar.Targets.Add(new TrackedTarget { Target = new EnemyWeaponBombTarget { IsDead = true } });
        radar.Targets.Add(new TrackedTarget { Target = new EnemyWeaponBombTarget(), IsTracking = false });
        radar.Targets.Add(new TrackedTarget { Target = new Target() });
        radar.Targets.Add(new TrackedTarget { Target = new PlayerTarget { Visible = false } });
        radar.Targets.Add(new TrackedTarget { Target = new EnemyWeaponMissileTarget { IsDead = true } });
        radar.Targets.Add(new TrackedTarget { Target = new PlayerTarget(), IsTracking = false });
        radar.Targets.Add(new TrackedTarget { Target = new PlayerTarget { TargetType = TargetType.Ground } });
        var contacts = new List<MapContact>();
        reader.ReadContacts(contacts);
        Check(contacts.Count == 3 && contacts[0].Instance == player && contacts[1].Instance == missile, "native tracking, type and visibility");
        Check(contacts[2].Instance == bomb && contacts[2].IsBomb && !contacts[2].IsMissile &&
            contacts[2].Reputation == AggressionLevel.Neutral && contacts[2].Kind(true) == "炸弹" &&
            contacts[2].Kind(false) == "Bomb", "bomb identity, category, language and reputation");
        Check(contacts[0].Distance == 5f && contacts[0].WorldPosition.x == 104f, "3D distance and fixed world coordinates");
        Check(contacts[0].Label == "Pilot" && contacts[0].Reputation == AggressionLevel.Hostile && contacts[1].IsMissile, "labels and relationship");
        Target removed = null;
        reader.TargetUnregistered += target => removed = target;
        radar.TargetFilter = TargetType.None;
        reader.ReadContacts(contacts);
        Check(contacts.Count == 0 && removed == null, "radar off does not unregister a game instance");
        radar.TargetFilter = TargetType.Air;
        radar.Targets[0].Target = otherLife;
        scene.TargetRegistry.Unregister(player);
        reader.ReadContacts(contacts);
        Check(removed == player && contacts[0].Instance == otherLife, "old and new aircraft with the same name");
        scene.TargetRegistry.Unregister(bomb);
        Check(removed == bomb, "bomb removal reaches chart");
    }

    private static void CheckStanding()
    {
        var scene = new FlightSceneScript();
        var own = scene.LocalPlayer;
        own.TeamId = 1;
        var craft = new Aircraft();
        scene.Load(craft);
        var radar = craft.TargetingSystem;
        radar.TeamId = own.TeamId;
        var owner = new FlightScenePlayer { TeamId = 2 };
        var pilot = new PlayerTarget { Name = "Pilot", Player = owner, TeamId = 2 };
        var other = new PlayerTarget { Name = "Pilot", Player = new FlightScenePlayer { TeamId = 2 }, TeamId = 2 };
        var aircraft = new Aircraft { Player = owner };
        var weapon = new EnemyWeaponMissileTarget { TeamId = 2,
            Missile = new MissileScript { PartScript = new Part { Aircraft = aircraft } } };
        foreach (Target target in new Target[] { pilot, other, weapon })
            radar.Targets.Add(new TrackedTarget { Target = target, AggressionLevel = AggressionLevel.Hostile });
        var contacts = new List<MapContact>();
        using (var reader = new MapFlightData(scene))
        {
            Check(ChartStanding.Set(own, pilot, AggressionLevel.Friendly), "mark live pilot");
            Check(!ChartStanding.Set(own, weapon, AggressionLevel.Hostile), "missile cannot be reclassified");
            reader.ReadContacts(contacts);
            Check(contacts[0].Reputation == AggressionLevel.Friendly && contacts[2].Reputation == AggressionLevel.Friendly &&
                contacts[1].Reputation == AggressionLevel.Friendly, "other pilots on the same team must share a mark");
            weapon.LaunchPlayer = owner;
            aircraft.Player = other.Player;
            ChartStanding.Set(own, pilot, AggressionLevel.Neutral);
            reader.ReadContacts(contacts);
            Check(contacts[2].Reputation == AggressionLevel.Neutral, "a replacement pilot cannot take the missile");
            ChartStanding.Set(own, other, null);
            reader.ReadContacts(contacts);
            Check(contacts[0].Reputation == AggressionLevel.Hostile && contacts[2].Reputation == AggressionLevel.Hostile,
                "reset from a teammate restores original tracks");
            ChartStanding.Set(own, pilot, AggressionLevel.Neutral);
            owner.TeamId = pilot.TeamId = own.TeamId;
            reader.ReadContacts(contacts);
            Check(contacts[2].Reputation == AggressionLevel.Friendly && !ChartStanding.CanSet(own, pilot),
                "missile follows a team change and teammates cannot be edited");
            owner.TeamId = pilot.TeamId = 2;
            Check(ChartStanding.Choice(own, pilot) == AggressionLevel.Neutral,
                "team lost its mark while another member stayed");
            pilot.Visible = false;
            Check(!ChartStanding.Set(own, pilot, AggressionLevel.Friendly), "hidden target rejected");
            pilot.Visible = true;
            pilot.IsDead = true;
            Check(!ChartStanding.CanSet(own, pilot), "dead target rejected");
            pilot.IsDead = false;
            owner.IsUnloaded = true;
            Check(!ChartStanding.CanSet(own, pilot), "unloaded player rejected");
        }
    }

    private static void CheckLinkSources(Aircraft craft)
    {
        var local = craft.TargetingSystem;
        var link = new TrackedTarget { Target = new PlayerTarget() };
        var own = new MissileScript { PartScript = new Part { Aircraft = craft }, CurrentTarget = link };
        Check(MapFlightData.LocalLink(own, local) == null, "mounted markers do not draw links");
        own.Fired = true;
        Check(MapFlightData.LocalLink(own, local) == link.Target, "local link to a player marker");
        link.Target = new EnemyWeaponMissileTarget();
        Check(MapFlightData.LocalLink(own, local) == link.Target, "local link follows the current missile marker");
        link.Target = new EnemyWeaponBombTarget();
        Check(MapFlightData.LocalLink(own, local) == link.Target, "manual link follows the bomb marker");
        var other = new Aircraft();
        var foreign = new MissileScript { PartScript = new Part { Aircraft = other }, Fired = true, CurrentTarget = link };
        Check(MapFlightData.LocalLink(foreign, local) == null, "other vehicles cannot add links even to the same marker");
        Check(MapFlightData.LocalLink(own, other.TargetingSystem) == null, "old links disappear after switching vehicles");
        own.CurrentTarget = null;
        Check(MapFlightData.LocalLink(own, local) == null, "missing destination does not fall back to the ship");
        foreign.PartScript = null;
        Check(MapFlightData.LocalLink(foreign, local) == null && MapFlightData.LocalLink(null, local) == null &&
            MapFlightData.LocalLink(own, null) == null, "skip missing owners and unloaded scenes");
    }

    private static void CheckInventory(MapFlightData reader, TargetingSystem radar)
    {
        var air = new MissileWeaponSystem { WeaponFunction = WeaponFunction.AirToAir };
        var ground = new MissileWeaponSystem { WeaponFunction = WeaponFunction.AirToSurface };
        var inactive = new MissileWeaponSystem { WeaponFunction = WeaponFunction.MultiRole };
        var first = new MissileScript { FireDelay = 1 };
        air.Weapons.Add(new WeaponPart { Weapon = first });
        air.Weapons.Add(new WeaponPart { Weapon = new MissileScript { FireDelay = 3 } });
        air.Weapons.Add(new WeaponPart { Weapon = new MissileScript { IsArmed = false } });
        air.Weapons.Add(new WeaponPart { Weapon = new MissileScript { Fired = true } });
        air.Weapons.Add(new WeaponPart { Weapon = new MissileScript { CurrentAmmo = 0 } });
        air.Weapons.Add(new WeaponPart { Weapon = new MissileScript(), Part = new Part { ConnectedToMainCockpit = false } });
        ground.Weapons.Add(new WeaponPart { Weapon = new MissileScript { FireDelay = 2 } });
        inactive.Weapons.Add(new WeaponPart { Weapon = new MissileScript { IsArmed = false } });
        radar.WeaponSystemsReadOnly.AddRange(new WeaponSystem[] { air, inactive, new WeaponSystem(), ground });
        var groups = new List<MapMissileGroup>();
        var missiles = new List<MapMountedMissile>();
        reader.ReadInventory(groups, missiles);
        Check(groups.Count == 2 && groups[0].Group == air && groups[1].Group == ground, "both missile roles, only active native groups");
        Check(groups[0].MountedCount == 3 && groups[1].FirstMissile == 3 && missiles.Count == 4, "physical inventory including unarmed members of active group");
        Check(missiles[0].FireDelay == 1 && missiles[1].FireDelay == 3 && missiles[3].FireDelay == 2, "delay belongs to each missile");
        Check(missiles[0].Instance == first && !missiles[2].IsArmed, "individual identity and arming");
        first.Fired = true;
        reader.ReadInventory(groups, missiles);
        Check(groups[0].MountedCount == 2 && missiles.Count == 3, "row count refresh after fire");
    }

    private static void CheckFlightChanges(MapFlightData reader, FlightSceneScript scene, Aircraft first)
    {
        int receipts = 0;
        var missile = new MissileScript();
        reader.MissileFired += e => { if (e.Missile == missile) receipts++; };
        first.TargetingSystem.ReportFired(missile);
        Check(receipts == 1, "native receipt identity");
        var next = new Aircraft();
        scene.Load(next);
        scene.Unload(first);
        first.TargetingSystem.ReportFired(missile);
        next.TargetingSystem.ReportFired(missile);
        Check(receipts == 2, "local aircraft replacement and late old unload");
        scene.Unload(next);
        next.TargetingSystem.ReportFired(missile);
        Check(receipts == 2, "no receipt after unloading");
        var contacts = new List<MapContact> { default(MapContact) };
        reader.ReadContacts(contacts);
        Check(contacts.Count == 0, "clear stale contacts while local aircraft is absent");
        scene.Load(next);
        reader.Dispose();
        next.TargetingSystem.ReportFired(missile);
        Check(receipts == 2, "no receipt after map reader disposal");
    }
}
