using BepInEx.Configuration;
using UnityEngine;

namespace SP2MissileOptimization.Map
{
    internal sealed partial class TacticalChart
    {
        private enum ChartLanguage { System, Chinese, English }
        private ConfigEntry<ChartLanguage> _language;
        private bool _systemChinese;
        private bool _chinese => _language.Value == ChartLanguage.Chinese ||
            (_language.Value == ChartLanguage.System && _systemChinese);
        private string Local(string chinese, string english) => _chinese ? chinese : english;
        private string ChartTitle => Local("战术海图", "Tactical chart");
        private string FlightTitle => Local("游戏视图", "Flight view");
        private string InsetSwapText => Local("切换 ↗", "Swap ↗");

        private void BindChartLanguage(ConfigFile config, SystemLanguage system)
        {
            _systemChinese = system == SystemLanguage.Chinese || system == SystemLanguage.ChineseSimplified ||
                system == SystemLanguage.ChineseTraditional;
            _language = config.Bind("Map", "Language", ChartLanguage.English,
                "The chart and inset start in English. Choose Chinese or English in the chart header. System follows the device language.");
        }

        private readonly ChartUiScale _ui;
        private float _panelScale = 1f;
        internal float UiScale => _ui.Scale;

        private void DrawHeader(float width)
        {
            float left = DrawFlightButtons();
            if (width >= 650)
            {
                Text(new Rect(left, 0, 115, 28), ChartTitle, Ink);
                left += 120f;
            }
            if (Button(new Rect(left, 2, 46, 24), "中文", _chinese)) _language.Value = ChartLanguage.Chinese;
            if (Button(new Rect(left + 49, 2, 66, 24), "English", !_chinese)) _language.Value = ChartLanguage.English;
            if (Button(new Rect(width - 98, 2, 94, 24), FlightTitle, false))
                SwapViews?.Invoke();
            float x = width - 226;
            if (x - 76 >= left + 115) Text(new Rect(x - 76, 0, 71, 28), Local("界面缩放", "UI scale"), Muted);
            int percent = _ui.Percent;
            bool enabled = GUI.enabled;
            try
            {
                GUI.enabled = enabled && percent > ChartUiScale.Minimum;
                if (Button(new Rect(x, 2, 28, 24), "−", false)) _ui.Percent = percent - ChartUiScale.Step;
                GUI.enabled = enabled;
                if (Button(new Rect(x + 31, 2, 52, 24), percent + "%", false)) _ui.Percent = 100;
                GUI.enabled = enabled && percent < ChartUiScale.Maximum;
                if (Button(new Rect(x + 86, 2, 28, 24), "+", false)) _ui.Percent = percent + ChartUiScale.Step;
            }
            finally { GUI.enabled = enabled; }
        }
    }

    internal sealed class ChartUiScale
    {
        internal const int Minimum = 75, Maximum = 200, Step = 25;
        private readonly ConfigEntry<int> _percent;

        internal ChartUiScale(ConfigFile config)
        {
            _percent = config.Bind("Map", "UiScalePercent", 100,
                "Tactical chart UI size in percent. The chart toolbar adjusts it from 75 to 200 in steps of 25.");
        }

        internal int Percent
        {
            get => Normalize(_percent.Value);
            set => _percent.Value = Normalize(value);
        }

        private static int Normalize(int value) => (Mathf.Clamp(value, Minimum, Maximum) + Step / 2) / Step * Step;
        internal float Scale => Percent * .01f;
        internal float Radius(bool compact) => (compact ? 10f : 16f) * Scale;
        internal float HitRadius(bool compact) => Radius(compact) + 6f * Scale;

        // Keep the action rows reachable on small screens without shrinking the requested map symbols.
        internal float PanelScale(Rect bounds) =>
            Mathf.Min(Scale, Mathf.Max(.75f, Mathf.Min(bounds.width / 640f, bounds.height / 310f)));

        internal static Rect Pixels(Rect r, float scale) => new Rect(r.position * scale, r.size * scale);

        internal Rect Label(Rect view, Vector2 point, float radius, float width, Vector2 direction, float labelHeight = 0)
        {
            float scale = Scale, gap = radius + 5f * scale;
            float height = Mathf.Min(view.height, labelHeight > 0 ? labelHeight : 20f * scale);
            bool left = point.x + gap + width > view.xMax && point.x > view.center.x;
            float available = (left ? point.x - view.xMin : view.xMax - point.x) - gap;
            width = Mathf.Min(width, Mathf.Max(0, available));
            float x = left ? point.x - gap - width : point.x + gap;
            float y = point.y - height * .5f;
            if ((left ? -direction.x : direction.x) > Mathf.Abs(direction.y))
            {
                float below = point.y + gap, above = point.y - gap - height;
                bool fitsBelow = below + height <= view.yMax;
                y = fitsBelow && (direction.y <= 0 || above < view.yMin) ? below : above;
            }
            return new Rect(Mathf.Clamp(x, view.xMin, view.xMax - width),
                Mathf.Clamp(y, view.yMin, view.yMax - height), width, height);
        }
    }
}
