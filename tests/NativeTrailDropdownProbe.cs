using System;
using System.IO;
using System.Linq;
using System.Reflection;

#if TRAIL_DROPDOWN_LOADER
public static class TrailDropdownLoader
{
    public static void Run()
    {
        string[] args = Environment.GetCommandLineArgs();
        string[] paths = args[Array.IndexOf(args, "-trailAssemblies") + 1].Split('|');
        ResolveEventHandler resolve = (sender, e) =>
        {
            string file = new AssemblyName(e.Name).Name + ".dll";
            var path = paths.Take(2).Select(dir => Path.Combine(dir, file)).FirstOrDefault(File.Exists);
            return path == null ? null : Assembly.LoadFrom(path);
        };
        AppDomain.CurrentDomain.AssemblyResolve += resolve;
        try
        {
            var plugin = Assembly.LoadFrom(paths[2]);
            var probe = Assembly.LoadFrom(paths[3]).GetType("NativeTrailDropdownProbe", true);
            probe.GetMethod("Run").Invoke(null, new object[] { plugin });
        }
        finally { AppDomain.CurrentDomain.AssemblyResolve -= resolve; }
    }
}
#else
using System.Runtime.Serialization;
using System.Xml.Linq;
using Assets.Scripts.Settings;
using Assets.Scripts.UI;
using Assets.Scripts.UI.Settings;
using BepInEx.Configuration;
using HarmonyLib;
using Jundroo.Common.Settings;
using Jundroo.Juicy;
using Jundroo.Juicy.Widgets;
using TMPro;
using UnityEngine;
using UnityEngine.EventSystems;
using UnityEngine.UI;
using GameRoot = Assets.Scripts.Game;
using Object = UnityEngine.Object;

public static class NativeTrailDropdownProbe
{
    private const BindingFlags Any = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance;
    private static readonly string[] Ids = { "Legacy", "Volume", "Contrail" };
    private static readonly string[] Labels = { "Layered Puffs", "Volumetric Smoke", "Soft Contrail" };

    // The test supplies the widget hierarchy and events without loading the game's artwork or fonts.
    private const string Layout = @"
        <Xml><Stylesheets><Stylesheet><Templates>
          <Template templateId='setting-row'>
            <Empty><Empty id='setting'/><Empty id='tooltip'/></Empty>
          </Template>
          <Template templateId='control-spinner-button'>
            <Empty><Text id='label-text'/><Button id='prev-button'/><Text id='value-text'/><Button id='next-button'/></Empty>
          </Template>
          <Template templateId='control-dropdown'>
            <Empty><Text id='label-text'/><Instance templateId='dropdown'/></Empty>
          </Template>
          <Template templateId='dropdown' maxPanelHeight='300' optionClass=''>
            <Empty script='Assets.Scripts.UI.DropdownScript'>
              <Button id='dropdown-button' onClick='OnDropdownButtonClicked'><Text id='dropdown-label'/></Button>
              <Empty id='dropdown-panel' startVisible='false'>
                <ScrollView id='scroll-view'><Empty id='options-list'/></ScrollView>
              </Empty>
            </Empty>
          </Template>
          <Template templateId='dropdown-item' optionId='' optionValue=''>
            <Empty height='32' data='@optionId' onClick='OnItemClicked'><Text text='@optionValue'/></Empty>
          </Template>
        </Templates></Stylesheet></Stylesheets><Widgets>
          <Empty><Empty id='panel'>
            <Empty id='header'><Text id='header-text' text='Settings'/></Empty>
            <Empty id='settings-container'/>
            <Button id='CloseButton'/><Button id='ApplyButton' onClick='OnApplyClicked'/>
            <Button id='DiscardButton' onClick='OnDiscardClicked'/>
          </Empty></Empty>
        </Widgets></Xml>";

    private sealed class Resources : IResourceLoader
    {
        public Type GetScriptType(string name) => typeof(DropdownScript).Assembly.GetType(name, true);
        public GameObject LoadWidgetGameObject(string name)
        {
            var go = new GameObject(name, typeof(RectTransform));
            switch (name)
            {
                case "Text":
                    go.SetActive(false);
                    go.AddComponent<TextMeshProUGUI>();
                    go.AddComponent<TextWidget>();
                    break;
                case "Button":
                    go.AddComponent<Image>();
                    go.AddComponent<Button>();
                    go.AddComponent<ButtonWidget>();
                    break;
                case "ScrollView":
                    go.AddComponent<ScrollRect>().viewport = (RectTransform)go.transform;
                    go.AddComponent<ScrollViewWidget>();
                    break;
                default: go.AddComponent<Widget>(); break;
            }
            return go;
        }
        public AudioClip LoadAudioClip(string path) => throw new NotSupportedException(path);
        public TMP_FontAsset LoadFont(string path) => throw new NotSupportedException(path);
        public Material LoadMaterial(string path) => throw new NotSupportedException(path);
        public Sprite LoadSprite(string path) => throw new NotSupportedException(path);
        public Texture LoadTexture(string path) => throw new NotSupportedException(path);
        public XElement LoadXml(string path) => throw new NotSupportedException(path);
    }

    private static void Check(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException(message);
    }

    private static T Empty<T>() => (T)FormatterServices.GetUninitializedObject(typeof(T));

    // Unity Edit Mode has no end-of-frame queue for the obsolete spinner.
    private static bool DestroyInEditor(Widget __instance)
    {
        Object.DestroyImmediate(__instance.gameObject);
        return false;
    }

    private static void Click(Widget target)
    {
        Check(target.Visible && target.gameObject.activeInHierarchy && target.Interactable, "Hidden or disabled " + target.Id);
        target.OnPointerClick(new PointerEventData(null));
    }

    private static void Exercise(Setting setting, int original, int next, bool apply, string path)
    {
        var host = new GameObject("Trail settings", typeof(RectTransform), typeof(Canvas));
        try
        {
            var dialog = host.AddComponent<SettingsDialogScript>();
            var context = new WidgetContext((RectTransform)host.transform, dialog, new Resources(), null);
            var root = context.LoadWidgetFromXml(XElement.Parse(Layout), null);
            dialog.OnWidgetInitialized(root);
            dialog.Panel.Visible = true;
            var container = root.FindWidget("settings-container");
            typeof(SettingsDialogScript).GetMethod("CreateSettingsWidget", Any)
                .Invoke(dialog, new object[] { setting, container });
            var row = container.Widgets.Single();
            var control = row.FindWidget("setting").Widgets.Single(w => w.Visible);
            var dropdown = control.GetComponentsInChildren<DropdownScript>(true).Single();
            var panel = control.FindWidget("dropdown-panel");
            var items = panel.FindWidget("options-list").Widgets;
            var label = control.FindWidget<TextWidget>("dropdown-label");
            var save = root.FindWidget("ApplyButton");
            var discard = root.FindWidget("DiscardButton");
            Check(control.FindWidget<TextWidget>("label-text").Text == setting.DisplayName &&
                row.FindWidget("tooltip").Tooltip == setting.Description, "Setting label or tooltip lost");
            Check(dropdown.Options.Select(x => x.Id).SequenceEqual(Ids) && items.Select(x => x.Data).SequenceEqual(Ids) &&
                items.Select(x => x.Widgets.OfType<TextWidget>().Single().Text).SequenceEqual(Labels), "Incorrect options or order");
            Check(!panel.Visible && dropdown.SelectedId == Ids[original] && label.Text == Labels[original] &&
                !save.Visible && !discard.Visible && !dialog.PendingChanges, "Incorrect initial selection or pending state");
            string before = File.ReadAllText(path);
            Click(control.FindWidget("dropdown-button"));
            Check(panel.Visible && panel.Height > 0, "Dropdown did not open");
            Click(items[next]);
            bool changed = original != next;
            Check(!panel.Visible && dropdown.SelectedId == Ids[next] && label.Text == Labels[next] &&
                ((IEnumSetting)setting).DisplayValue == Ids[next], "Selection did not reach the setting");
            Check(dialog.PendingChanges == changed && save.Visible == changed && discard.Visible == changed &&
                setting.PendingChange == changed && File.ReadAllText(path) == before, "Incorrect pre-Apply state");
            if (changed) Click(apply ? save : discard);
            int final = apply ? next : original;
            Check(!dialog.PendingChanges && !save.Visible && !discard.Visible && !setting.PendingChange &&
                ((IEnumSetting)setting).DisplayValue == Ids[final], "Incorrect final setting");
            Check(apply ? File.ReadAllLines(path).Contains("SmokeTrail = " + Ids[final]) :
                File.ReadAllText(path) == before, "Config did not follow Apply or Discard");
            Debug.Log("NATIVE_DROPDOWN " + Ids[original] + " -> " + Ids[next] + (apply ? " Apply" : " Discard"));
        }
        finally { Object.DestroyImmediate(host); }
    }

    public static void Run(Assembly plugin)
    {
        var path = Path.Combine(Path.GetDirectoryName(typeof(NativeTrailDropdownProbe).Assembly.Location),
            Guid.NewGuid().ToString("N") + ".cfg");
        var harmony = new Harmony("offline.sp2.trail-dropdown");
        var gameField = typeof(GameRoot).GetField("_instance", Any);
        var previous = gameField.GetValue(null);
        var visuals = plugin.GetType("SP2MissileSmoke.MissileVisualSettings", true);
        var corePath = typeof(BepInEx.Paths).GetProperty("BepInExConfigPath", Any);
        var previousPath = corePath.GetValue(null);
        try
        {
            // Do not start a game or allow the settings dialog to save any game preferences.
            corePath.SetValue(null, path + ".core");
            var game = Empty<GameRoot>();
            var settings = Empty<SettingsManager>();
            var gameplay = Empty<GameSettings>();
            var quality = Empty<GameQualitySettings>();
            typeof(GameSettings).GetProperty("Categories").SetValue(gameplay, Array.Empty<SettingsCategory>());
            typeof(GameQualitySettings).GetProperty("Categories").SetValue(quality, Array.Empty<SettingsCategory>());
            typeof(SettingsManager).GetField("_gameplay", Any).SetValue(settings, gameplay);
            typeof(SettingsManager).GetField("_quality", Any).SetValue(settings, quality);
            typeof(GameRoot).GetProperty("Settings").SetValue(game, settings);
            gameField.SetValue(null, game);
            harmony.Patch(typeof(Widget).GetMethod("Destroy", Type.EmptyTypes),
                prefix: new HarmonyMethod(typeof(NativeTrailDropdownProbe).GetMethod(nameof(DestroyInEditor), Any)));
            harmony.CreateClassProcessor(plugin.GetType("SP2MissileSmoke.SmokeTrailDropdownPatch", true)).Patch();

            Setting Open()
            {
                var config = new ConfigFile(path, false);
                visuals.GetMethod("BindConfig", Any).Invoke(null, new object[] { config });
                var category = (SettingsCategory)visuals.GetProperty("Instance", Any).GetValue(null);
                category.Initialize();
                return category.Settings.Single(x => x.XmlName == "smokeTrail");
            }
            var trail = Open();
            Exercise(trail, 1, 1, false, path);
            Exercise(trail, 1, 2, false, path);
            Exercise(trail, 1, 0, true, path);
            Exercise(Open(), 0, 2, true, path);
            Exercise(Open(), 2, 1, true, path);
            Exercise(Open(), 1, 0, false, path);
        }
        finally
        {
            harmony.UnpatchSelf();
            gameField.SetValue(null, previous);
            visuals.GetMethod("Shutdown", Any).Invoke(null, null);
            corePath.SetValue(null, previousPath);
            if (File.Exists(path + ".core")) File.Delete(path + ".core");
            if (File.Exists(path)) File.Delete(path);
        }
        Debug.Log("NATIVE_DROPDOWN_PASS");
    }
}
#endif
