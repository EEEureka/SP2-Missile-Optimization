using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using Assets.Scripts.Menu.MainMenu;
using Jundroo.Juicy.Widgets;

namespace SP2MissileOptimization
{
    internal static class PluginNewsTests
    {
        private static int _checks;
        private const string Highlight = "news-button-unseen";

        private static void Check(bool expected, string message)
        {
            if (!expected) throw new InvalidOperationException(message);
            _checks++;
        }

        private class Feed : HttpMessageHandler
        {
            internal int Requests;
            internal readonly Queue<Func<HttpResponseMessage>> Pages = new Queue<Func<HttpResponseMessage>>();
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancel)
            {
                cancel.ThrowIfCancellationRequested();
                Requests++;
                Check(request.RequestUri.Query.EndsWith("page=" + Requests), "Expected the next release page");
                return Task.FromResult(Pages.Dequeue()());
            }

            internal void Page(string json, bool next = false, HttpStatusCode code = HttpStatusCode.OK)
            {
                Pages.Enqueue(() =>
                {
                    var response = new HttpResponseMessage(code) { Content = new StringContent(json) };
                    if (next) response.Headers.Add("Link", "<https://api.github.com/example>; rel=\"next\"");
                    return response;
                });
            }

            internal ReleaseNotice Get(string installed = "v1.0.0")
            {
                using (var client = new HttpClient(this, false))
                    return ReleaseNotice.CheckAsync(client, installed, CancellationToken.None).GetAwaiter().GetResult();
            }
        }

        private static string Entry(string tag, string preview = "false", string draft = "false") =>
            "{\"tag_name\":\"" + tag + "\",\"prerelease\":" + preview + ",\"draft\":" + draft + "}";

        private static void VersionOrder()
        {
            string[] versions = { "1.0.0-alpha", "1.0.0-alpha.2", "1.0.0-alpha.10", "1.0.0-beta", "1.0.0", "1.1.0-alpha.1" };
            for (int i = 1; i < versions.Length; i++)
                Check(ReleaseNumber.Parse(versions[i]).CompareTo(ReleaseNumber.Parse(versions[i - 1])) > 0, "Version order " + versions[i]);
            Check(ReleaseNumber.Parse("v1.2.3+abc").CompareTo(ReleaseNumber.Parse("1.2.3+xyz")) == 0, "Build metadata precedence");
            foreach (string bad in new[] { "", "1.2", "v1.2.3.4", "01.0.0", "1.0.0-alpha.01", "1.0.0-<color>" })
                Check(ReleaseNumber.Parse(bad) == null, "Malformed version " + bad);
        }

        private static ReleaseNotice FeedChecks()
        {
            var feed = new Feed();
            Check(feed.Get("?") == null && feed.Requests == 0, "Unknown installed version");
            feed.Page("[" + Entry("v1.2.0-alpha.1", "true") + "," + Entry("v9.0.0", "false", "true") + "]", true);
            feed.Page("[" + Entry("v1.2.0-alpha.10", "true") + ",{},42," + Entry("bad-version") + "]");
            ReleaseNotice alpha = feed.Get();
            Check(alpha?.Version.Label == "1.2.0-alpha.10", "Newest published release across pages");
            Check(alpha.Text().Contains("This is a prerelease. Features may be unstable.") &&
                alpha.Text().Contains("You can turn off plugin update notices in Settings."), "Alpha copy");
            feed = new Feed();
            feed.Page("[" + Entry("v1.2.0") + "]");
            var stable = feed.Get(alpha.Version.Label);
            Check(stable?.Version.Label == "1.2.0" && !stable.Text().Contains("prerelease") &&
                stable.Text().Contains("You can turn off plugin update notices in Settings."), "Stable replaces alpha");
            foreach (string installed in new[] { "v1.2.0", "v1.2.1" })
            {
                feed = new Feed();
                feed.Page("[" + Entry("v1.2.0") + "]");
                Check(feed.Get(installed) == null, "Same or older release");
            }
            foreach (var failure in new Func<HttpResponseMessage>[] {
                () => throw new HttpRequestException(), () => throw new TaskCanceledException(),
                () => new HttpResponseMessage(HttpStatusCode.Forbidden),
                () => new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("not-json") } })
            {
                feed = new Feed();
                feed.Page("[" + Entry("v1.2.0") + "]", true);
                feed.Pages.Enqueue(failure);
                Check(feed.Get() == null, "A failed check must not publish a partially retrieved release");
            }
            return alpha;
        }

        private static void PanelChecks(ReleaseNotice notice)
        {
            UpdateSettings.Instance.NoticesEnabled = true;
            var button = new Widget();
            var flyout = new Widget();
            var news = new NewsScript { Widget = new Widget { Root = new Widget { Button = button }, Flyout = flyout } };
            var field = new TextWidget { Text = "Game news" };
            PluginNewsPanel.Attach(news, field, field.Text);
            var panel = PluginNewsPanel.Current;
            panel.ShowRelease(notice);
            Check(field.Text == "Game news\n\n" + notice.Text() && button.HasClass(Highlight) && flyout.Opens == 1, "Native first and unread opens");
            // Closing the flyout and returning to the menu does not click the news button.
            button = new Widget();
            flyout = new Widget();
            field = new TextWidget { Text = "Game news" };
            news = new NewsScript { Widget = new Widget { Root = new Widget { Button = button }, Flyout = flyout } };
            PluginNewsPanel.Attach(news, field, "Game news");
            panel = PluginNewsPanel.Current;
            panel.ShowRelease(notice);
            Check(UpdateSettings.Instance.LastRead.Value == null && button.HasClass(Highlight) && flyout.Opens == 0, "Re-entered menu keeps unread without reopening");
            UpdateSettings.Instance.NoticesEnabled = false;
            panel.SyncSetting();
            UpdateSettings.Instance.NoticesEnabled = true;
            panel.SyncSetting();
            panel.ShowRelease(notice);
            Check(button.HasClass(Highlight) && flyout.Opens == 0 && UpdateSettings.Instance.LastRead.Value == null, "Re-enabling preserves unread without reopening");
            panel.NativeTextChanged("Late game news");
            Check(field.Text == "Late game news\n\n" + notice.Text(), "Late game callback preserves plugin once");
            panel.Read(button);
            Check(UpdateSettings.Instance.LastRead.Value == notice.Version.Label && !button.HasClass(Highlight), "Read without native notification key");
            panel.ShowRelease(notice);
            Check(!button.HasClass(Highlight) && flyout.Opens == 0, "A previously read release does not reopen");
            UpdateSettings.Instance.LastRead.Value = "";
            panel.ShowRelease(notice);
            NewsScript.CurrentNotificationKey = "native-unread";
            button.AddClass(Highlight);
            panel.NativeTextChanged("Native version");
            panel.Read(button);
            Check(button.HasClass(Highlight), "Clearing plugin state preserves native unread");
            UpdateSettings.Instance.NoticesEnabled = false;
            panel.SyncSetting();
            Check(field.Text == "Native version" && button.HasClass(Highlight), "Disabling plugin news restores native text and unread");
            panel.NativeTextChanged("Game news after disabling");
            Check(!field.Text.Contains("Missile Optimization"), "A later game callback cannot revive a disabled notice");
            UnityEngine.Object.Destroy(news);
            PluginNewsPanel.RefreshNativeText(news, "Native request completed after leaving the menu");
            Check(!field.Text.Contains("after leaving"), "A destroyed Unity menu is ignored by the late callback");
        }

        private static void MissingUi()
        {
            new HarmonyLib.Harmony(Plugin.PluginGuid).CreateClassProcessor(typeof(PluginNewsTests)).Patch();
            HarmonyLib.Harmony.MissingHook = typeof(PluginNewsPatches);
            var news = PluginNewsPatches.Install(new BepInEx.Configuration.ConfigFile());
            Check(news == null && UpdateSettings.Instance == null, "Incompatible menu disables the optional feature");
            Check(HarmonyLib.Harmony.Owners.SetEquals(new[] { Plugin.PluginGuid }), "Partial news patches are removed and other patches survive");
        }

        public static void Main()
        {
            VersionOrder();
            PanelChecks(FeedChecks());
            MissingUi();
            Console.WriteLine("Plugin update notice checks passed: " + _checks);
        }
    }
}
