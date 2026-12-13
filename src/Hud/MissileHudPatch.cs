using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using Assets.Scripts.Flight.Combat;
using Assets.Scripts.Flight.UI.Targeting;
using Assets.Scripts.Flight.WorldObjects.Combat.Targets;
using HarmonyLib;
using Jundroo.Juicy.Widgets;

namespace SP2MissileOptimization.Hud
{
    [HarmonyPatch]
    internal static class MissileHudPatch
    {
        // Keep the widget so the frame can identify the stock shadow beside "box".
        [HarmonyPostfix, HarmonyPatch(typeof(TargetBoxScriptJuicy), nameof(TargetBoxScriptJuicy.Initialize))]
        internal static void Bind(TargetBoxScriptJuicy __instance, ImageWidget ____sprite)
        {
            if (____sprite == null) return;
            var target = __instance.TrackedTarget?.Target;
            MissileHudFrame.Bind(____sprite, target is EnemyWeaponMissileTarget || target is EnemyWeaponBombTarget);
        }

        [HarmonyPrefix, HarmonyPatch(typeof(TargetBoxScriptJuicy), nameof(TargetBoxScriptJuicy.Destroy))]
        internal static void Release(ImageWidget ____sprite)
        {
            if (____sprite != null) MissileHudFrame.Bind(____sprite, false);
        }

        // Keep the original name on the game object. Replace only the HUD's reads so
        // off-screen labels follow the same rule and the stock OBSCURED text survives.
        [HarmonyTranspiler, HarmonyPatch(typeof(TargetBoxScriptJuicy), "Start")]
        private static IEnumerable<CodeInstruction> InitialLabel(IEnumerable<CodeInstruction> instructions) =>
            Labels(instructions);

        [HarmonyTranspiler, HarmonyPatch(typeof(TargetBoxScriptJuicy), "LateUpdate")]
        internal static IEnumerable<CodeInstruction> Labels(IEnumerable<CodeInstruction> instructions)
        {
            var getter = typeof(Target).GetProperty(nameof(Target.Name)).GetGetMethod();
            var replacement = typeof(MissileHudPatch).GetMethod(nameof(DisplayName), BindingFlags.Static | BindingFlags.NonPublic);
            foreach (var instruction in instructions)
            {
                if (instruction.Calls(getter))
                {
                    instruction.opcode = OpCodes.Call;
                    instruction.operand = replacement;
                }
                yield return instruction;
            }
        }

        private sealed class Label
        {
            internal string Original;
            internal string Display;
        }

        private static readonly ConditionalWeakTable<Target, Label> Names = new ConditionalWeakTable<Target, Label>();

        internal static string DisplayName(Target target)
        {
            string name = target.Name;
            bool bomb = target is EnemyWeaponBombTarget;
            if (!bomb && !(target is EnemyWeaponMissileTarget)) return name;
            string fallback = bomb ? "Bomb" : "Missile";
            if (string.IsNullOrWhiteSpace(name)) return fallback;
            string prefix = bomb ? "Bomb ·" : "Missile ·";
            if (!name.StartsWith(prefix, StringComparison.Ordinal)) return name;
            // The native HUD requests this value every frame, even for unchanged labels.
            var entry = Names.GetOrCreateValue(target);
            if (entry.Original != name)
            {
                entry.Original = name;
                entry.Display = name.Substring(prefix.Length).Trim();
                if (entry.Display.Length == 0) entry.Display = fallback;
            }
            return entry.Display;
        }

        internal static void Shutdown() => MissileHudFrame.Shutdown();
    }
}
