using System.Globalization;
using System.Runtime.CompilerServices;
using System.Xml.Linq;
using Assets.Scripts.Craft.Parts.Modifiers.Weapons;
using HarmonyLib;
using Unity.Mathematics;

namespace SP2MissileSmoke
{
    [HarmonyPatch]
    internal static class MissileSmokeThrust
    {
        private const string AttributeName = "maxForwardThrustForce";
        private static readonly ConditionalWeakTable<MissileData, ThrustState> MissingDefaults =
            new ConditionalWeakTable<MissileData, ThrustState>();

        private sealed class ThrustState
        {
            internal bool HasSavedValue;
        }

        // The game stores both absent thrust and explicit zero as the same float.
        // Keep XML presence only for definitions without a default force.
        [HarmonyPostfix]
        [HarmonyPatch(typeof(MissileData), MethodType.Constructor, new[] { typeof(XElement) })]
        private static void ReadDefinition(MissileData __instance, XElement element)
        {
            if (element?.Attribute(AttributeName) == null)
                MissingDefaults.GetValue(__instance, _ => new ThrustState());
        }

        [HarmonyPostfix]
        [HarmonyPatch(typeof(MissileData), nameof(MissileData.RestoreFromState))]
        private static void ReadSavedValue(MissileData __instance, XElement stateElement)
        {
            if (stateElement == null || !MissingDefaults.TryGetValue(__instance, out var state))
                return;

            string value = (string)stateElement.Attribute(AttributeName);
            state.HasSavedValue = float.TryParse(value, NumberStyles.Float, CultureInfo.InvariantCulture, out float force) &&
                math.isfinite(force) && force >= 0f;
        }

        internal static float ForVisuals(MissileData missile)
        {
            float force = missile.MaxForwardThrustForce;
            bool missing = force == 0f && MissingDefaults.TryGetValue(missile, out var state) && !state.HasSavedValue;
            return SmokeExhaustHeat.ResolveThrust(missing ? (float?)null : force);
        }
    }
}
