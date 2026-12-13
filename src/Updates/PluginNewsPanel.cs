using System;
using System.Linq;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Assets.Scripts.Menu.MainMenu;
using Assets.Scripts.Scenes.MainMenu;
using BepInEx.Configuration;
using HarmonyLib;
using Jundroo.Juicy.Widgets;
using UnityEngine;

namespace SP2MissileOptimization
{
    // The native download may finish before or after the plugin download.
    // Preserve its text separately so every refresh appends exactly one plugin announcement.
    internal sealed class PluginNewsPanel : MonoBehaviour
    {
        private const string UnseenClass = "news-button-unseen";
        internal static PluginNewsPanel Current { get; private set; }
        private static string _autoOpenedRelease;
        private TextWidget _text;
        private Widget _button, _flyout;
        private string _nativeText;
        private ReleaseNotice _notice;
        private CancellationTokenSource _request;
        private bool _addedHighlight, _showingNotice, _enabled;

        internal static void Attach(NewsScript script, TextWidget text, string cachedText)
        {
            if (text == null || UpdateSettings.Instance == null) return;
            Widget root = script.Widget?.FindParentWidget("main-ui");
            Widget button = root?.FindWidget("news-button");
            Widget flyout = script.Widget?.FindParentWidget("flyout-news");
            if (button == null || flyout == null) return;
            var panel = script.gameObject.AddComponent<PluginNewsPanel>();
            Current = panel;
            panel._text = text;
            panel._button = button;
            panel._flyout = flyout;
            panel._nativeText = cachedText ?? text.Text;
            panel.SyncSetting();
        }

        internal void NativeTextChanged(string text)
        {
            _nativeText = text;
            _showingNotice = false;
            Render();
        }

        internal static void RefreshNativeText(NewsScript script, string text)
        {
            if (script == null) return;
            var panel = script.GetComponent<PluginNewsPanel>();
            if (panel != null) panel.NativeTextChanged(text);
        }

        internal void SyncSetting()
        {
            bool enabled = UpdateSettings.Instance?.NoticesEnabled == true;
            if (_enabled == enabled) return;
            _enabled = enabled;
            if (enabled)
            {
                if (ReleaseNumber.Parse(Plugin.ReleaseVersion) != null) CheckForRelease();
            }
            else
            {
                _request?.Cancel();
                _notice = null;
                Render();
            }
        }

        private async void CheckForRelease()
        {
            using (var request = new CancellationTokenSource(TimeSpan.FromSeconds(12)))
            {
                _request = request;
                try
                {
                    ReleaseNotice notice = await Task.Run(async () =>
                    {
                        using (var client = new HttpClient { MaxResponseContentBufferSize = 8 * 1024 * 1024 })
                        {
                            client.DefaultRequestHeaders.UserAgent.ParseAdd("SP2-Missile-Optimization/" + Plugin.PluginVersion);
                            client.DefaultRequestHeaders.Accept.ParseAdd("application/vnd.github+json");
                            return await ReleaseNotice.CheckAsync(client, Plugin.ReleaseVersion, request.Token).ConfigureAwait(false);
                        }
                    }, request.Token);
                    if (this == null || Current != this || !_enabled || request.IsCancellationRequested || notice == null) return;
                    ShowRelease(notice);
                }
                catch (Exception)
                {
                    // Cancellation during a scene change and unavailable networking are normal.
                }
                finally
                {
                    if (ReferenceEquals(_request, request)) _request = null;
                }
            }
        }

        private bool Unread => _notice != null && UpdateSettings.Instance?.LastRead.Value != _notice.Version.Label;

        internal void ShowRelease(ReleaseNotice notice)
        {
            _notice = notice;
            Render();
            if (Unread && _autoOpenedRelease != notice.Version.Label)
            {
                _autoOpenedRelease = notice.Version.Label;
                _flyout.Show();
            }
        }

        internal void Read(Widget button)
        {
            if (_button != button || !Unread) return;
            UpdateSettings.Instance.LastRead.Value = _notice.Version.Label;
            Render();
        }

        private void Render()
        {
            if (_text == null || _button == null) return;
            if (_notice != null)
            {
                string header = string.IsNullOrEmpty(_nativeText) ? "" : _nativeText + "\n\n";
                _text.Text = header + _notice.Text();
                _showingNotice = true;
            }
            else if (_showingNotice)
            {
                _text.Text = _nativeText;
                _showingNotice = false;
            }
            if (Unread)
            {
                _addedHighlight |= _button.AddClass(UnseenClass);
            }
            else if (_addedHighlight)
            {
                string nativeKey = NewsScript.CurrentNotificationKey;
                if (nativeKey == null || Assets.Scripts.Game.Instance.Settings.App.SeenNotifications.Contains(nativeKey))
                    _button.RemoveClass(UnseenClass);
                _addedHighlight = false;
            }
        }

        private void OnDestroy()
        {
            _request?.Cancel();
            if (Current == this) Current = null;
        }
    }

    [HarmonyPatch]
    internal static class PluginNewsPatches
    {
        internal static Harmony Install(ConfigFile config)
        {
            var harmony = new Harmony(Plugin.PluginGuid + ".updates");
            try
            {
                UpdateSettings.Instance = new UpdateSettings(config);
                harmony.CreateClassProcessor(typeof(UpdateSettings)).Patch();
                harmony.CreateClassProcessor(typeof(PluginNewsPatches)).Patch();
                return harmony;
            }
            catch (Exception)
            {
                Shutdown(harmony);
                return null;
            }
        }

        internal static void Shutdown(Harmony harmony)
        {
            harmony.UnpatchSelf();
            UpdateSettings.Instance = null;
            if (PluginNewsPanel.Current != null)
            {
                PluginNewsPanel.Current.SyncSetting();
                UnityEngine.Object.Destroy(PluginNewsPanel.Current);
            }
        }

        [HarmonyPostfix, HarmonyPatch(typeof(NewsScript), nameof(NewsScript.OnWidgetInitialized))]
        private static void OnInitialized(NewsScript __instance, TextWidget ____newsText, string ____cachedWhatsNewText)
        {
            PluginNewsPanel.Attach(__instance, ____newsText, ____cachedWhatsNewText);
        }

        [HarmonyPostfix, HarmonyPatch(typeof(NewsScript), "SetNewsText")]
        private static void OnNativeNews(NewsScript __instance, string text) =>
            PluginNewsPanel.RefreshNativeText(__instance, text);

        [HarmonyPostfix, HarmonyPatch(typeof(NewsScript), "Start")]
        private static void OnNativeStart(NewsScript __instance, string ____cachedWhatsNewText)
        {
            if (____cachedWhatsNewText != null)
                PluginNewsPanel.RefreshNativeText(__instance, ____cachedWhatsNewText);
        }

        [HarmonyPostfix, HarmonyPatch(typeof(MainMenuUIScript), "OnNewsClicked")]
        private static void OnClicked(Widget widget)
        {
            if (PluginNewsPanel.Current != null) PluginNewsPanel.Current.Read(widget);
        }
    }
}
