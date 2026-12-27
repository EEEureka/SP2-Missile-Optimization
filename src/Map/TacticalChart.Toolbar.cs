using Assets.Scripts.Flight.Combat;
using UnityEngine;

namespace SP2MissileOptimization.Map
{
    internal sealed partial class TacticalChart
    {
        private readonly ChartHover _hover = new ChartHover();
        private readonly ChartItemStats _stats = new ChartItemStats();
        private int _page;
        private bool _itemDirty, _itemChinese, _lowerRow, _toolbar, _followSelection = true;
        private Texture2D _infoRing;
        private MissileWeaponSystem _shownItem;
        private string _itemRange, _itemSpeed, _itemCount, _itemVariants;
        private Rect _popup, _anchor;
        private float _overlayScale;
        private string _vessel, _speed, _heading, _height;
        private string VesselName => _vessel ?? Local("本机", "Own aircraft");
        private float _yaw, _nextReadout;
        internal bool InsetUnderPointer { get; set; }
        internal bool MenuOpen { get; private set; }

        internal Rect MapArea(Vector2 screen) =>
            ChartBarLayout.MapArea(screen, _ui.PanelScale(new Rect(Vector2.zero, screen)), _editingEngagement);

        private void ResetToolbar()
        {
            MenuOpen = false;
            _shownItem = null;
            _hover.Ready(null, 0);
        }

        private void DismissMenuOutside(float bottom)
        {
            if (!MenuOpen) return;
            Event e = Event.current;
            if (e.type == EventType.KeyDown && e.keyCode == KeyCode.Escape ||
                e.type == EventType.MouseDown && e.mousePosition.y < bottom &&
                !ChartUiScale.Pixels(_popup, _overlayScale).Contains(e.mousePosition))
            {
                MenuOpen = false;
                e.Use();
            }
        }

        private void DrawControls(Rect strip)
        {
            _overlayScale = _panelScale;
            var bar = new ChartBarLayout(strip);
            Fill(ChartUiScale.Pixels(strip, _panelScale), BarColor);
            bool editing = _editingEngagement;
            _toolbar = !editing;
            try
            {
                if (DrawEngagementControls(editing ? strip : bar.Rules) || editing)
                {
                    ResetToolbar();
                    return;
                }
                DrawReadout(bar);
                DrawShelf(bar);
                DrawModes(bar.Radar);
                if (Button(bar.Salvo, Local("齐射 ", "Salvo ") + _salvo.Count + "× ▾", true))
                {
                    MenuOpen = !MenuOpen;
                    _shownItem = null;
                }
                if (MenuOpen)
                    _popup = ChartBarLayout.Above(bar.Salvo, 192, 182, strip.width, strip.y);
            }
            finally { _toolbar = false; }
        }

        private void DrawModes(Rect area)
        {
            if (area.width > 200)
            {
                Text(new Rect(area.x, area.y, 74, area.height), Local("搜索雷达", "Radar"), Muted);
                area.xMin += 70;
            }
            float w = (area.width - 59) / 2;
            DrawRadarButton(new Rect(area.x, area.y, w, area.height), Local("对空", "Air"), TargetingSystem.TargetingSystemMode.AirToAir);
            DrawRadarButton(new Rect(area.x+w, area.y, w, area.height), Local("对地", "Surf"), TargetingSystem.TargetingSystemMode.AirToGround);
            DrawRadarButton(new Rect(area.x+2*w, area.y, 59, area.height), "EMCON", TargetingSystem.TargetingSystemMode.Off);
        }

        private void DrawReadout(ChartBarLayout bar)
        {
            if (Event.current.type != EventType.Repaint) return;
            float space = bar.Inventory.x - 16;
            var aircraft = _scene.LocalPlayer?.Aircraft;
            if (aircraft == null || space < 76) return;
            float y = bar.Inventory.center.y - 12;
            Text(new Rect(9, y, Mathf.Min(152, space), 24), VesselName, Ink, true);
            if (space >= 290) Text(new Rect(165, y, 128, 24), Local("航速  ", "Speed  ") + _speed, Ink);
            if (space >= 413) Text(new Rect(305, y, 114, 24), Local("航向  ", "Course  ") + _heading, Ink);
            if (space >= 542) Text(new Rect(423, y, 124, 24), Local("高度  ", "Alt  ") + _height, Ink);
        }

        private void UpdateReadout()
        {
            float now = Time.unscaledTime;
            var craft = _scene.LocalPlayer?.Aircraft;
            if (craft == null || now < _nextReadout) return;
            _nextReadout = now + .15f;
            _vessel = craft.Aircraft?.Name;
            _speed = (craft.Velocity.magnitude * 3.6f).ToString("0.#") + " km/h";
            _height = Mathf.RoundToInt(craft.Altitude) + " m";
            var cockpit = craft.MainCockpit;
            if (cockpit != null && cockpit.Body != null) _yaw = cockpit.Body.transform.eulerAngles.y;
            _heading = (Mathf.RoundToInt(_yaw) % 360).ToString("000") + "°";
        }

        private void DrawShelf(ChartBarLayout bar)
        {
            var list = bar.Inventory;
            int pages = Mathf.Max(1, (_groups.Count + bar.Capacity - 1) / bar.Capacity);
            if (_followSelection)
            {
                _followSelection = false;
                for (int i = 0; i < _groups.Count; ++i)
                    if (_groups[i].Group == _radar?.SelectedWeaponSystem) { _page = i / bar.Capacity; break; }
            }
            _page = Mathf.Clamp(_page, 0, pages - 1);
            if (pages > 1)
            {
                if (Button(new Rect(list.x, list.y, 19, list.height), "‹", false)) _page = (_page + pages - 1) % pages;
                if (Button(new Rect(list.xMax - 19, list.y, 19, list.height), "›", false)) _page = (_page + 1) % pages;
                var e = Event.current;
                if (e.type == EventType.ScrollWheel && ChartUiScale.Pixels(list, _panelScale).Contains(e.mousePosition))
                {
                    _page = Mathf.Clamp(_page + (e.delta.y > 0 ? 1 : -1), 0, pages - 1);
                    e.Use();
                }
            }
            if (_groups.Count == 0) Text(list, Local("无已激活导弹", "No active missiles"), Muted);
            int over = -1;
            int offset = _page * bar.Capacity;
            for (int slot = 0; slot < bar.Capacity && offset + slot < _groups.Count; ++slot)
            {
                var item = _groups[offset + slot];
                Rect row = bar.Slot(slot, pages > 1);
                Rect info = new Rect(row.xMax - 23, row.y, 23, row.height);
                row.xMax = info.x;
                bool selected = _radar?.SelectedWeaponSystem == item.Group;
                bool hover = !MenuOpen && ChartUiScale.Pixels(info, _panelScale).Contains(Event.current.mousePosition);
                if (hover)
                {
                    _anchor = info;
                    over = offset + slot;
                    _lowerRow = slot % 2 != 0;
                }
                bool enabled = _radar != null && _mode != TargetingSystem.TargetingSystemMode.Off;
                Rect pixels = ChartUiScale.Pixels(row, _panelScale);
                if (enabled && GUI.Button(pixels, GUIContent.none, GUIStyle.none))
                {
                    MenuOpen = false;
                    SelectGroup(item.Group);
                }
                if (Event.current.type != EventType.Repaint) continue;
                if (hover || enabled && pixels.Contains(Event.current.mousePosition))
                {
                    Fill(pixels, HoverColor);
                    Fill(new Rect(pixels.x, pixels.y, 2, pixels.height), InfoColor);
                }
                LabelAligned(new Rect(row.x, row.y, 33, row.height), item.MountedCount.ToString(), Ink, TextAnchor.MiddleRight);
                Text(new Rect(row.x+39, row.y, row.width-39, row.height), item.Group.WeaponPartName,
                    selected ? Amber : hover ? Ink : Muted);
                InfoIcon(info, hover);
            }
            if (Event.current.type != EventType.Repaint) return;
            var group = over < 0 ? null : _groups[over].Group;
            if (!_hover.Ready(group, Time.unscaledTime))
            {
                _shownItem = null;
                return;
            }
            var current = _groups[over];
            if (_itemDirty || _shownItem != group || _itemChinese != _chinese)
            {
                _itemChinese = _chinese;
                _shownItem = group;
                _stats.Clear();
                for (int i = 0; i < current.MountedCount; ++i)
                {
                    var entry = _mounts[current.FirstMissile + i];
                    var item = entry.Instance;
                    if (item == null || item.Modifier == null) continue;
                    _stats.Include(item.Modifier.MaxRange, item.Modifier.MaxSpeed, entry.FireDelay);
                }
                _itemRange = _stats.Range;
                _itemSpeed = _stats.Speed;
                _itemCount = current.MountedCount + Local(" 枚", "");
                _itemVariants = _stats.Variants + Local(" 种", "");
                _itemDirty = false;
            }
            _popup = ChartBarLayout.Above(_anchor, 308, _stats.Variants > 1 ? 196 : 164,
                bar.Strip.width, bar.Strip.y - (_lowerRow ? 0 : 7));
        }

        // Render above a moved inset without changing its camera texture or the active selection.
        internal void DrawOverlay()
        {
            if (!OverlayOpen && (_shownItem == null || Event.current.type != EventType.Repaint)) return;
            _panelScale = _overlayScale;
            Color saved = GUI.color;
            try
            {
                GUI.color = Color.white;
                EnsureStyles(_panelScale);
                if (_restartOpen) { DrawRestart(); return; }
                Rect pixels = ChartUiScale.Pixels(_popup, _panelScale);
                Fill(new Rect(pixels.x+2, pixels.y+3, pixels.width, pixels.height), new Color32(0,0,0,60));
                Fill(pixels, BarColor);
                Fill(ChartUiScale.Pixels(new Rect(_popup.x, _popup.y, _popup.width, 34), _panelScale), PanelColor);
                Outline(pixels, PanelColor);
                if (MenuOpen) DrawSizeMenu();
                else DrawItemCard();
            }
            finally { _panelScale = 1; GUI.color = saved; }
        }

        private void DrawSizeMenu()
        {
            var r = _popup;
            Text(new Rect(r.x+11, r.y, r.width-45, 34), Local("齐射数量", "Salvo size"), Ink, true);
            if (Button(new Rect(r.xMax-30, r.y+3, 27, 27), "×", false)) MenuOpen = false;
            for (int i=0; i<SalvoSizes.Length; ++i)
            {
                int size = SalvoSizes[i];
                if (!Button(new Rect(r.x+6,r.y+37+28*i,r.width-12,26), size+Local(" 发", "×"), _salvo.Count == size)) continue;
                _salvo.Count = size;
                MenuOpen = false;
            }
        }

        private void DrawItemCard()
        {
            Rect r = _popup;
            InfoIcon(new Rect(r.x+7, r.y+6, 22, 22), false);
            Text(new Rect(r.x+35, r.y, r.width-148, 34), _shownItem.WeaponPartName, Ink, true);
            LabelAligned(new Rect(r.xMax-112,r.y,100,34), Local("武器信息","Weapon info"), Muted, TextAnchor.MiddleRight);
            string kind = _shownItem.WeaponFunction == WeaponFunction.MultiRole ? Local("多用途导弹", "Multi-role") :
                _shownItem.WeaponFunction == WeaponFunction.AirToAir ? Local("对空导弹", "Air-to-air") : Local("对地导弹", "Air-to-ground");
            InfoRow(0, Local("武器类型", "Type"), kind);
            InfoRow(1, Local("标称射程", "Range"), _itemRange);
            InfoRow(2, Local("预计最高速度", "Est. top speed"), _itemSpeed);
            InfoRow(3, Local("剩余数量", "Remaining"), _itemCount);
            if (_stats.Variants > 1)
            {
                Fill(ChartUiScale.Pixels(new Rect(r.x+12,r.y+159,r.width-24,1),_panelScale),GridColor);
                InfoRow(4, Local("同名配置", "Variants"), _itemVariants);
            }
            if (!_lowerRow)
            {
                Vector2 tip = new Vector2(_anchor.center.x, r.yMax);
                for (int i=0; i<8; i++)
                    Fill(ChartUiScale.Pixels(new Rect(tip.x-8+i,tip.y+i-1,16-2*i,1.5f), _panelScale), BarColor);
            }
        }

        private void InfoRow(int i, string label, string value)
        {
            float y = _popup.y + 41 + i * 28 + (i == 4 ? 10 : 0);
            Text(new Rect(_popup.x+13, y, 112, 28), label, Muted);
            LabelAligned(new Rect(_popup.x+125, y, _popup.width-138,28),value,i == 4 ? Amber : Ink,TextAnchor.MiddleRight);
        }

        private void InfoIcon(Rect box, bool hover)
        {
            Rect px = ChartUiScale.Pixels(box,_panelScale);
            if (hover) Fill(px, HoverColor);
            Vector2 p = px.center;
            float radius = 7 * _panelScale;
            // Reuse one ring for every icon instead of rotating a texture for every arc segment.
            if (_infoRing == null)
            {
                const int n = 40;
                _infoRing = new Texture2D(n, n, TextureFormat.RGBA32, true)
                { name = "Chart information ring", wrapMode = TextureWrapMode.Clamp, hideFlags = HideFlags.HideAndDontSave };
                var pixels = new Color32[n*n];
                for (int y = 0; y < n; y++)
                for (int x = 0; x < n; x++)
                {
                    float d = new Vector2(x - 19.5f, y - 19.5f).magnitude;
                    float coverage = Mathf.Clamp01(1.9f - Mathf.Abs(d - 18f));
                    pixels[y*n+x] = new Color32(255,255,255,(byte)(coverage * 255));
                }
                _infoRing.SetPixels32(pixels);
                _infoRing.Apply(true,true);
            }
            var color = hover ? (Color)new Color32(114,198,255,255) : InfoColor;
            Color saved = GUI.color;
            GUI.color = color;
            GUI.DrawTexture(new Rect(p.x-radius,p.y-radius,radius*2,radius*2), _infoRing);
            GUI.color = saved;
            LabelAligned(box, "i", color, TextAnchor.MiddleCenter);
        }
    }
}
