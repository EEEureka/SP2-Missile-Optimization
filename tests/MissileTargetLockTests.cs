using System;
using Assets.Scripts.Craft.Parts.Modifiers.Weapons;
using Assets.Scripts.Craft.Parts.Modifiers.Weapons.Seeker;
using Assets.Scripts.Flight;
using Assets.Scripts.Flight.Combat;
using Assets.Scripts.Flight.WorldObjects.Combat.Targets;
using HarmonyLib;

namespace SP2MissileOptimization
{
    internal static class MissileTargetLockTests
    {
        private const float Dt = 0.02f;

        internal static void Run(Action<bool, string> check)
        {
            var missile = new MissileScript();
            var player = new TargetingSystem { Aircraft = missile.PartScript.Aircraft };
            var seekers = new MissileSeeker[] {
                new IRSeeker(missile), new RadarSeeker(missile), new AntiRadiationSeeker(missile)
            };
            foreach (var style in new[] { TargetingStyle.StandardLock, TargetingStyle.ContinuousLock })
            {
                missile.TargetingStyle = style;
                foreach (var seeker in seekers)
                {
                    // The test missile target advertises zero signal on every channel.
                    var track = Track(new EnemyWeaponMissileTarget());
                    seeker.AcquireTarget(player, track, Dt);
                    check(track.IsLocked && !track.IsAcquiring && track.LockPercentage == 1f &&
                        seeker.CanFire(player, track), $"First-tick lock and fire eligibility: {seeker.SignatureType}, {style}");
                    if (seeker.SignatureType == SignatureType.Radar)
                    {
                        check(track.Target.AlertCount == 1 && track.Target.LastAlertLocked, "Radar sends a single locked alert");
                    }
                }
            }

            var infrared = seekers[0];
            var ordinaryTrack = Track(new Target());
            infrared.AcquireTarget(player, ordinaryTrack, Dt);
            check(ordinaryTrack.IsAcquiring && !ordinaryTrack.IsLocked && ordinaryTrack.LockPercentage < 1f,
                "A non-missile target still uses gradual stock progress");

            var laser = new LaserSeeker(missile);
            var laserAgainstMissile = Track(new EnemyWeaponMissileTarget());
            laser.AcquireTarget(player, laserAgainstMissile, Dt);
            check(!laserAgainstMissile.IsLocked && laserAgainstMissile.LockPercentage == 0f, "Laser does not instantly lock a missile");
            var laserSpot = Track(new LaserTarget());
            laserSpot.IsFriendly = true;
            laser.AcquireTarget(player, laserSpot, Dt);
            check(laserSpot.IsAcquiring && !laserSpot.IsLocked, "Laser still acquires a valid designator normally");

            var unguided = new UnguidedSeeker(missile);
            var unguidedTrack = Track(new EnemyWeaponMissileTarget());
            unguided.AcquireTarget(player, unguidedTrack, Dt);
            check(!unguidedTrack.IsLocked && unguidedTrack.LockPercentage == 0f, "Unguided acquisition remains inactive");

            CheckBlocked(infrared, player, t => t.IsFriendly = true, "friendly", check);
            CheckBlocked(infrared, player, t => t.Occluded = true, "occluded", check);
            CheckBlocked(infrared, player, t => t.Angle = 26f, "outside seeker cone", check);
            CheckBlocked(infrared, player, t => t.Distance = 10f, "below minimum range", check);
            CheckBlocked(infrared, player, t => t.Distance = 50001f, "above maximum range", check);
            CheckBlocked(infrared, player, t => t.Target.IsDead = true, "already dead", check);
            try
            {
                FlightSceneScript.IsPeacefulMode = true;
                CheckBlocked(infrared, player, t => { }, "peaceful mode", check);
            }
            finally { FlightSceneScript.IsPeacefulMode = false; }

            var cooldown = AccessTools.Field(typeof(MissileSeeker), "_timeUntilCanLock");
            cooldown.SetValue(infrared, 0.1f);
            CheckBlocked(infrared, player, t => { }, "existing seeker cooldown", check);
            check((float)cooldown.GetValue(infrared) < 0.1f, "The game still advances its cooldown");
            cooldown.SetValue(infrared, 0f);

            player.Aircraft.IsPrimaryLocalPlayer = false;
            var npcTrack = Track(new EnemyWeaponMissileTarget());
            infrared.AcquireTarget(player, npcTrack, Dt);
            check(npcTrack.IsAcquiring && !npcTrack.IsLocked, "NPC acquisition remains gradual");
            player.Aircraft.IsPrimaryLocalPlayer = true;
            player.Aircraft.RemoteAircraft = true;
            var remoteTrack = Track(new EnemyWeaponMissileTarget());
            infrared.AcquireTarget(player, remoteTrack, Dt);
            check(remoteTrack.IsAcquiring && !remoteTrack.IsLocked, "A remote aircraft does not get instant lock");
            player.Aircraft.RemoteAircraft = false;

            var compatibility = new Harmony("local.sp2.gameplaytweaks");
            try
            {
                // A replacement acquisition prefix exercises the same Harmony ordering as Gameplay Tweaks.
                compatibility.Patch(AccessTools.Method(typeof(MissileSeeker), nameof(MissileSeeker.AcquireTarget)),
                    prefix: new HarmonyMethod(AccessTools.Method(typeof(MissileTargetLockTests), nameof(ReplacementAcquire))));
                var track = Track(new EnemyWeaponMissileTarget());
                infrared.AcquireTarget(player, track, Dt);
                check(track.IsLocked && !track.IsAcquiring && track.LockPercentage == 1f,
                    "Instant lock survives another prefix replacing stock acquisition");
                CheckBlocked(infrared, player, t => t.Occluded = true, "obstruction with replacement acquisition", check);
                var ordinary = Track(new Target());
                infrared.AcquireTarget(player, ordinary, Dt);
                check(!ordinary.IsLocked && ordinary.IsAcquiring && ordinary.LockPercentage < 1f,
                    "Replacement acquisition retains control of non-missile targets");
            }
            finally { compatibility.UnpatchSelf(); }
            Console.WriteLine("PASS: first-tick missile locks, unchanged laser/other targets, native eligibility and Harmony ordering.");
        }

        private static TrackedTarget Track(Target target) => new TrackedTarget { Target = target, Distance = 4000f };

        private static void CheckBlocked(MissileSeeker seeker, TargetingSystem player,
            Action<TrackedTarget> block, string reason, Action<bool, string> check)
        {
            var track = Track(new EnemyWeaponMissileTarget());
            block(track);
            seeker.AcquireTarget(player, track, Dt);
            check(!track.IsLocked && !track.IsAcquiring && track.LockPercentage == 0f, "No instant lock when " + reason);
        }

        private static bool ReplacementAcquire(TrackedTarget trackedTarget, float deltaTime)
        {
            trackedTarget.IsAcquiring = true;
            trackedTarget.LockPercentage = Math.Min(1f, trackedTarget.LockPercentage + 20f * deltaTime);
            trackedTarget.IsLocked = trackedTarget.LockPercentage >= 1f;
            return false;
        }
    }
}
