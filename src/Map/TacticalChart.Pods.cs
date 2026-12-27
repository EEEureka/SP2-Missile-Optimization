using System.Collections.Generic;
using Assets.Scripts;
using Assets.Scripts.Craft.Parts.Modifiers;
using Assets.Scripts.Flight.Combat;
using UnityEngine;

namespace SP2MissileOptimization.Map
{
    internal sealed partial class TacticalChart
    {
        private struct PodMark
        {
            internal LaserTarget Target;
            internal Vector2 Point;
            internal Rect Badge;
            internal string Name;
        }

        private enum PodDrop { Valid, OutOfRange, Obstructed }

        private readonly List<PodMark> _podMarks = new List<PodMark>();
        private readonly Dictionary<int, string> _podNames = new Dictionary<int, string>();
        private TargetingSystem _podRadar;
        private LaserTarget _pressedPod;
        private int _podControl;
        private Vector2 _podPress;
        private bool _podMoved, _podOverMap, _pressedPodAvailable;
        private static readonly Color PodGold = new Color32(255, 208, 70, 255);
        private static readonly Color PodRed = new Color32(235, 65, 53, 255);

        private void CancelPodDrag()
        {
            if (_podControl != 0 && GUIUtility.hotControl == _podControl) GUIUtility.hotControl = 0;
            _podControl = 0;
            _pressedPod = null;
            _podMoved = false;
        }

        private bool LocalPod(LaserTarget target)
        {
            var pod = target.TargetingPod;
            return !target.IsDead && target.Visible && pod != null && pod.IsActive && pod.Target == target &&
                pod.PartScript != null && pod.PartScript.ConnectedToMainCockpit && pod.PartScript.Aircraft == _radar.Aircraft &&
                pod.Data != null && pod.Data.MaxDistance > 0f && !float.IsInfinity(pod.Data.MaxDistance);
        }

        // Aircraft.TargetingPod only exposes one device. Each active pod registers
        // its own laser on the local radar, even when two spots coincide.
        private void LayoutPods(Rect view, Vector3 center, float mpp, bool compact)
        {
            _podMarks.Clear();
            _pressedPodAvailable = false;
            if (_podRadar != _radar)
            {
                _podRadar = _radar;
                _podNames.Clear();
            }
            if (_radar == null || !_radar.Active || _radar.Mode != TargetingSystem.TargetingSystemMode.AirToGround ||
                _radar.Aircraft == null || _scene.LocalPlayer?.Aircraft != _radar.Aircraft) return;

            foreach (var track in _radar.Targets)
            {
                if (!(track.Target is LaserTarget target) || !LocalPod(target)) continue;
                if (_pressedPod == target) _pressedPodAvailable = true;
                int id = target.TargetingPod.PartScript.Part.Id;
                if (!_podNames.TryGetValue(id, out string name)) _podNames[id] = name = "L" + (_podNames.Count + 1);
                // A ray pointing into the sky ends at MaxDistance without a fix.
                // Offer a drag handle at the aircraft instead of plotting that endpoint.
                if (compact && !target.IsActive) continue;
                Vector3 world = target.IsActive ? Utility.ConvertFloatingOriginToAbsolutePosition(target.Position) : _own;
                Vector2 point = ChartProjection.Point(world, center, view.center, mpp);
                if (!view.Contains(point)) continue;
                _podMarks.Add(new PodMark { Target = target, Point = point, Name = name });
            }
            for (int i = 0; i < _podMarks.Count; i++)
            {
                var mark = _podMarks[i];
                mark.Badge = PodBadge(view, mark, compact);
                _podMarks[i] = mark;
            }
        }

        // Place badges after projection so one handle cannot cover another spot.
        private Rect PodBadge(Rect view, PodMark mark, bool compact)
        {
            float s = UiScale;
            float width = (mark.Name.Length * 10 + (mark.Target.IsActive ? 10 : 28)) * s;
            float gap = _ui.Radius(compact) + 7 * s;
            var p = mark.Point;
            float top = Mathf.Clamp(p.y - 10 * s, view.yMin, view.yMax - 20 * s);
            for (int row = 0; row <= _podMarks.Count * 4; row++)
            {
                float y = top + ((row + 1) / 2) * (row % 2 == 1 ? -22 : 22) * s;
                if (y < view.yMin || y + 20 * s > view.yMax) continue;
                for (int side = 0; side < 2; side++)
                {
                    var box = new Rect(side == 0 ? p.x - gap - width : p.x + gap, y, width, 20 * s);
                    if (box.xMin < view.xMin || box.xMax > view.xMax) continue;
                    if (!PodBadgeBlocked(box, 13 * s)) return box;
                }
            }
            return new Rect(Mathf.Clamp(p.x - gap - width, view.xMin, view.xMax - width), top, width, 20 * s);
        }

        private bool PodBadgeBlocked(Rect box, float margin)
        {
            foreach (var mark in _podMarks)
            {
                var p = mark.Point;
                if (box.Overlaps(mark.Badge) || box.Overlaps(new Rect(p.x - margin, p.y - margin, margin * 2, margin * 2)))
                    return true;
            }
            return false;
        }

        private LaserTarget HitPod(Vector2 mouse, Vector3 center, Vector2 half, float mpp)
        {
            foreach (var mark in _podMarks)
                if (mark.Badge.Contains(mouse)) return mark.Target;
            // Keep an overlapping player selectable. The numbered badges remain draggable.
            float radius = 13 * UiScale;
            foreach (var mark in _podMarks)
                if (mark.Target.IsActive && (mouse - mark.Point).sqrMagnitude <= radius * radius)
                    return Hit(mouse, center, half, mpp, false) == null ? mark.Target : null;
            return null;
        }

        private bool HandlePodInput(Rect view, Vector3 center, float mpp, bool compact, bool covered)
        {
            var e = Event.current;
            int id = GUIUtility.GetControlID("SP2 chart pod".GetHashCode(), FocusType.Passive);
            if (e.type == EventType.Repaint || e.type == EventType.MouseDown || _pressedPod != null)
                LayoutPods(view, center, mpp, compact);
            _podOverMap = !covered && view.Contains(e.mousePosition) && GUI.enabled;
            if (_pressedPod != null)
            {
                if (compact || GUIUtility.hotControl != _podControl || !_pressedPodAvailable)
                {
                    CancelPodDrag();
                    return true;
                }
                if (e.type == EventType.KeyDown && e.keyCode == KeyCode.Escape ||
                    e.type == EventType.MouseDown && e.button == 1)
                {
                    CancelPodDrag();
                    e.Use();
                    return true;
                }
                if (e.type == EventType.MouseDrag && e.button == 0)
                    _podMoved |= (e.mousePosition - _podPress).sqrMagnitude >= 9f;
                if (e.rawType == EventType.MouseUp && e.button == 0)
                {
                    var spot = _pressedPod;
                    bool commit = _podOverMap && e.type == EventType.MouseUp && !spot.IsUserInteracting;
                    bool move = _podMoved;
                    CancelPodDrag();
                    if (commit && move)
                    {
                        // Preview locally. Only a valid drop goes through the native
                        // laser update, which also handles multiplayer replication.
                        var pod = spot.TargetingPod;
                        commit = PodAim(pod, center, e.mousePosition - view.center, mpp, out var ray, out _) == PodDrop.Valid;
                        if (commit) pod.UpdateLaserTarget(ray);
                    }
                    if (commit && spot.IsActive)
                    {
                        _selected = _previousClick = null;
                        _radar.CurrentTarget = spot;
                    }
                }
                if (e.isMouse || e.type == EventType.ScrollWheel) e.Use();
                return true;
            }
            if (compact || !_podOverMap || GUIUtility.hotControl != 0 || e.type != EventType.MouseDown) return false;
            var target = HitPod(e.mousePosition, center, view.center, mpp);
            if (target == null) return false;
            if (e.button == 0 && !target.IsUserInteracting)
            {
                _pressedPod = target;
                _podPress = e.mousePosition;
                _podControl = GUIUtility.hotControl = id;
            }
            e.Use();
            return true;
        }

        private static PodDrop PodAim(TargetingPodScript pod, Vector3 center, Vector2 offset, float mpp,
            out Ray ray, out float radius)
        {
            // Use the same hit layers as TargetingPodScript.UpdateLaserTarget.
            const int laserLayers = 76558336;
            var start = pod.transform.position;
            var range = pod.Data.MaxDistance;
            float sea = GameWorld.Instance.FloatingOriginSeaLevel.GetValueOrDefault();
            var above = Utility.ConvertAbsoluteToFloatingOriginPosition(center) + new Vector3(offset.x, 0, -offset.y) * mpp;
            above.y = Mathf.Max(start.y, sea) + range + 1;
            Vector3? surface = Utility.GetTerrainOrSeaIntersection(new Ray(above, Vector3.down),
                sea, above.y - sea + 1, laserLayers);
            var delta = surface.GetValueOrDefault() - start;
            radius = Mathf.Sqrt(Mathf.Max(0, range * range - delta.y * delta.y));
            ray = new Ray(start, delta);
            if (!surface.HasValue || delta.sqrMagnitude >= range * range) return PodDrop.OutOfRange;
            if (delta.sqrMagnitude < .01f) return PodDrop.Obstructed;
            var hit = Utility.GetTerrainOrSeaIntersection(ray, sea, range, laserLayers);
            return hit.HasValue && (hit.Value - surface.Value).sqrMagnitude <= 1f ? PodDrop.Valid : PodDrop.Obstructed;
        }

        private void DrawPods(Rect view, Vector3 center, float mpp, bool compact)
        {
            float s = UiScale;
            foreach (var mark in _podMarks)
            {
                bool selected = _radar.CurrentTarget == mark.Target || mark.Target == _pressedPod;
                Color c = !mark.Target.IsActive ? Muted : selected ? Color.white : PodGold;
                if (mark.Target.IsActive) PodCross(mark.Point, c, compact ? .7f * s : s);
                Fill(mark.Badge, ChartBlack);
                if (selected) Outline(mark.Badge, PodGold);
                LabelAligned(mark.Badge, mark.Target.IsActive ? mark.Name : mark.Name + " —", c, TextAnchor.MiddleCenter);
            }
            if (_pressedPod == null || compact) return;
            var pod = _pressedPod.TargetingPod;
            var pointer = Event.current.mousePosition;
            var status = PodAim(pod, center, pointer - view.center, mpp, out var ray, out float radius);
            var point = ChartProjection.Point(Utility.ConvertFloatingOriginToAbsolutePosition(ray.origin), center, view.center, mpp);
            Circle(point, radius / mpp, view);
            if (!_podMoved || !_podOverMap) return;
            bool valid = status == PodDrop.Valid;
            string hint = valid ? Local("松开定位", "Release to set") : status == PodDrop.OutOfRange ?
                Local("超出范围", "Out of range") : Local("已被遮挡", "Obstructed");
            var text = hint + "  ·  " + FormatDistance(pod.Data.MaxDistance);
            _measure.text = text;
            var box = _ui.Label(view, pointer, 13 * s, _label.CalcSize(_measure).x + 16 * s, Vector2.zero, 23 * s);
            Fill(box, ChartBlack);
            LabelAligned(box, text, valid ? PodGold : Ink, TextAnchor.MiddleCenter);
            PodCross(pointer, valid ? PodGold : PodRed, s);
        }

        private static void PodCross(Vector2 p, Color ink, float s)
        {
            for (int i = 0; i < 4; i++)
            {
                Vector2 d = (i < 2 ? Vector2.right : Vector2.up) * (i % 2 == 0 ? s : -s);
                Line(p + d * 3, p + d * 13, ChartBlack, 4 * s);
                Line(p + d * 4, p + d * 12, ink, 2 * s);
            }
            Fill(new Rect(p.x - s, p.y - s, 2 * s, 2 * s), ChartBlack);
        }
    }
}
