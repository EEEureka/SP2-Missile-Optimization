using Assets.Scripts;
using Assets.Scripts.Flight;
using Assets.Scripts.Flight.Cameras;
using Assets.Scripts.Flight.Combat;
using Assets.Scripts.Multiplayer;
using HarmonyLib;
using UnityEngine;

namespace SP2MissileOptimization.Map
{
    internal sealed class ChartOrbit
    {
        private sealed class Observer : OrbitCameraController
        {
            private readonly Transform _anchor;
            private Target _target;
            private Vector3 _absoluteFocus;
            private Transform _nativeFocus, _craft;
            private Vector3 _focusOnCraft, _absoluteNativeFocus;
            private Vector3 _cameraOnCraft, _absoluteNativeCamera;
            private Quaternion _cameraRotation, _rotationOnCraft;
            private Quaternion _nativeRotation;
            private float _nativeDistance;

            internal Observer(CameraManagerScript manager, Transform anchor)
                : base(manager, false, () => anchor, () => null)
            {
                Name = "Chart Orbit";
                _anchor = anchor;
            }

            internal void Observe(Target target)
            {
                _target = target;
                _absoluteFocus = Utility.ConvertFloatingOriginToAbsolutePosition(target.Position);
                _targetDistance = target is PlayerTarget ? 55f : 16f;
                var angles = CameraTransform.rotation.eulerAngles;
                Rotate(new Vector2(Mathf.DeltaAngle(0f, angles.x), angles.y), false);
            }

            internal void Removed(Target target)
            {
                if (ReferenceEquals(_target, target)) _target = null;
            }

            internal void ZoomInset(float delta)
            {
                Zoom(Mathf.Clamp(-delta, -4f, 4f));
                _targetDistance = Mathf.Clamp(_targetDistance, 1.5f, 500f);
            }

            public override void OnSelected()
            {
                _nativeFocus = CameraManager.CameraFocalPosition;
                _nativeDistance = CameraManager.SharedCameraDistance;
                _nativeRotation = CameraManager.SharedCameraRotation;
                _craft = FlightSceneScript.Instance?.LocalPlayer?.Aircraft?.transform;
                _absoluteNativeCamera = Utility.ConvertFloatingOriginToAbsolutePosition(CameraTransform.position);
                _cameraRotation = CameraTransform.rotation;
                if (_craft != null)
                {
                    _cameraOnCraft = _craft.InverseTransformPoint(CameraTransform.position);
                    _rotationOnCraft = Quaternion.Inverse(_craft.rotation) * _cameraRotation;
                }
                if (_nativeFocus != null)
                {
                    _absoluteNativeFocus = Utility.ConvertFloatingOriginToAbsolutePosition(_nativeFocus.position);
                    if (_craft != null) _focusOnCraft = _craft.InverseTransformPoint(_nativeFocus.position);
                }
                CameraManager.CameraFocalPosition = _anchor;
                CameraManager.SharedCameraDistance = _targetDistance;
                base.OnSelected();
            }

            public override void Update(int frameCount)
            {
                if (_target != null && !_target.IsDead)
                    _absoluteFocus = Utility.ConvertFloatingOriginToAbsolutePosition(_target.Position);
                else _target = null;
                _anchor.position = Utility.ConvertAbsoluteToFloatingOriginPosition(_absoluteFocus);
                base.Update(frameCount);
            }

            public override void OnDeselected()
            {
                if (CameraManager.CameraFocalPosition == _anchor)
                {
                    CameraManager.CameraFocalPosition = _nativeFocus;
                    if (_nativeFocus != null)
                        _nativeFocus.position = _craft != null ? _craft.TransformPoint(_focusOnCraft) :
                            Utility.ConvertAbsoluteToFloatingOriginPosition(_absoluteNativeFocus);
                    CameraTransform.SetPositionAndRotation(
                        _craft != null ? _craft.TransformPoint(_cameraOnCraft) : Utility.ConvertAbsoluteToFloatingOriginPosition(_absoluteNativeCamera),
                        _craft != null ? _craft.rotation * _rotationOnCraft : _cameraRotation);
                }
                CameraManager.SharedCameraDistance = _nativeDistance;
                CameraManager.SharedCameraRotation = _nativeRotation;
                _target = null;
                base.OnDeselected();
            }
        }

        private GameObject _anchor;
        private CameraManagerScript _manager;
        private CameraController _previous;
        private Observer _observer;
        internal bool Active => _observer != null && _manager != null && _manager.Controller == _observer;

        internal void Observe(Target target)
        {
            var manager = CameraManagerScript.Instance;
            if (target == null || target.IsDead || manager == null || manager.MainCamera == null) return;
            if (_manager != manager || _observer == null)
            {
                End();
                _manager = manager;
                _anchor = new GameObject("Chart orbit focus");
                _observer = new Observer(manager, _anchor.transform);
            }
            if (!Active) _previous = manager.Controller;
            _observer.Observe(target);
            if (!Active) manager.SwitchToCamera(_observer);
        }

        internal void Removed(Target target) => _observer?.Removed(target);
        internal void Drag(Vector2 delta)
        {
            if (Active) _observer.Rotate(new Vector2(delta.y, delta.x), true);
        }
        internal void Zoom(float amount)
        {
            if (Active) _observer.ZoomInset(amount);
        }

        internal void ReturnToLoop()
        {
            if (!Active) return;
            if (_previous != null && _previous.IsActive) _manager.SwitchToCamera(_previous);
            else _manager.SwitchToDefaultCamera();
        }

        internal void End()
        {
            if (_manager == CameraManagerScript.Instance) ReturnToLoop();
            if (_anchor != null) Object.Destroy(_anchor);
            _anchor = null;
            _observer = null;
            _manager = null;
            _previous = null;
        }
    }

    [HarmonyPatch]
    internal static class ChartCameraHooks
    {
        // Native name searches and stepping expect their starting point to be a member of the camera list.
        [HarmonyPrefix, HarmonyPatch(typeof(CameraManagerScript), "AdvanceToNextCamera")]
        private static void BeforeCycle() => ChartWindow.CurrentOrbit?.ReturnToLoop();

        [HarmonyPrefix, HarmonyPatch(typeof(CameraManagerScript), "SwitchToViewMode")]
        private static void BeforeNamedView() => ChartWindow.CurrentOrbit?.ReturnToLoop();
    }
}
