using System;
using System.Collections.Generic;
using System.Reflection;
using Assets.Scripts;
using Assets.Scripts.Flight;
using Assets.Scripts.Flight.Combat;
using Assets.Scripts.Flight.WorldObjects.Combat.Targets;
using Assets.Scripts.Craft.Parts.Modifiers.Weapons;
using BepInEx.Configuration;
using HarmonyLib;
using UnityEngine;

namespace SP2MissileOptimization.Map
{
    internal sealed partial class TacticalChart : IDisposable
    {
        private readonly FlightSceneScript _scene;
        private readonly MapFlightData _data;
        private readonly List<MapContact> _contacts = new List<MapContact>();
        private readonly List<MapMissileGroup> _groups = new List<MapMissileGroup>();
        private readonly List<MapMountedMissile> _mounts = new List<MapMountedMissile>();
        private readonly ChartTracks _tracks = new ChartTracks();
        private static readonly FieldInfo ActiveMissile = typeof(MissileWeaponSystem)
            .GetField("_activeMissile", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly FieldInfo ThrustAxis = typeof(MissileScript)
            .GetField("_centerOfThrust", BindingFlags.Instance | BindingFlags.NonPublic);
        private TargetingSystem _radar;
        private TargetingSystem.TargetingSystemMode _mode;
        private Target _selected, _previousClick;
        private Vector3 _own, _centerOffset;
        private float _nextRefresh, _span = 24000f, _range;
        private int _panControl;
        private bool _selectingFromChart;
        private readonly ChartSalvoSize _salvo = new ChartSalvoSize();
        private static readonly int[] SalvoSizes = { 1, 2, 4, 8, 16 };

        internal event Action<Target> ObserveTarget;
        internal event Action<Target> TargetRemoved;
        internal event Action<Target, MissileWeaponSystem, int> ManualSalvo;
        internal event Action SwapViews;
        internal event Action<Rect, Vector3, float> DrawCoastline;

        internal TacticalChart(FlightSceneScript scene, ConfigFile config)
        {
            _ui = new ChartUiScale(config);
            BindChartLanguage(config, Application.systemLanguage);
            BindEngagementPreferences(config);
            _scene = scene;
            _data = new MapFlightData(scene);
            _data.TargetUnregistered += OnTargetRemoved;
            ChartWeaponSelectionPatch.Selected += OnNativeWeaponSelected;
        }

        private void OnTargetRemoved(Target target)
        {
            _tracks.Lose(target, Time.unscaledTime);
            TargetRemoved?.Invoke(target);
        }

        public void Dispose()
        {
            CloseChat();
            CancelPan();
            ChartWeaponSelectionPatch.Selected -= OnNativeWeaponSelected;
            _data.TargetUnregistered -= OnTargetRemoved;
            _data.Dispose();
            DisposeClock();
            if (_infoRing != null) UnityEngine.Object.Destroy(_infoRing);
            if (_font != null) UnityEngine.Object.Destroy(_font);
        }

        internal void CancelPan()
        {
            if (_panControl != 0 && GUIUtility.hotControl == _panControl) GUIUtility.hotControl = 0;
            _panControl = 0;
            _previousClick = null;
            CancelPodDrag();
            _restartOpen = false;
            ResetToolbar();
        }

        internal void Refresh()
        {
            float now = Time.unscaledTime;
            if (now < _nextRefresh) return;
            _nextRefresh = now + 0.08f;
            var aircraft = _scene.LocalPlayer?.Aircraft;
            var radar = aircraft != null ? aircraft.TargetingSystem : null;
            bool changedFilter = radar != null && ReferenceEquals(_radar, radar) && _mode != radar.Mode;
            if (!ReferenceEquals(radar, _radar))
            {
                _selected = _previousClick = null;
                CancelPan();
                _page = 0;
                _salvo.Sync(null, true);
                _centerOffset = Vector3.zero;
            }
            _radar = radar;
            if (_radar != null)
            {
                _mode = _radar.Mode;
                _own = Utility.ConvertFloatingOriginToAbsolutePosition(aircraft.Position);
            }
            _data.ReadContacts(_contacts);
            _tracks.Begin();
            foreach (MapContact contact in _contacts)
            {
                var marker = contact.Instance as EnemyWeaponMissileTarget;
                var missile = marker?.Missile;
                Target linked = MapFlightData.LocalLink(missile, _radar);
                var heading = missile != null ? ThrustAxis?.GetValue(missile) as Transform :
                    contact.Instance.Player?.Aircraft?.MainCockpit?.transform;
                _tracks.See(contact, heading != null ? heading.forward : contact.Instance.Velocity, linked);
            }
            _tracks.Finish(now, changedFilter);
            if (_tracks.Find(_selected) == null) _selected = null;
            _data.ReadInventory(_groups, _mounts);
            _itemDirty = true;
            _salvo.Sync(_radar?.SelectedWeaponSystem);
            var group = _radar?.SelectedWeaponSystem as MissileWeaponSystem;
            var current = group != null ? ActiveMissile?.GetValue(group) as MissileScript : null;
            _range = current != null ? current.MaxRange : 0;
        }

        internal void Draw(Rect rect, bool compact)
        {
            if (rect.width < 80 || rect.height < 55) return;
            EnsureStyles(UiScale);
            Color oldColor = GUI.color;
            GUI.BeginGroup(rect);
            try
            {
                GUI.color = Color.white;
                float panel = _ui.PanelScale(rect);
                float top = compact ? 0 : ChartBarLayout.Header * panel;
                float bottom = compact ? 0 : ChartBarLayout.Height(rect.width / panel, _editingEngagement) * panel;
                var bounds = new Rect(0, 0, rect.width, rect.height);
                Fill(bounds, PanelColor);
                var sea = new Rect(0, top, rect.width, rect.height - top - bottom);
                if (!compact)
                {
                    DismissMenuOutside(sea.yMax);
                    DismissRestartOutside(panel);
                }
                DrawSea(sea, compact, rect.position + sea.position);
                if (!compact)
                {
                    // Only the panels use layout units. The map and pointer stay in screen pixels.
                    _panelScale = panel;
                    EnsureStyles(panel);
                    DrawControls(new Rect(0, sea.yMax / panel, rect.width / panel, bottom / panel));
                    DrawHeader(rect.width / panel);
                    DrawBearing(rect.width / panel);
                }
                if (Event.current.type == EventType.Repaint)
                {
                    Line(new Vector2(0, top - 1), new Vector2(rect.width, top - 1), GridColor);
                    Outline(bounds, GridColor);
                }
            }
            finally { _panelScale = 1f; GUI.EndGroup(); GUI.color = oldColor; }
        }

        private void DrawSea(Rect bounds, bool compact, Vector2 origin)
        {
            GUI.BeginGroup(bounds);
            try
            {
                Rect view = new Rect(0, 0, bounds.width, bounds.height);
                Vector3 center = _own + _centerOffset;
                float mpp = _span / view.height;
                Vector2 own = ChartProjection.Point(_own, center, view.center, mpp);
                Vector2 pointer = Event.current.mousePosition;
                bool covered = !compact && (OverlayOpen || InsetUnderPointer || ClockBounds(view).Contains(pointer)
                    || ChatUnderPointer
                    || _selected != null && SelectionRect(view).Contains(pointer));
                covered |= HandlePodInput(view, center, mpp, compact, covered);
                var hover = !covered && view.Contains(Event.current.mousePosition)
                    ? Hit(Event.current.mousePosition, center, view.center, mpp, compact) : null;
                if (Event.current.type == EventType.Repaint)
                {
                    UpdateReadout();
                    Fill(view, SeaColor);
                    DrawCoastline?.Invoke(view, center, mpp);
                    DrawGrid(view, center, mpp);
                    // Project off-screen contacts too. A visible line can cross either edge.
                    for (int i = _tracks.Ordered.Count - 1; i >= 0; --i)
                    {
                        var track = _tracks.Ordered[i];
                        track.Project(center, view.center, mpp);
                        if (!track.Lost && view.Contains(track.ChartPoint)) DrawHeading(track, compact);
                    }
                    DrawLinks(view, origin);
                    if (hover != null && !hover.Lost && _range > 0)
                        Circle(own, ChartProjection.HorizontalRange(_range, hover.Contact.WorldPosition - _own) / mpp, view);
                    for (int i = _tracks.Ordered.Count - 1; i >= 0; --i)
                    {
                        var track = _tracks.Ordered[i];
                        var p = track.ChartPoint;
                        if (view.Contains(p)) DrawSymbol(view, track, p, compact);
                    }
                    if (_radar != null && view.Contains(own)) DrawOwn(view, own, compact);
                    DrawPods(view, center, mpp, compact);
                    DrawScale(view, mpp, compact);
                }
                HandleNavigation(view, hover, own, mpp, compact, covered);
                if (!compact)
                {
                    bool enabled = GUI.enabled;
                    try
                    {
                        GUI.enabled = enabled && !OverlayOpen && !InsetUnderPointer;
                        if (_selected != null) DrawSelection(view);
                        DrawClock(view);
                    }
                    finally { GUI.enabled = enabled; }
                }
            }
            finally { GUI.EndGroup(); }
        }

        private ChartTrack Hit(Vector2 mouse, Vector3 center, Vector2 half, float mpp, bool compact)
        {
            ChartTrack nearest = null;
            float radius = _ui.HitRadius(compact);
            float limit = radius * radius;
            foreach (ChartTrack track in _tracks.Ordered)
            {
                Vector2 p = ChartProjection.Point(track.Contact.WorldPosition, center, half, mpp);
                float distance = (p - mouse).sqrMagnitude;
                if (distance >= limit) continue;
                nearest = track;
                limit = distance;
            }
            return nearest;
        }

        private void HandleNavigation(Rect view, ChartTrack hover, Vector2 own, float mpp, bool compact, bool covered)
        {
            Event e = Event.current;
            int control = GUIUtility.GetControlID(FocusType.Passive);
            if (GUIUtility.hotControl == control && e.type == EventType.MouseUp)
            {
                GUIUtility.hotControl = 0;
                _panControl = 0;
                e.Use();
                return;
            }
            if (_panControl == control && GUIUtility.hotControl == control && e.type == EventType.MouseDrag)
            {
                _centerOffset += new Vector3(-e.delta.x, 0, e.delta.y) * mpp;
                e.Use();
                return;
            }
            if (covered || !view.Contains(e.mousePosition)) return;
            if (e.type == EventType.ScrollWheel)
            {
                float nextSpan = Mathf.Clamp(_span * Mathf.Pow(1.16f, Mathf.Clamp(e.delta.y, -6, 6)), 400f, 400000f);
                Vector2 cursor = e.mousePosition - view.center;
                _centerOffset += new Vector3(cursor.x, 0, -cursor.y) * (mpp - nextSpan / view.height);
                _span = nextSpan;
                e.Use();
            }
            else if (e.type == EventType.MouseDown && e.button == 1)
            {
                if (hover != null && !hover.Lost && _radar?.SelectedWeaponSystem is MissileWeaponSystem weapon)
                    ManualSalvo?.Invoke(hover.Contact.Instance, weapon, _salvo.Count);
                e.Use();
            }
            else if (e.type == EventType.MouseDown && e.button == 0)
            {
                Target target = hover?.Contact.Instance;
                _selected = target;
                if (target != null && !hover.Lost && _radar != null && _radar.CurrentTarget != target)
                {
                    foreach (TrackedTarget item in _radar.Targets)
                    {
                        if (item.Target != target || !item.IsTracking || !target.Visible || target.IsDead) continue;
                        _radar.CurrentTarget = target;
                        break;
                    }
                }
                if (e.clickCount == 2 && _previousClick == target)
                {
                    if (target == null && (own - e.mousePosition).magnitude < _ui.HitRadius(compact) && _radar?.Aircraft.Target != null)
                        ObserveTarget?.Invoke(_radar.Aircraft.Target);
                    else if (target == null) SwapViews?.Invoke();
                    else if (!hover.Lost) ObserveTarget?.Invoke(target);
                }
                else if (target == null)
                {
                    GUIUtility.hotControl = control;
                    _panControl = control;
                }
                _previousClick = target;
                e.Use();
            }
        }

        private void DrawRadarButton(Rect r, string title, TargetingSystem.TargetingSystemMode mode)
        {
            if (Button(r, title, _radar != null && _mode == mode) && _radar != null && _radar.Mode != mode)
            {
                _radar.Mode = mode;
                _nextRefresh = 0f;
            }
        }

        private void SelectGroup(MissileWeaponSystem group)
        {
            if (_radar == null || _radar.Mode == TargetingSystem.TargetingSystemMode.Off) return;
            _selectingFromChart = true;
            try
            {
                if ((_radar.WeaponFunction & group.WeaponFunction) == 0)
                    _radar.Mode = (group.WeaponFunction & WeaponFunction.AirToAir) != 0
                        ? TargetingSystem.TargetingSystemMode.AirToAir : TargetingSystem.TargetingSystemMode.AirToGround;
                _radar.SelectWeaponSystem(group);
                _salvo.ChosenOnMap(_radar.SelectedWeaponSystem);
            }
            finally { _selectingFromChart = false; }
            _nextRefresh = 0f;
        }

        private void OnNativeWeaponSelected(TargetingSystem system)
        {
            if (!_selectingFromChart && ReferenceEquals(system, _radar))
            {
                _salvo.Sync(system.SelectedWeaponSystem, true);
                _followSelection = true;
                _nextRefresh = 0f;
            }
        }

    }

    [HarmonyPatch(typeof(TargetingSystem), nameof(TargetingSystem.SelectWeaponSystem))]
    internal static class ChartWeaponSelectionPatch
    {
        internal static event Action<TargetingSystem> Selected;
        private static void Postfix(TargetingSystem __instance) => Selected?.Invoke(__instance);
    }
}
