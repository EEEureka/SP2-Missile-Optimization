using System;
using System.IO;
using System.Linq;
using System.Reflection;
using Rewired;
using Rewired.Data;
using SP2MissileOptimization.Map;

internal static class ChartInsetBindingTests
{
    public static void Main(string[] paths)
    {
        AppDomain.CurrentDomain.AssemblyResolve += (s, e) =>
        {
            string file = new AssemblyName(e.Name).Name + ".dll";
            string path = paths.Select(dir => Path.Combine(dir, file)).FirstOrDefault(File.Exists);
            return path == null ? null : Assembly.LoadFrom(path);
        };
        CheckNativeMapping();
    }

    private static void CheckNativeMapping()
    {
        var data = new UserData();
        data.AddActionCategory();
        data.AddMapCategory();
        var category = data.GetActionCategory(1);
        var mapCategory = data.GetMapCategory(1);
        var setName = typeof(InputCategory).GetProperty("name").GetSetMethod(true);
        setName.Invoke(category, new object[] { "Other" });
        setName.Invoke(mapCategory, new object[] { "Other" });
        data.CreateKeyboardMap(mapCategory.id, 0);

        const string label = "Toggle Picture-in-Picture";
        ChartInsetBinding.Register(data);
        ChartInsetBinding.Register(data);
        var action = data.GetActionById(ChartInsetBinding.Id);
        var key = data.GetKeyboardMap(mapCategory.id, 0).actionElementMaps.Single();
        if (!action.userAssignable || action.type != InputActionType.Button || action.descriptiveName != label ||
            !data.GetSortedActionNamesInCategory(category.id).Contains(action.name) ||
            key.actionId != action.id || key.keyboardKeyCode != KeyboardKeyCode.M || key.modifierKeyFlags != 0 ||
            key.elementType != ControllerElementType.Button || data.GetNewActionId() != 0)
            throw new InvalidOperationException("Incorrect native PiP action, category, or default keyboard binding.");
        Console.WriteLine("PASS installed Rewired registration, Control Mapper category, default M and repeat registration");
    }
}
