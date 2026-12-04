using BepInEx.Configuration;
using UnityEngine;

namespace SP2MissileSmoke
{
    internal sealed class MachDiamondSettings
    {
        private const string Section = "MachDiamonds";
        internal static MachDiamondSettings Instance { get; private set; }

        private readonly ConfigFile _config;
        private readonly ConfigEntry<float> _width, _length, _fixedLength, _hue, _saturation, _brightness;
        private readonly ConfigEntry<bool> _useFixedLength;
        private readonly ConfigEntry<int> _cells;
        internal readonly ConfigEntry<KeyboardShortcut> Shortcut;
        internal float Width, Length, FixedLength, Hue, Saturation, Brightness;
        internal bool UseFixedLength;
        internal int Cells;

        private MachDiamondSettings(ConfigFile config)
        {
            _config = config;
            _width = Bind("WidthMultiplier", 1f, 0.25f, 3f, "以弹径为基准的尾焰粗细倍率。");
            _length = Bind("LengthMultiplier", 1f, MachDiamondProfile.MinLengthMultiplier, MachDiamondProfile.MaxLengthMultiplier,
                "自动计算后再应用的尾焰长度倍率。");
            _useFixedLength = config.Bind(Section, "UseFixedLength", false, "使用以米为单位的固定尾焰长度。");
            _fixedLength = Bind("FixedLengthMeters", 6f, MachDiamondProfile.MinLength, MachDiamondProfile.MaxLength,
                "固定长度模式的尾焰长度，单位为米。");
            _hue = Bind("HueShift", 0f, 0f, 360f, "相对原色偏移的色相角度。");
            _saturation = Bind("Saturation", 1f, 0f, 1f, "尾焰颜色饱和度，0 为白色。");
            _brightness = Bind("Brightness", 1f, 0.25f, 2.5f, "尾焰发光亮度倍率。");
            _cells = config.Bind(Section, "CellCount", 0, new ConfigDescription("手动环数，0 为自动。",
                new AcceptableValueRange<int>(0, MachDiamondProfile.MaxCells)));
            Shortcut = config.Bind("Input", "MachDiamondMenu", new KeyboardShortcut(KeyCode.F7), "打开或关闭独立马赫环菜单。");
            Load();
        }

        internal static void BindConfig(ConfigFile config) => Instance = new MachDiamondSettings(config);

        internal static void Shutdown() => Instance = null;

        internal void Reset()
        {
            Width = Length = Saturation = Brightness = 1f;
            FixedLength = 6f;
            UseFixedLength = false;
            Hue = 0f;
            Cells = 0;
        }

        private void Load()
        {
            Width = Read(_width);
            Length = Read(_length);
            FixedLength = Read(_fixedLength);
            UseFixedLength = _useFixedLength.Value;
            Hue = Read(_hue);
            Saturation = Read(_saturation);
            Brightness = Read(_brightness);
            Cells = _cells.Value;
        }

        internal void Save()
        {
            bool saveOnChange = _config.SaveOnConfigSet;
            _config.SaveOnConfigSet = false;
            try
            {
                _width.Value = Width;
                _length.Value = Length;
                _fixedLength.Value = FixedLength;
                _useFixedLength.Value = UseFixedLength;
                _hue.Value = Hue;
                _saturation.Value = Saturation;
                _brightness.Value = Brightness;
                _cells.Value = Cells;
                _config.Save();
            }
            finally { _config.SaveOnConfigSet = saveOnChange; }
        }

        private ConfigEntry<float> Bind(string key, float defaultValue, float min, float max, string text) =>
            _config.Bind(Section, key, defaultValue, new ConfigDescription(text, new AcceptableValueRange<float>(min, max)));

        private static float Read(ConfigEntry<float> entry) => float.IsNaN(entry.Value) ? (float)entry.DefaultValue : entry.Value;
    }
}
