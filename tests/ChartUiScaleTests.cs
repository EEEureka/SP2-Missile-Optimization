using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using BepInEx.Configuration;
using UnityEngine;

namespace SP2MissileOptimization.Map
{
    // Run the real header and BepInEx config binding without an IMGUI graphics device.
    internal static partial class GUI { internal static bool enabled = true; }

    internal sealed partial class TacticalChart
    {
        private static readonly Color Ink = Color.white, Muted = Color.gray;
        private Action SwapViews;
        private readonly Dictionary<string, Rect> _controls = new Dictionary<string, Rect>();
        private Vector2? _click;
        private Rect _inset;

        private TacticalChart(string path, SystemLanguage system = SystemLanguage.English)
        {
            var config = new ConfigFile(path, true);
            _ui = new ChartUiScale(config);
            BindChartLanguage(config, system);
        }
        private static void Check(bool ok, string error) { if (!ok) throw new Exception(error); }

        private void Text(Rect area, string label, Color color, bool bold = false)
        {
            Rect pixels = ChartUiScale.Pixels(area, _panelScale);
            foreach (Rect other in _controls.Values)
                Check(!other.Overlaps(pixels), "overlapping chart header controls " + label);
            Check(!_inset.Overlaps(pixels), "default inset covers chart header " + label);
            _controls.Add(label, pixels);
        }

        private bool Button(Rect area, string label, bool selected)
        {
            if (label == "") label = area.x == 3 ? "menu" : area.x == 29 ? "restart" : "chat";
            Text(area, label, Ink);
            return GUI.enabled && _click.HasValue && _controls[label].Contains(_click.Value);
        }

        private void Frame(Vector2 screen, string click = null)
        {
            _click = click == null ? (Vector2?)null : _controls[click].center;
            _controls.Clear();
            _panelScale = _ui.PanelScale(new Rect(Vector2.zero, screen));
            var area = ChartBarLayout.MapArea(screen, _panelScale, false);
            _inset = new ChartInset(true).Bounds(area.size, UiScale);
            _inset.position += area.position;
            Check(_inset.yMax <= area.yMax, "flight inset overlaps toolbar");
            DrawHeader(screen.x / _panelScale);
            Check(GUI.enabled && _controls.Count >= 5, "missing controls or leaked disabled state");
            foreach (Rect rect in _controls.Values)
                Check(rect.xMin >= 0 && rect.xMax <= screen.x + .01f, "header button escaped the viewport");
        }

        private void CheckLanguage(Vector2 screen)
        {
            int existingScale = _ui.Percent;
            Frame(screen, "中文");
            Check(_chinese && ChartTitle == "战术海图" && FlightTitle == "游戏视图" && InsetSwapText == "切换 ↗",
                "Chinese should be reflected in the inset immediately");
            Frame(screen);
            Check((_controls.ContainsKey("界面缩放") || screen.x / _panelScale < 499) && _controls.ContainsKey("游戏视图"), "Chinese header");
            Frame(screen, "English");
            Check(!_chinese && ChartTitle == "Tactical chart" && FlightTitle == "Flight view" && InsetSwapText == "Swap ↗",
                "English should be reflected in the inset immediately");
            Frame(screen);
            Check((_controls.ContainsKey("UI scale") || screen.x / _panelScale < 499) && _controls.ContainsKey("Flight view"), "English header");
            Check(_ui.Percent == existingScale, "Language change reset scale");
        }

        private void CheckToolbar(Vector2 screen)
        {
            float w = screen.x / _panelScale, h = screen.y / _panelScale;
            float height = ChartBarLayout.Height(w, false);
            var strip = new Rect(0,h-height,w,height);
            var bar = new ChartBarLayout(strip);
            var areas = new[] { bar.Salvo,bar.Radar,bar.Rules,bar.Inventory };
            for (int i=0; i<areas.Length; i++)
            {
                Check(areas[i].x >= 0 && areas[i].xMax <= w+.01f && areas[i].y >= strip.y && areas[i].yMax <= h+.01f, "toolbar clipped");
                for (int j=0; j<i; j++) Check(!areas[i].Overlaps(areas[j]), "toolbar overlaps");
            }
            if (w >= 1040) Check(bar.Capacity == 6, "full toolbar must have two rows and three columns");
            foreach (bool paged in new[] {false,true})
            for (int i=0; i<bar.Capacity; i++)
            {
                var row = bar.Slot(i,paged);
                Check(row.width >= 110 && row.x >= bar.Inventory.x && row.xMax <= bar.Inventory.xMax+.01f &&
                    row.yMax <= bar.Inventory.yMax+.01f, "item out of bounds");
                for (int j=0; j<i; j++) Check(!row.Overlaps(bar.Slot(j,paged)), "items overlap");
                var icon = new Rect(row.xMax-23, row.y, 23, row.height);
                foreach (float size in new[] {164f,196f})
                {
                    var tip = ChartBarLayout.Above(icon,308,size,w,strip.y-7);
                    Check(tip.y >= ChartBarLayout.Header && tip.yMax <= strip.y &&
                        tip.x <= icon.center.x && tip.xMax >= icon.center.x && tip.x >= 0 && tip.xMax <= w, "tooltip placement");
                }
            }
            var menu = ChartBarLayout.Above(bar.Salvo,192,182,w,strip.y);
            Check(menu.y >= ChartBarLayout.Header && menu.yMax <= strip.y && menu.x >= 0 && menu.xMax <= w, "menu placement");
            var view = new Rect(0,0,1000,700);
            foreach (float direction in new[] {-1f,1f})
            {
                var anchor = new Vector2(direction>0 ? 200 : 965,350);
                var tag = _ui.Label(view,anchor,16*UiScale,190*UiScale,new Vector2(direction,0),68*UiScale);
                Check(!tag.Contains(anchor+new Vector2(direction*36*UiScale,0)), "multiline name covers heading");
            }
        }

        private static void CheckInfo()
        {
            Check(ChartChat.Plain(@"\[ok\] <color=#306BBE><link=https://simpleplanes.com/>site</link></color>") ==
                "[ok] site", "chat should render native links as plain text");
            Check(ChartChat.Plain("a\nb\rc") == "a b c", "a preview must occupy one line");
            var view = new Rect(0,0,1280,650);
            var clock = new Rect(1076,0,204,40);
            var card = new Rect(8,6,270,81);
            foreach (var video in new [] {new Rect(5,322,490,322), new Rect(820,0,460,320), new Rect(770,0,510,630)})
            foreach (bool open in new [] {true, false})
            {
                Rect area = ChartChat.Bounds(view,clock,card,video,1,open,2);
                Check(!area.Overlaps(video) && !area.Overlaps(clock) && !area.Overlaps(card) &&
                    (!open || area.height >= 65), "chat must avoid floating panels");
            }
            Check(ChartChat.Bounds(view,clock,card,default,1,false,0).width == 0, "stale previews hidden");
            object a = new object(), b = new object();
            var hover = new ChartHover();
            Check(!hover.Ready(a,1) && !hover.Ready(a,1.199f) && hover.Ready(a,1.20f), "hover threshold");
            Check(!hover.Ready(b,1.21f) && hover.Ready(b,1.42f) && !hover.Ready(null,1.43f) &&
                !hover.Ready(b,1.44f), "item changes and exit restart hover");
            var stats = new ChartItemStats();
            stats.Clear();
            stats.Include(float.NaN, float.PositiveInfinity, 0);
            Check(stats.Range=="—" && stats.Speed=="—", "invalid data should not appear as zero");
            stats.Clear();
            stats.Include(1000,100,.1f);
            stats.Include(1000,100,.1f);
            Check(stats.Variants==1 && stats.Range=="1 km" && stats.Speed=="360 km/h", "single configuration");
            stats.Include(1000,100,.5f);
            Check(stats.Variants==2 && stats.Range=="1 km", "same display values, different configuration");
            stats.Include(2000,50,.1f);
            Check(stats.Variants==3 && stats.Range=="1 – 2 km" && stats.Speed=="180 – 360 km/h", "value ranges");
            Console.WriteLine("PASS toolbar layout, page slots, multiline labels, 200 ms hover, variants and unknown values");
        }

        private void CheckLayout(Vector2 screen)
        {
            var layout = new ChartInset();
            float s = UiScale;
            var initial = layout.Bounds(screen, s);
            if (initial.width > 200f)
            {
                layout.Drag(initial, InsetHandle.Bottom, new Vector2(0, -12), screen, s);
                Check(Mathf.Abs(layout.Bounds(screen, s).yMax - initial.yMax + 12f) <= 1f,
                    "resizing a narrow title changed the drag distance");
            }
            foreach (int widthChange in new[] { 0, -10000, 10000 })
            {
                var frame = layout.Bounds(screen, s);
                layout.Drag(frame, InsetHandle.Left, new Vector2(-widthChange, 0), screen, s);
                frame = layout.Bounds(screen, s);
                var content = ChartInset.Content(frame, s);
                var button = ChartInset.SwitchButton(frame, s);
                Check(frame.x >= 7 && frame.y >= 7 && frame.xMax <= screen.x - 7 && frame.yMax <= screen.y - 7,
                    "scaled inset escaped screen");
                Check(Math.Abs(content.height - content.width * 9f / 16f) <= .51f, "content aspect ratio changed");
                Check(ChartInset.Hit(frame, button.center, s) == InsetHandle.Switch &&
                    ChartInset.Hit(frame, content.center, s) == InsetHandle.None && !button.Overlaps(content),
                    "switch hit area or content overlap");
            }
            Check(_ui.Radius(false) == 16f * s && _ui.Radius(true) == 10f * s &&
                _ui.HitRadius(true) == 16f * s && _ui.HitRadius(false) == 22f * s, "scaled hit radius");
            var view = new Rect(Vector2.zero, screen);
            var map = new Rect(Vector2.zero, ChartBarLayout.MapArea(screen, _ui.PanelScale(view), false).size);
            float panel = _ui.PanelScale(map);
            var clock = new Rect(map.xMax - 204 * panel, 0, 204 * panel, 40 * panel);
            var card = new Rect(8 * panel, 6 * panel, Mathf.Min(270 * panel, clock.xMin - 16 * panel), 81 * panel);
            foreach (var inset in new[] { default(Rect), new ChartInset(true).Bounds(map.size, s), map })
            {
                var chat = ChartChat.Bounds(map, clock, card, inset, panel, true, 0);
                Check(chat.height >= 90 * panel && chat.width >= 160 * panel && chat.xMin >= 0 && chat.yMin >= 0 &&
                    chat.xMax <= map.xMax && chat.yMax <= map.yMax && !chat.Overlaps(clock) && !chat.Overlaps(card),
                    "open chat input clipped or covered other panels at " + screen + " scale " + s);
            }
            foreach (Vector2 point in new[] { Vector2.one, view.center, screen - Vector2.one })
            {
                Rect box = _ui.Label(view, point, _ui.Radius(false), 275f * s, Vector2.right);
                Check(box.xMin >= 0 && box.yMin >= 0 && box.xMax <= screen.x && box.yMax <= screen.y &&
                    box.width > 0 && !box.Contains(point), "label clipping or marker overlap");
            }
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private static void Test(string path)
        {
            foreach (var system in new[] { SystemLanguage.English, SystemLanguage.Chinese,
                SystemLanguage.ChineseSimplified, SystemLanguage.ChineseTraditional })
            {
                var fresh = new TacticalChart(path, system);
                Check(fresh._language.Value == ChartLanguage.English && fresh.ChartTitle == "Tactical chart" &&
                    fresh.InsetSwapText == "Swap ↗", "First install should use English on " + system);
                File.Delete(path);
            }
            var chart = new TacticalChart(path);
            Check(chart._ui.Percent == 100, "default UI scale");
            chart._language.Value = ChartLanguage.System;
            Check(new TacticalChart(path, SystemLanguage.ChineseTraditional)._chinese &&
                !new TacticalChart(path, SystemLanguage.English)._chinese, "Saved System setting should follow the device");
            var initial = new Vector2(1280, 720);
            chart.Frame(initial);
            chart.Frame(initial, "中文");
            Check(new TacticalChart(path)._chinese, "Chinese override should survive restart on an English device");
            chart.Frame(initial, "English");
            Check(!new TacticalChart(path, SystemLanguage.Chinese)._chinese, "English override should survive restart on a Chinese device");
            foreach (var screen in new[] { new Vector2(320,240), new Vector2(800,600), new Vector2(1280,720),
                new Vector2(1920,1080), new Vector2(2560,1600), new Vector2(3440,1440) })
            {
                chart.Frame(screen);
                chart.Frame(screen, "−");
                chart.Frame(screen);
                chart.Frame(screen, "−");
                Check(chart._ui.Percent == 75, "minimum UI scale");
                for (int expected = 75; expected <= 200; expected += 25)
                {
                    chart.Frame(screen);
                    Check(chart._ui.Percent == expected && chart._controls.ContainsKey(expected + "%"), "scale step");
                    chart.CheckLanguage(screen);
                    chart.CheckLayout(screen);
                    chart.CheckToolbar(screen);
                    chart.Frame(screen, "+");
                }
                Check(chart._ui.Percent == 200 && new TacticalChart(path)._ui.Percent == 200, "scale persistence");
                chart.Frame(screen, "200%");
                Check(chart._ui.Percent == 100, "percentage reset");
            }
            CheckInfo();
            chart.CheckFlightControls(initial);
            Console.WriteLine("PASS English on first install, saved System setting, English and Chinese switching, inset refresh and persistence");
            Console.WriteLine("PASS chart UI scale, header clicks, persistence, marker labels, inset resizing and hit tests at 6 scales and 6 screen sizes");
        }

        public static void Main(string[] args)
        {
            AppDomain.CurrentDomain.AssemblyResolve += (sender, e) => {
                foreach (var root in args)
                {
                    var file = Path.Combine(root, new AssemblyName(e.Name).Name + ".dll");
                    if (File.Exists(file)) return Assembly.LoadFrom(file);
                }
                return null;
            };
            var path = Path.Combine(Path.GetTempPath(), "sp2-chart-ui-" + Guid.NewGuid().ToString("N") + ".cfg");
            try { Test(path); }
            finally { File.Delete(path); }
        }
    }
}
