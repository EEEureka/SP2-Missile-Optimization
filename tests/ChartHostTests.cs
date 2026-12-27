using System;
using System.IO;
using System.Reflection;
using Assets.Scripts;
using Assets.Scripts.Environment.Wind;
using Assets.Scripts.Flight;
using Assets.Scripts.Flight.Cameras;
using Assets.Scripts.Flight.Combat;
using Assets.Scripts.Multiplayer;
using UnityEngine;

namespace SP2MissileOptimization.Map
{
    internal static class ChartHostTests
    {
        private static int _checks;
        private const BindingFlags Private = BindingFlags.Instance | BindingFlags.NonPublic;
        private static void Check(bool condition, string description)
        {
            if (!condition) throw new InvalidOperationException(description);
            _checks++;
        }
        private static object Call(object host, string name, params object[] args) =>
            host.GetType().GetMethod(name, Private).Invoke(host, args);

        private static void Coastline()
        {
            var viewport = new Rect(15, 25, 200, 100);
            var center = new Vector3(500, 17, 600);
            var origin = new Vector2(400, 580);
            var size = new Vector2(140, 80);
            var rect = IslandChart.Project(viewport, center, 2, origin, size);
            Check(rect == new Rect(65,45,70,40), "north-up projection in an offset viewport");
            var island = new IslandChart();
            var source = new WindHeightmapSource { WorldOrigin = origin, WorldSize = size };
            source.MipLevels.Items = new[] { new Mip { Width = 2, Height = 2, Offset = 1 } };
            source.HeightmapData.Items = new[] { 0f, 150f, 12f, 10f, 15f };
            WindHeightmapSource.Instance = source;
            GameWorld.Instance.SeaLevel = 10;
            Event.current.type = EventType.Repaint;
            island.Draw(viewport, center, 2);
            var texture = (Texture2D)GUI.LastDraw;
            Check(texture.Pixels[0].a > 0 && texture.Pixels[0].a < 255 && texture.Pixels[2].a == 255 &&
                texture.Pixels[2].r < texture.Pixels[3].r && texture.Pixels[3].a == 255,
                "native north row, south row, sea level and mip offset");
            island.Draw(viewport, center, 2);
            Check(GUI.LastDraw == texture, "stable chart heightmap should be cached");
            GameWorld.Instance.SeaLevel = 14;
            island.Draw(viewport, center, 2);
            Check(texture.DestroyCount == 1 && ((Texture2D)GUI.LastDraw).Pixels[3].a < 255, "sea-level change rebuilds coast once");
            texture = (Texture2D)GUI.LastDraw;
            island.Dispose();
            island.Dispose();
            Check(texture.DestroyCount == 1, "teardown releases a cached island once");
        }

        private static void OrbitAndInset()
        {
            var manager = CameraManagerScript.Instance;
            var camera = manager.MainCamera;
            var native = new Vector3(3, 6, 8);
            camera.transform.SetPositionAndRotation(native, Quaternion.Euler(0, 90, 0));
            var window = new ChartWindow();
            window.Initialize(new BepInEx.Configuration.ConfigFile());
            FlightSceneScript.Instance = new FlightSceneScript();
            Call(window, "Update");
            var orbit = ChartWindow.CurrentOrbit;
            var target = new PlayerTarget { Position = new Vector3(155, 0, 0) };
            Utility.Offset = new Vector3(1000, 0, 0);
            orbit.Observe(target);
            Check(orbit.Active && manager.Controller is OrbitCameraController, "the game selects an orbit controller");
            manager.Controller.Update(1);
            Check(manager.CameraFocalPosition.position == target.Position, "the native camera uses the observed focus");
            var prior = manager.CameraTransform.position;
            orbit.Drag(new Vector2(13, 4));
            manager.Controller.Update(1);
            Check(manager.CameraTransform.position != prior && camera.transform.position == native,
                "drag moves the camera rig and preserves the child camera's local pose");
            Call(window, "SwapViews");
            var video = camera.targetTexture;
            Check(video != null && orbit.Active, "opening the map retains observation");
            Call(window, "SwapViews");
            Check(camera.targetTexture == null && video.ReleaseCount == 1 && video.DestroyCount == 1 && orbit.Active,
                "returning to flight restores the render target only");
            var frozen = Utility.ConvertFloatingOriginToAbsolutePosition(manager.CameraFocalPosition.position);
            orbit.Removed(target);
            Utility.Offset = new Vector3(1800, 0, -250);
            manager.Controller.Update(1);
            Check(Utility.ConvertFloatingOriginToAbsolutePosition(manager.CameraFocalPosition.position) == frozen,
                "lost focus survives an origin shift");
            orbit.ReturnToLoop();
            Check(manager.Controller == manager.Default, "cycle starts from the prior native controller");

            var craft = FlightSceneScript.Instance.LocalPlayer.Aircraft.transform;
            var shipFocus = manager.CameraFocalPosition;
            craft.position = new Vector3(7, 8, 9);
            shipFocus.position = craft.position + Vector3.forward * 2;
            var shipOrbit = new OrbitCameraController(manager, false, () => shipFocus, () => null);
            shipOrbit.Rotate(new Vector2(4, 71), false);
            shipOrbit.Zoom(-31.5f);
            manager.SwitchToCamera(shipOrbit);
            shipOrbit.Update(1);
            orbit.Observe(target);
            orbit.Observe(new PlayerTarget { Position = Vector3.one * 220 });
            manager.Controller.Update(1);
            orbit.Zoom(2);
            manager.Controller.Update(1);
            Check(manager.CameraFocalPosition != shipFocus && manager.SharedCameraDistance != 83, "observation has separate focus and zoom");
            craft.position += new Vector3(300, 40, 60);
            craft.rotation = Quaternion.Euler(0, 90, 0);
            manager.SwitchToCamera(shipOrbit);
            Check(!orbit.Active && manager.CameraFocalPosition == shipFocus &&
                (shipFocus.position - craft.TransformPoint(Vector3.forward * 2)).magnitude < .001f,
                "direct native selection restores the pivot on the moving and turning ship");
            Check(manager.SharedCameraDistance == 83 && manager.SharedCameraRotation.eulerAngles.y == 71,
                "the original camera distance and rotation survive target changes");
            shipOrbit.Zoom(1);
            shipOrbit.Update(1);
            var toPivot = (shipFocus.position - manager.CameraTransform.position).normalized;
            Check(Vector3.Dot(manager.CameraTransform.rotation * Vector3.forward, toPivot) > .9999f &&
                manager.SharedCameraDistance < 83 && camera.transform.position == native,
                "first zoom after return keeps the ship pivot on the optical axis");
            Call(window, "OnDisable");

            var original = new RenderTexture(20, 10, 0, RenderTextureFormat.Default);
            camera.targetTexture = original;
            Call(window, "Update");
            Call(window, "SwapViews");
            video = camera.targetTexture;
            Call(window, "SetVideo", new Rect(0, 0, video.width, video.height));
            Check(camera.targetTexture == video && video.ReleaseCount == 0, "no RT churn at constant resolution");
            typeof(ChartWindow).GetField("_grip", Private).SetValue(window, InsetHandle.Left);
            var changed = new Rect(0, 0, 300, 170);
            Call(window, "SetVideo", changed);
            Check(camera.targetTexture == video, "resize drag keeps the active surface");
            typeof(ChartWindow).GetField("_grip", Private).SetValue(window, InsetHandle.None);
            Call(window, "SetVideo", changed);
            var resized = camera.targetTexture;
            Check(resized != video && resized.width == 300 && resized.height == 170 && video.ReleaseCount == 1,
                "release and resize at drag completion");
            var other = new RenderTexture(100, 80, 0, RenderTextureFormat.Default);
            camera.targetTexture = other;
            Call(window, "SetVideo", changed);
            Check(camera.targetTexture == other && resized.ReleaseCount == 1 &&
                !(bool)typeof(ChartWindow).GetField("_mapPrimary", Private).GetValue(window),
                "external render target takeover retains new owner and restores game view");
            Call(window, "SwapViews");
            video = camera.targetTexture;
            var camera2 = new Camera { targetTexture = original };
            manager.MainCamera = camera2;
            Call(window, "SetVideo", changed);
            Check(camera.targetTexture == other && video.ReleaseCount == 1 && camera2.targetTexture != original,
                "camera replacement releases the old view and binds the new camera");
            Call(window, "OnDisable");
            Check(camera2.targetTexture == original, "scene close restores pre-existing target");
            RenderTexture.CreationSucceeds = false;
            Call(window, "Update");
            Call(window, "SwapViews");
            Check(camera2.targetTexture == original && RenderTexture.LastNew.DestroyCount == 1, "failed RT allocation restores game view");
            RenderTexture.CreationSucceeds = true;
            Screen.width = 3440;
            var ultrawide = (Rect)Call(window, "Inset");
            var content = ChartInset.Content(ultrawide);
            Check(Math.Abs(content.width / content.height - 16f / 9f) < 0.01f &&
                ultrawide.yMax <= Screen.height, "ultrawide content keeps its aspect and fits on screen");
            Screen.width = 1280;
            Call(window, "OnDisable");
            manager.MainCamera = camera;
        }

        private static void CheckWindowGestures()
        {
            var window = new ChartWindow();
            window.Initialize(new BepInEx.Configuration.ConfigFile());
            FlightSceneScript.Instance = new FlightSceneScript();
            Call(window, "Update");
            Rect Bounds() => (Rect)Call(window, "Inset");
            void Pointer(EventType type, Vector2 point)
            {
                Event e = Event.current;
                e.type = e.rawType = type;
                e.button = 0;
                e.mousePosition = point;
                Call(window, "HandleFrame", e, Bounds());
            }
            var original = Bounds();
            var title = original.position + new Vector2(50, 15);
            Pointer(EventType.MouseDown, title);
            Pointer(EventType.MouseDrag, title + new Vector2(-180, 60));
            Pointer(EventType.MouseUp, title + new Vector2(-180, 60));
            var moved = Bounds();
            Check((moved.position - original.position - new Vector2(-180,60)).magnitude < 0.01f && moved.size == original.size,
                "title moves the inset without resizing");
            foreach (int x in new[] { -1, 0, 1 })
            foreach (int y in new[] { -1, 0, 1 })
            {
                if (x == 0 && y == 0) continue;
                var start = Bounds();
                var p = new Vector2(x < 0 ? start.x + 2 : x > 0 ? start.xMax - 2 : start.center.x,
                    y < 0 ? start.y + 2 : y > 0 ? start.yMax - 2 : start.center.y);
                var end = p - new Vector2(x, y) * 8;
                Pointer(EventType.MouseDown, p);
                Pointer(EventType.MouseDrag, end);
                Pointer(EventType.MouseUp, end);
                var resized = Bounds();
                Check(resized.width < start.width && resized.height <= start.height, "each edge and corner resizes");
                if (x != 0) Check(Mathf.Abs(x < 0 ? resized.xMax - start.xMax : resized.x - start.x) < .1f,
                    "opposite horizontal edge stays fixed");
                if (y != 0) Check(Mathf.Abs(y < 0 ? resized.yMax - start.yMax : resized.y - start.y) < .1f,
                    "opposite vertical edge stays fixed");
            }
            var map = Bounds();
            var originalTarget = CameraManagerScript.Instance.MainCamera.targetTexture;
            var swap = ChartInset.SwitchButton(map).center;
            Pointer(EventType.MouseDown, swap);
            Pointer(EventType.MouseUp, swap);
            Check((bool)typeof(ChartWindow).GetField("_mapPrimary", Private).GetValue(window) && Bounds().x < 10 && Bounds().yMax <= Screen.height - 46 && Bounds().width > original.width,
                "map corner button switches to the larger bottom-left inset above the toolbar");
            var chart = (TacticalChart)typeof(ChartWindow).GetField("_chart", Private).GetValue(window);
            var layer = (ChartLayer)typeof(ChartWindow).GetField("_layer", Private).GetValue(window);
            var input = typeof(ChartWindow).GetField("_input", Private).GetValue(window);
            var shield = (GameObject)typeof(ChartInput).GetField("_canvas", Private).GetValue(input);
            var flight = Bounds();
            var video = CameraManagerScript.Instance.MainCamera.targetTexture;
            var underPopup = ChartInset.SwitchButton(flight).center;
            chart.ChatUnderPointer = chart.ChatTyping = true;
            Event.current.type = Event.current.rawType = EventType.MouseDown;
            Event.current.isMouse = true;
            Event.current.mousePosition = underPopup;
            Call(window, "OnGUI");
            Check(!chart.InsetUnderPointer && GUIUtility.hotControl == 0 && Event.current.type != EventType.Used,
                "a chat above a large flight inset must receive the click before the switch button");
            chart.ChatUnderPointer = false;
            layer.Panel = new Rect(0, 0, 317, Screen.height);
            layer.Popup = new Rect(317, Screen.height - underPopup.y - 10, 300, 20);
            chart.FlightMenuAnchor = new RectTransform();
            Poll(new Vector2(150, 200), 0);
            Check(layer.Active && !shield.activeSelf && !ChartWindow.BlockGameMouse, "native sidebar receives input above the map");
            void RepaintLayer()
            {
                var paints = layer.Paints;
                Event.current.type = Event.current.rawType = EventType.Repaint;
                Event.current.isMouse = false;
                Call(window, "OnGUI");
                Check(layer.Paints == paints + 1 && layer.Finishes == layer.Paints &&
                    chart.LastMap == new Rect(0, 0, Screen.width, Screen.height) && chart.FlightInset == flight,
                    "flyout must leave the map full-screen and the inset fixed throughout repaint");
                Check(Bounds() == flight && video != originalTarget && video.ReleaseCount == 0 &&
                    CameraManagerScript.Instance.MainCamera.targetTexture == video, "flyout changed the flight capture");
            }
            RepaintLayer();
            Poll(underPopup, 0);
            int draws = TacticalChart.Maps;
            Event.current.type = Event.current.rawType = EventType.ScrollWheel;
            Event.current.mousePosition = underPopup;
            Call(window, "OnGUI");
            Check(TacticalChart.Maps == draws, "scrolling the popup reached the map");
            Poll(underPopup, 1);
            Check(!ChartWindow.BlockGameMouse, "a popup outside the panel owns input over the swap button");
            Event.current.type = Event.current.rawType = EventType.MouseDown;
            Event.current.isMouse = true;
            Call(window, "OnGUI");
            Check(GUIUtility.hotControl == 0 && !chart.ChatTyping, "a popup click reached the inset or kept chat focused");
            var exposed = underPopup - new Vector2(0, 100);
            Poll(exposed, 1);
            Check(!ChartWindow.BlockGameMouse, "a popup drag switched owners over the chart");
            Poll(exposed, 0);
            Check(!ChartWindow.BlockGameMouse, "releasing a popup drag reached the chart");
            Poll(exposed, 0);
            Check(ChartWindow.BlockGameMouse, "the map still receives clicks above the popup");
            Poll(exposed, 1);
            Poll(underPopup, 1);
            Check(ChartWindow.BlockGameMouse, "a map drag switched owners over the popup");
            Poll(underPopup, 0);
            layer.Popup = default;
            layer.Panel.width = Screen.width - 200;
            Poll(underPopup, 0);
            Check(!ChartWindow.BlockGameMouse, "wide native controls receive input");
            RepaintLayer();
            layer.Panel.width = 70;
            Poll(new Vector2(150, 200), 0);
            Check(ChartWindow.BlockGameMouse, "closing the panel immediately uncovers the map under its old position");
            RepaintLayer();
            chart.FlightMenuAnchor = null;
            Poll(new Vector2(100, 200), 0);
            Check(!layer.Active && shield.activeSelf && Bounds() == flight && ChartWindow.BlockGameMouse &&
                CameraManagerScript.Instance.MainCamera.targetTexture == video, "closing a flyout restores the shield without resizing");
            title = Bounds().position + new Vector2(35, 14);
            Pointer(EventType.MouseDown, title);
            Pointer(EventType.MouseDrag, title + new Vector2(94, -86));
            Pointer(EventType.MouseUp, title + new Vector2(-94, 86));
            swap = ChartInset.SwitchButton(Bounds()).center;
            chart.ChatTyping = true;
            Pointer(EventType.MouseDown, swap);
            Pointer(EventType.MouseUp, swap);
            Check(Bounds() == map, "flight corner button restores the independently positioned map inset");
            Check(!chart.ChatTyping && !ChartWindow.ChatTyping, "swapping by mouse retained chat focus");
            chart.FlightMenuAnchor = new RectTransform();
            Poll(map.center, 0);
            Check(!layer.Active && shield.activeSelf && CameraManagerScript.Instance.MainCamera.targetTexture == originalTarget,
                "native menu should leave the ordinary flight view unchanged");
            chart.FlightMenuAnchor = null;

            void Poll(Vector2 gui, int held)
            {
                ++Time.frameCount;
                Input.mousePosition = new Vector3(gui.x, Screen.height - gui.y, 0);
                Input.Held = held;
                Call(window, "Update");
            }
            Poll(map.center, 2);
            var controls = new Assets.Scripts.Craft.AircraftControls { MouseAxis = Vector2.one };
            var widget = new Assets.Scripts.Flight.UI.MouseAsJoystickWidget { Visible = true };
            var joystick = typeof(ChartPointerHooks).GetMethod("BeforeJoystick", BindingFlags.Static | BindingFlags.NonPublic);
            Check(!(bool)joystick.Invoke(null, new object[] { controls, widget }) && !widget.Visible && controls.MouseAxis == Vector2.zero,
                "a right press on the map cannot toggle or drive mouse-as-joystick");
            var sources = Assets.Scripts.Input.InputWrapper.Player.Sources;
            var mask = typeof(ChartPointerHooks).GetMethod("MouseOnly", BindingFlags.Static | BindingFlags.NonPublic);
            sources.Add(Rewired.ControllerType.Mouse);
            Check((bool)mask.Invoke(null, new object[] { 1 }), "stock mouse bindings are masked");
            sources.Add(Rewired.ControllerType.Keyboard);
            Check(!(bool)mask.Invoke(null, new object[] { 1 }), "a simultaneous keyboard binding remains available");
            sources.Clear();
            Poll(Vector2.zero, 2);
            Check(ChartWindow.BlockGameMouse, "a chart drag remains captured beyond the inset");
            Poll(Vector2.zero, 0);
            Check(ChartWindow.BlockGameMouse, "the frame releasing a captured drag stays captured");
            Poll(Vector2.zero, 0);
            Check(!ChartWindow.BlockGameMouse && (bool)joystick.Invoke(null, new object[] { controls, widget }),
                "ordinary flight input resumes outside the inset");
            Poll(Vector2.zero, 1);
            Poll(map.center, 1);
            Check(!ChartWindow.BlockGameMouse, "a drag started on the flight view stays with the flight view");
            Poll(map.center, 0);
            Call(window, "OnDisable");
        }

        private static void InsetShortcut()
        {
            var window = new ChartWindow();
            window.Initialize(new BepInEx.Configuration.ConfigFile());
            FlightSceneScript.Instance = new FlightSceneScript();
            Call(window, "Update");
            var ui = Game.Instance.UserInterface;
            var bounds = (Rect)Call(window, "Inset");
            Input.mousePosition = new Vector3(bounds.center.x, Screen.height - bounds.center.y, 0);
            Input.Held = 0;
            void Key(bool swap = false)
            {
                ++Time.frameCount;
                ChartInsetBinding.Pressed = true;
                BepInEx.Configuration.KeyboardShortcut.Down = swap;
                Call(window, "LateUpdate");
                ChartInsetBinding.Pressed = BepInEx.Configuration.KeyboardShortcut.Down = false;
            }
            void Draw(int maps, int frames)
            {
                TacticalChart.Maps = TacticalChart.Frames = 0;
                Event.current.type = EventType.Repaint;
                Call(window, "OnGUI");
                Check(TacticalChart.Maps == maps && TacticalChart.Frames == frames, "map and inset visibility");
            }
            Draw(1, 1);
            ui.AllowKeyboardInputs = false;
            Key();
            Draw(1, 1);
            ui.AllowKeyboardInputs = true;
            ui.ActiveDialog = new object();
            Key();
            ui.ActiveDialog = null;
            Draw(1, 1);
            Key();
            Draw(0, 0);
            Check(!ChartWindow.BlockGameMouse, "hidden map inset releases input over its former position");
            var camera = CameraManagerScript.Instance.MainCamera;
            var previous = camera.targetTexture;
            Key(true);
            Draw(1, 0);
            Check(camera.targetTexture == previous && ChartWindow.BlockGameMouse, "swap preserves hidden state and full-map input");
            var chart = (TacticalChart)typeof(ChartWindow).GetField("_chart", Private).GetValue(window);
            var layer = (ChartLayer)typeof(ChartWindow).GetField("_layer", Private).GetValue(window);
            var chatFocus = typeof(ChartPointerHooks).GetMethod("ChatFocus", BindingFlags.Static | BindingFlags.NonPublic);
            bool Focused(bool native)
            {
                object[] args = { native };
                chatFocus.Invoke(null, args);
                return (bool)args[0];
            }
            var look = typeof(ChartPointerHooks).GetMethod("BeforeMouseLook", BindingFlags.Static | BindingFlags.NonPublic);
            Check(!Focused(false) && Focused(true), "an idle chart changed native keyboard focus");
            chart.ChatTyping = true;
            Check(Focused(false) && !(bool)look.Invoke(null, null), "typing must reserve flight keys and first-person Escape");
            Key();
            Key(true);
            Draw(1, 0);
            Check(ChartWindow.ChatTyping && ChartWindow.BlockGameMouse, "typing M or Shift+M switched the view");
            Application.isFocused = false;
            Call(window, "Update");
            Check(!chart.ChatTyping && !Focused(false) && (bool)look.Invoke(null, null), "app focus loss kept keyboard capture");
            Application.isFocused = true;
            chart.FlightMenuAnchor = new RectTransform();
            Call(window, "Update");
            Draw(1, 0);
            Check(layer.Active && layer.Paints == 1 && layer.Finishes == 1 && camera.targetTexture == previous,
                "the chart layer also repaints with the flight inset hidden");
            chart.ChatTyping = true;
            ui.ActiveDialog = new object();
            Call(window, "Update");
            Check(!layer.Active && !ChartWindow.BlockGameMouse && !chart.ChatTyping && !Focused(false),
                "a native dialog should suspend the chart layer, mouse capture and keyboard capture");
            ui.ActiveDialog = null;
            Call(window, "Update");
            Check(layer.Active, "closing the dialog failed to restore the chart under the menu");
            Key();
            Draw(1, 1);
            var video = camera.targetTexture;
            Check(video != null && video != previous, "showing the flight inset starts capture");
            Key();
            Draw(1, 0);
            Check(camera.targetTexture == previous && video.ReleaseCount == 1, "hiding the flight inset restores its camera");
            Key(true);
            Check(!layer.Active, "the chart layer remained over the flight view after swapping");
            chart.FlightMenuAnchor = null;
            Key();
            Draw(1, 1);
            Check((Rect)Call(window, "Inset") == bounds, "showing the map inset preserves its bounds");

            // In-flight editing keeps the very same FlightSceneScript, even for network games.
            var scenes = Game.Instance.SceneManager;
            Call(window, "Update");
            Check(ChartWindow.BlockGameMouse, "the inset initially owns the pointer");
            scenes.InDesigner = true;
            Draw(0, 0);
            Check(!ChartWindow.BlockGameMouse, "opening the designer immediately stops pointer interception");
            Key(true);
            Key();
            Call(window, "Update");
            Draw(0, 0);
            Check(ChartWindow.CurrentOrbit == null && camera.targetTexture == previous, "designer ignores both map shortcuts");
            scenes.InDesigner = false;
            Call(window, "Update");
            Draw(1, 1);
            Check((Rect)Call(window, "Inset") == bounds && camera.targetTexture == previous, "flight restores the map inset");

            ChartWindow.CurrentOrbit.Observe(new PlayerTarget { Position = Vector3.forward });
            Key(true);
            video = camera.targetTexture;
            var input = typeof(ChartWindow).GetField("_input", Private).GetValue(window);
            var shield = (GameObject)typeof(ChartInput).GetField("_canvas", Private).GetValue(input);
            Check(video != previous && shield.activeSelf && ChartWindow.CurrentOrbit.Active, "flight inset and orbit active");
            scenes.InDesigner = true;
            Call(window, "LateUpdate");
            Draw(0, 0);
            Check(!shield.activeSelf && video.ReleaseCount == 1 && camera.targetTexture == previous &&
                ChartWindow.CurrentOrbit == null, "editor entry releases the shield, observation and video in the same frame");
            Call(window, "Update");
            Check(video.ReleaseCount == 1, "remaining in the editor does not repeat teardown");
            scenes.InDesigner = false;
            scenes.SceneTransitionInProgress = true;
            Call(window, "Update");
            Draw(0, 0);
            scenes.SceneTransitionInProgress = false;
            Call(window, "Update");
            Draw(1, 1);
            Check(camera.targetTexture != previous && !ChartWindow.CurrentOrbit.Active, "full map returns without stale observation");
            Key(true);
            Key();
            scenes.InDesigner = true;
            Call(window, "Update");
            scenes.InDesigner = false;
            Call(window, "Update");
            Draw(0, 0);
            Check(!ChartWindow.BlockGameMouse, "a manually hidden inset stays hidden after editing");
            Key();
            scenes.InFlightScene = false;
            Call(window, "Update");
            Draw(0, 0);
            Check(ChartWindow.CurrentOrbit == null, "no chart outside flight even if the scene object lingers");
            scenes.InFlightScene = true;
            Call(window, "OnDisable");
        }

        private static void ManualInput()
        {
            var scene = new FlightSceneScript();
            var radar = scene.LocalPlayer.Aircraft.TargetingSystem;
            var group = new MissileWeaponSystem { Ammo = 3 };
            var target = new Target();
            radar.Targets.Add(new TrackedTarget { Target = target });
            radar.SelectedWeaponSystem = group;
            var input = new ChartManualSalvo(scene);
            input.Request(target, group, 8);
            group.NextReady(2);
            group.Tick(1);
            input.Update();
            Check(radar.Calls == 0 && group.Ammo == 3, "wait for the stock group clock");
            group.Tick(2);
            input.Update();
            group.NextReady(5);
            group.Tick(3);
            input.Update();
            Check(radar.Calls == 1 && group.Ammo == 2, "respect the next member's own delay");
            group.Tick(5);
            for (int i = 0; i < 8; i++) input.Update();
            Check(radar.Calls == 3 && group.Ammo == 0, "8 requested with 3 mounted");

            group.Ammo = 5;
            input.Request(target, group, 2);
            input.Request(target, group, 4);
            for (int i = 0; i < 7; i++) input.Update();
            Check(radar.Calls == 8 && group.Ammo == 0, "same-target requests accumulate up to available inventory");
            group.Ammo = 5;
            group.Ready = false;
            input.Request(target, group, 2);
            input.Update();
            Check(radar.Calls == 8 && group.Ammo == 5, "native denial leaves the count intact");
            group.Ready = true;
            input.Request(target, group, 3);
            input.Update();
            Check(radar.Calls == 8, "unsupported salvo size");
            input.Request(target, group, 2);
            target.Visible = false;
            input.Update();
            target.Visible = true;
            input.Update();
            Check(radar.Calls == 8, "loss of visibility cancels pending inputs");
            input.Request(target, group, 2);
            group.EmitReceipt = false;
            input.Update();
            input.Update();
            Check(radar.Calls == 9 && group.Ammo == 5, "a native call with no emission does not get retried");
            group.EmitReceipt = true;
            input.Request(target, group, 2);
            radar.SelectedWeaponSystem = null;
            input.Update();
            radar.SelectedWeaponSystem = group;
            input.Update();
            Check(radar.Calls == 9, "changing native selection cancels pending inputs");
            PauseManager.Paused = true;
            input.Request(target, group, 1);
            input.Update();
            Check(radar.Calls == 9 && group.Ammo == 5, "paused simulation preserves a pending valid input");
            PauseManager.Paused = false;
            input.Update();
            input.Update();
            Check(radar.Calls == 10 && group.Ammo == 4, "resuming a one-shot input submits it once");
            input.Request(target, group, 16);
            for (int i = 0; i < 16; i++) input.Update();
            Check(radar.Calls == 14 && group.Ammo == 0, "16-shot selection respects remaining inventory");
        }

        public static void Main(string[] args)
        {
            AppDomain.CurrentDomain.AssemblyResolve += (s, e) => {
                string path = Path.Combine(args[0], new AssemblyName(e.Name).Name + ".dll");
                return File.Exists(path) ? Assembly.LoadFrom(path) : null;
            };
            Coastline();
            OrbitAndInset();
            CheckWindowGestures();
            InsetShortcut();
            ManualInput();
            Console.WriteLine("PASS chart host lifecycle checks: " + _checks);
        }
    }
}
