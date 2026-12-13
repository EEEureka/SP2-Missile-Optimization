using System;
using System.Reflection;
using Assets.Scripts.Input;
using HarmonyLib;
using Rewired;
using Rewired.Data;

namespace SP2MissileOptimization.Map
{
    [HarmonyPatch(typeof(InputManager_Base), "Awake")]
    internal static class ChartInsetBinding
    {
        // SP2 saves numeric action IDs, including a list of bindings the player has cleared.
        internal const int Id = 1000;
        private const string Name = "SP2MissileOptimization.ToggleChartInset";
        private static bool _registered;
        internal static bool Pressed => _registered && ReInput.isReady && InputWrapper.Player.GetButtonDown(Id);

        [HarmonyPrefix]
        private static void BeforeInputStartup(InputManager_Base __instance)
        {
            if (ReInput.isReady) return;
            try
            {
                Register(__instance.userData);
                _registered = true;
            }
            catch (Exception)
            {
                _registered = false;
            }
        }

        internal static void Register(UserData data)
        {
            // Other remains active in flight both inside and outside a craft.
            int category = data.GetActionCategoryId("Other");
            var map = data.GetKeyboardMap(data.GetMapCategoryId("Other"), data.GetKeyboardLayoutId("Default"));
            if (category < 0 || map == null) throw new InvalidOperationException("Missing native Other controls or keyboard map.");
            var action = data.GetActionById(Id);
            if (action != null && action.name != Name) throw new InvalidOperationException("Action ID already assigned to " + action.name);
            if (action == null)
            {
                // AddAction also enters the ID in the category's ordered list used by Control Mapper.
                var counter = typeof(UserData).GetField("actionIdCounter", BindingFlags.Instance | BindingFlags.NonPublic);
                var name = typeof(InputAction).GetProperty("name").GetSetMethod(true);
                var description = typeof(InputAction).GetProperty("descriptiveName").GetSetMethod(true);
                int next = (int)counter.GetValue(data);
                counter.SetValue(data, Id);
                try
                {
                    data.AddAction(category);
                    action = data.GetActionById(Id);
                    name.Invoke(action, new object[] { Name });
                    description.Invoke(action, new object[] { "Toggle Picture-in-Picture" });
                }
                catch
                {
                    data.DeleteAction(category, Id);
                    throw;
                }
                finally { counter.SetValue(data, next == Id ? Id + 1 : next); }
            }
            if (!map.actionElementMaps.Exists(element => element.actionId == Id))
            {
                // Use the serialized default form. The runtime keyboard does not exist during Awake.
                map.actionElementMaps.Add(new ActionElementMap(Id, ControllerElementType.Button, -1)
                    { keyboardKeyCode = KeyboardKeyCode.M });
            }
        }
    }
}
