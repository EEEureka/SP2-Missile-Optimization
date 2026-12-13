using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.CompilerServices;
using BepInEx.Configuration;
using UnityEngine;

namespace SP2MissileOptimization.Engagement
{
    internal static class EngagementSettings
    {
        internal static bool NeutralPlayersAvailable = true;
        internal static bool IsAuto { get; private set; }
        internal static void SetAutoMode(bool value) => IsAuto = value;
    }
}

namespace SP2MissileOptimization.Map
{
    internal static class GUI { internal static bool enabled = true; }

    // The production panel supplies all rectangles, labels, selection states and config bindings.
    internal sealed partial class TacticalChart
    {
        private static readonly Color Ink = Color.white, Muted = Color.gray;
        private Rect _bounds = new Rect(0, 216, 480, 84);
        private readonly Dictionary<string, Rect> _buttons = new Dictionary<string, Rect>();
        private readonly HashSet<string> _selected = new HashSet<string>();
        private readonly HashSet<string> _disabled = new HashSet<string>();
        private Vector2? _click;
        private readonly Action SwapViews = () => { };

        internal TacticalChart(string path, bool chinese = false)
        {
            var config = new ConfigFile(path, true);
            _ui = new ChartUiScale(config);
            BindChartLanguage(config, SystemLanguage.English);
            _language.Value = chinese ? ChartLanguage.Chinese : ChartLanguage.English;
            BindEngagementPreferences(config);
        }

        private void Text(Rect area, string label, Color ink, bool bold = false) { }
        private void LabelAligned(Rect area, string label, Color ink, TextAnchor alignment)
        {
            _disabled.Add(label);
            _buttons.Add(label, ChartUiScale.Pixels(area, _panelScale));
        }
        private bool Button(Rect area, string label, bool selected)
        {
            area = ChartUiScale.Pixels(area, _panelScale);
            if (area.width <= 0 || area.height <= 0 || area.xMin < _bounds.xMin || area.yMin < _bounds.yMin ||
                area.xMax > _bounds.xMax || area.yMax > _bounds.yMax || _buttons.Values.Any(area.Overlaps))
                throw new Exception("Overlapping or clipped button: " + label);
            _buttons.Add(label, area);
            if (selected) _selected.Add(label);
            return _click.HasValue && area.Contains(_click.Value);
        }

        internal bool Frame()
        {
            _buttons.Clear();
            _disabled.Clear();
            _selected.Clear();
            return DrawEngagementControls(new Rect(_bounds.position / _panelScale, _bounds.size / _panelScale));
        }

        internal void SetScreen(int width, int height, int percent)
        {
            _ui.Percent = percent;
            _panelScale = _ui.PanelScale(new Rect(0, 0, width, height));
            float bottom = 84f * _panelScale;
            _bounds = new Rect(0, height - bottom, width, bottom);
            Frame();
        }

        internal void Click(string label)
        {
            _click = _buttons[label].center;
            Frame();
            _click = null;
            Frame();
        }

        internal bool Visible(string label) => _buttons.ContainsKey(label);
        internal bool Selected(string label) => _selected.Contains(label);
        internal bool Disabled(string label) => _disabled.Contains(label);
        internal Rect Bounds(string label) => _buttons[label];
    }

    internal static class ChartPreferencesTests
    {
        private static readonly string[] Options = { "Hostile players", "Hostile missiles", "Neutral players", "Neutral missiles" };
        private static readonly string[] Chinese = { "敌对玩家", "敌对导弹", "中立玩家", "中立导弹" };
        private static readonly string[] Keys = { "HostilePlayers", "HostileMissiles", "NeutralPlayers", "NeutralMissiles" };
        private static void Check(bool ok, string message)
        {
            if (!ok) throw new Exception(message);
        }

        private static int Mask(TacticalChart chart, string[] labels = null)
        {
            labels = labels ?? Options;
            int mask = 0;
            for (int i = 0; i < labels.Length; i++)
            {
                Check(chart.Visible(labels[i]), "Missing choice: " + labels[i]);
                if (chart.Selected(labels[i])) mask |= 1 << i;
            }
            return mask;
        }

        private static TacticalChart OpenRules(string path, bool chinese = false)
        {
            var chart = new TacticalChart(path, chinese);
            chart.Frame();
            chart.Click(chinese ? "交战设置" : "Rules");
            return chart;
        }

        private static void CheckMigration(string path)
        {
            for (int legacy = 0; legacy < 16; legacy++)
            {
                bool hostile = (legacy & 1) != 0, neutral = (legacy & 2) != 0;
                bool players = (legacy & 4) != 0, missiles = (legacy & 8) != 0;
                File.WriteAllText(path, $"[Engagement]\nHostile = {hostile}\nNeutral = {neutral}\nPlayers = {players}\nMissiles = {missiles}\n");
                int expected = (hostile && players ? 1 : 0) | (hostile && missiles ? 2 : 0) |
                    (neutral && players ? 4 : 0) | (neutral && missiles ? 8 : 0);
                var chart = OpenRules(path);
                Check(Mask(chart) == expected, "Legacy selection mismatch " + legacy);
                foreach (string option in Options) chart.Click(option);
                Check(Mask(OpenRules(path)) == (expected ^ 15), "Legacy keys overrode saved choices " + legacy);
            }
        }

        private static void CheckLayout(string path, bool chinese)
        {
            var chart = OpenRules(path, chinese);
            var labels = chinese ? Chinese : Options;
            foreach (var size in new[] { new[] { 320, 240 }, new[] { 480, 300 }, new[] { 1280, 720 }, new[] { 1920, 1080 } })
            for (int percent = 75; percent <= 200; percent += 25)
            {
                chart.SetScreen(size[0], size[1], percent);
                Check(chart.Bounds(labels[0]).center.y == chart.Bounds(labels[1]).center.y &&
                    chart.Bounds(labels[2]).center.y == chart.Bounds(labels[3]).center.y &&
                    chart.Bounds(labels[0]).center.y != chart.Bounds(labels[2]).center.y, "Expected one row per affiliation");
                int previous = Mask(chart, labels);
                chart.Click(labels[2]);
                chart.Click(chinese ? "返回" : "Back");
                chart.Click(chinese ? "交战设置" : "Rules");
                Check(Mask(chart, labels) == (previous ^ 4), "Independent selection failed after resize");
            }
        }

        private static void CheckMultiplayer(string path, bool chinese)
        {
            var labels = chinese ? Chinese : Options;
            var chart = OpenRules(path, chinese);
            Check(Mask(chart, labels) == 15, "All four choices should start enabled for the test");
            Engagement.EngagementSettings.NeutralPlayersAvailable = false;
            chart.Frame();
            Check(Mask(chart, labels) == 11 && chart.Disabled(labels[2]), "Neutral player choice must be dim and unselected");
            for (int i = 0; i < labels.Length; ++i)
            {
                chart.Click(labels[i]);
                Check(Mask(chart, labels) == (i == 2 ? 11 : 11 ^ (1 << i)), "Unexpected multiplayer click " + labels[i]);
                if (i != 2) chart.Click(labels[i]);
            }
            Check(Mask(OpenRules(path, chinese), labels) == 11, "Saved choice leaked into online rules");
            Engagement.EngagementSettings.NeutralPlayersAvailable = true;
            chart.Frame();
            Check(!chart.Disabled(labels[2]) && Mask(chart, labels) == 15 && Mask(OpenRules(path)) == 15,
                "Entering multiplayer overwrote the saved solo choice");
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void Run(string path)
        {
            var chart = new TacticalChart(path);
            Check(!chart.Frame() && chart.Selected("Manual") && chart.Visible("Auto"), "Startup should show manual mode");
            chart.Click("Rules");
            Check(Mask(chart) == 2, "First run should select only hostile missiles");
            chart.Click("Hostile players");
            chart.Click("Neutral missiles");
            Check(Mask(chart) == 11, "Neutral players should remain unchecked in the mixed selection");
            chart.Click("Auto");
            Check(chart.Selected("Auto") && !chart.Selected("Manual") && Mask(chart) == 11, "Auto changed the selection");
            chart.Click("Manual");
            Check(chart.Selected("Manual") && !chart.Selected("Auto") && Mask(chart) == 11, "Manual changed the selection");
            for (int expected = 0; expected < 16; expected++)
            {
                int diff = expected ^ Mask(chart);
                for (int i = 0; i < Options.Length; i++)
                    if ((diff & (1 << i)) != 0) chart.Click(Options[i]);
                Check(Mask(chart) == expected, "Selection mismatch " + expected);
                chart.Click("Back");
                Check(!chart.Frame() && !Options.Any(chart.Visible), "Back should restore main controls");
                chart.Click("Rules");
                Check(Mask(chart) == expected, "Reopening changed selection " + expected);
                Check(Mask(OpenRules(path)) == expected, "On-disk selection mismatch " + expected);
                var saved = new ConfigFile(path, false);
                for (int i = 0; i < Keys.Length; i++)
                {
                    bool desired = (expected & (1 << i)) != 0;
                    Check(saved.Bind("Engagement", Keys[i], !desired, "Check saved option").Value == desired,
                        "Wrong configuration key for " + Options[i]);
                }
            }
            CheckMultiplayer(path, true);
            CheckMultiplayer(path, false);
            Console.WriteLine("PASS multiplayer disabled label, click rejection, other choices and saved solo preferences");
            var localized = OpenRules(path, true);
            localized.Click("中立玩家");
            Check(Mask(localized, Chinese) == 11 && Mask(OpenRules(path)) == 11, "Chinese and English choices diverged");
            CheckLayout(path, true);
            CheckLayout(path, false);
            var file = new ConfigFile(path, false);
            Check(file.Bind("Existing", "Value", 0, "Existing setting").Value == 73, "Lost existing config");
            CheckMigration(path);
            Console.WriteLine("PASS first-run defaults, 16 legacy migrations, 16 independent combinations, mode changes, persistence, two languages and 48 layouts");
        }

        public static void Main(string[] directories)
        {
            AppDomain.CurrentDomain.AssemblyResolve += (sender, args) =>
            {
                var name = new AssemblyName(args.Name).Name + ".dll";
                var assemblyPath = directories.Select(dir => Path.Combine(dir, name)).FirstOrDefault(File.Exists);
                return assemblyPath == null ? null : Assembly.LoadFrom(assemblyPath);
            };
            string path = Path.Combine(Path.GetTempPath(), "sp2-chart-prefs-" + Guid.NewGuid().ToString("N") + ".cfg");
            try
            {
                File.WriteAllText(path, "[Existing]\nValue = 73\n");
                Run(path);
            }
            finally { File.Delete(path); }
        }
    }
}
