using System;
using System.Linq;
using Assets.Scripts.Craft;
using Assets.Scripts.Craft.Parts.Modifiers.Weapons;
using Assets.Scripts.Flight.Explosions;
using Assets.Scripts.Multiplayer;
using BepInEx;
using HarmonyLib;
using SP2MissileSmoke;
using UnityEngine;

namespace SP2MissileOptimization
{
    [BepInPlugin(PluginGuid, PluginName, PluginVersion)]
    [BepInDependency(LegacyGameplay, BepInDependency.DependencyFlags.SoftDependency)]
    [BepInDependency(LegacySmoke, BepInDependency.DependencyFlags.SoftDependency)]
    public sealed class Plugin : BaseUnityPlugin
    {
        public const string PluginGuid = "local.sp2.missileoptimization";
        public const string PluginName = "Missile Optimization";
        public const string PluginVersion = "1.4.13";
        private const string LegacyGameplay = "local.sp2.gameplaytweaks";
        private const string LegacySmoke = "local.sp2.missilesmoke";

        internal static bool GuidanceInstalled { get; private set; }

        private Harmony _harmony;
        private WeaponRadarTargetLifecycle _radarTargets;
        private MissileRelayHost _missileRelay;
        private bool _smokeInstalled;

        private void Awake()
        {
            _harmony = new Harmony(PluginGuid);
            try
            {
                InstallGuidance();
                InstallRadarTargets();
                InstallFiredMissileDamage();
                _harmony.CreateClassProcessor(typeof(DetachedWeaponBulletDamagePatch)).Patch();
                InstallSmoke();
            }
            catch
            {
                OnDestroy();
                throw;
            }
            Logger.LogInfo($"Loaded {PluginName} {PluginVersion} on game version {Assets.Scripts.Game.Version}. Patched {_harmony.GetPatchedMethods().Count()} methods.");
        }

        private void InstallGuidance()
        {
            if (HasPatch(LegacyGameplay, "SP2GameplayTweaks.MissileGuidancePatch", "SP2GameplayTweaks.MissileProximityPatch"))
            {
                Logger.LogWarning("An older version of SP2 Gameplay Tweaks is handling missile guidance. Update it to let Missile Optimization manage guidance.");
                return;
            }

            _harmony.CreateClassProcessor(typeof(MissileGuidancePatch)).Patch();
            _harmony.CreateClassProcessor(typeof(MissileProximityPatch)).Patch();
            _harmony.CreateClassProcessor(typeof(MissileInterceptExplosion)).Patch();
            GuidanceInstalled = true;
        }

        private void InstallRadarTargets()
        {
            _harmony.CreateClassProcessor(typeof(MissileTargetLockPatch)).Patch();
            if (HasPatch(LegacyGameplay, "SP2GameplayTweaks.WeaponRadarTargetFirePatch", "SP2GameplayTweaks.ExplosiveWeaponBaseOnUpdatePatch"))
            {
                Logger.LogWarning("An older version of SP2 Gameplay Tweaks is registering released weapons as radar targets. Update it to let Missile Optimization handle registration.");
                return;
            }

            _harmony.CreateClassProcessor(typeof(WeaponRadarTargetFirePatch)).Patch();
            _harmony.CreateClassProcessor(typeof(ExplosiveWeaponBaseOnUpdatePatch)).Patch();
            _radarTargets = gameObject.AddComponent<WeaponRadarTargetLifecycle>();
        }

        private void InstallFiredMissileDamage()
        {
            bool ownsBlast = !HasPatch(LegacyGameplay, "SP2GameplayTweaks.FiredMissileExplosionDamagePatch");
            if (ownsBlast)
                _harmony.CreateClassProcessor(typeof(FiredMissileExplosionDamagePatch)).Patch();
            if (!HasPatch(LegacyGameplay, "SP2GameplayTweaks.FiredMissileExplosiveForcePatch"))
                _harmony.CreateClassProcessor(typeof(FiredMissileExplosiveForcePatch)).Patch();
            if (ownsBlast && _radarTargets != null)
            {
                if (Enum.IsDefined(typeof(FlightSceneClientRpcType), MissileRelayHost.RelayType) ||
                    AccessTools.DeclaredMethod(typeof(ExplosiveForceScript), nameof(ExplosiveForceScript.Detonate),
                        new[] { typeof(AircraftScript), typeof(Rigidbody), typeof(Vector3?), typeof(int?) }) == null)
                {
                    Logger.LogWarning("This game version does not match the missile explosion relay. Ordinary explosions remain enabled.");
                    return;
                }
                _harmony.CreateClassProcessor(typeof(MissileRelayHooks)).Patch();
                _missileRelay = gameObject.AddComponent<MissileRelayHost>();
            }
        }

        private void InstallSmoke()
        {
            if (HasPatch(LegacySmoke, "SP2MissileSmoke.MissileSmokePatch") ||
                HasPatch(LegacyGameplay, "SP2GameplayTweaks.MissileSmokePatch"))
            {
                Logger.LogWarning("An older smoke trail patch is active. Remove the standalone SP2 Missile Smoke plugin or update SP2 Gameplay Tweaks to enable these smoke trails.");
                return;
            }

            if (AccessTools.DeclaredMethod(typeof(MissileScript), "StartEngineEffectsLocal") == null ||
                AccessTools.DeclaredMethod(typeof(MissileScript), "StopEngineEffectsLocal") == null)
            {
                Logger.LogWarning("This game version is missing the hooks required for missile smoke trails.");
                return;
            }

            _harmony.CreateClassProcessor(typeof(MissileSmokeThrust)).Patch();
            _harmony.CreateClassProcessor(typeof(MissileSmokePatch)).Patch();
            MissileVisualSettings.BindConfig(Config);
            _smokeInstalled = true;
            _harmony.CreateClassProcessor(typeof(MissileVisualSettingsPatch)).Patch();
            MissileSmokeLayer.Install(_harmony, Logger);
        }

        private static bool HasPatch(string owner, params string[] patchTypes)
        {
            foreach (var method in Harmony.GetAllPatchedMethods())
            {
                var patches = Harmony.GetPatchInfo(method);
                if (patches == null || !patches.Owners.Contains(owner)) continue;
                if (patches.Prefixes.Concat(patches.Postfixes).Concat(patches.Transpilers)
                    .Any(patch => patch.owner == owner && patchTypes.Contains(patch.PatchMethod.DeclaringType?.FullName)))
                    return true;
            }
            return false;
        }

        private void OnDestroy()
        {
            GuidanceInstalled = false;
            _harmony?.UnpatchSelf();
            _harmony = null;
            if (_missileRelay != null)
            {
                Destroy(_missileRelay);
                _missileRelay = null;
            }
            if (_radarTargets != null)
            {
                Destroy(_radarTargets);
                _radarTargets = null;
            }
            if (_smokeInstalled)
            {
                _smokeInstalled = false;
                MissileVisualSettings.Shutdown();
                MissileSmokeLayer.Shutdown();
                MissileSmokeTrail.Shutdown();
            }
        }
    }
}
