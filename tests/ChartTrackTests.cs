using System;
using System.Diagnostics;
using Assets.Scripts.Flight.Combat;
using Assets.Scripts.Flight.Combat.Teams;
using Assets.Scripts.Flight.WorldObjects.Combat.Targets;
using Assets.Scripts.Multiplayer;
using SP2MissileOptimization.Map;
using UnityEngine;

internal static class ChartTrackTests
{
    private static MapContact Contact(Target target, Vector3 local, AggressionLevel reputation)
    {
        // Map a shifted scene onto absolute X/Z coordinates. Range is measured from the local craft.
        var tracked = new TrackedTarget { Target = target, AggressionLevel = reputation };
        return new MapContact(tracked, local, new Vector3(5000, 0, -8000), Vector3.zero);
    }

    internal static void Run(Action<bool, string> check)
    {
        var player = new PlayerTarget { Name = "Sky" };
        var missile = new EnemyWeaponMissileTarget { Name = "M" };
        var high = Contact(player, new Vector3(1, 100, 0), AggressionLevel.Neutral);
        var low = Contact(missile, new Vector3(30, 0, 0), AggressionLevel.Hostile);
        var tracks = new ChartTracks();
        tracks.Begin();
        tracks.See(high, Vector3.up, null);
        tracks.See(low, Vector3.right, player);
        tracks.Finish(10, false);
        check(tracks.Ordered[0].Contact.Instance == missile && tracks.Find(missile).Rank == 1,
            "3D range, not the smaller map-plane range, ranks the nearest label");
        check(tracks.Find(missile).LabelForDistance().Contains("30 m"), "sub-kilometre labels resolve metres");
        check(tracks.Find(player).ChartLabel(true,10).Contains("高度 90 m") &&
            tracks.Find(player).ChartLabel(false,10).Contains("Alt 90 m"), "chart label uses sea level and changes language");
        check(tracks.Find(missile).LinkedTarget == player, "confirmed map link retains the actual entity");
        var identity = tracks.Find(missile);
        foreach (var t in tracks.Ordered) t.Project(new Vector3(5000, 0, -8000), new Vector2(300, 140), 1);
        check(tracks.TryLink(identity, out var point) && point == tracks.Find(player).ChartPoint &&
            point == new Vector2(301, 140) && identity.ChartPoint == new Vector2(330, 140),
            "the line ends at the same projected point as the visible symbol");
        tracks.Lose(player, 10.1f);
        check(!tracks.TryLink(identity, out _), "no line to a retained black icon");
        tracks.Lose(missile, 11.0f);
        tracks.Begin();
        tracks.See(high, Vector3.zero, null);
        tracks.Finish(15.99f, false);
        check(identity.Lost && identity.LinkedTarget == null && identity.Contact.WorldPosition.x == 5030 && identity.Rank == 0,
            "lost marker freezes absolute position, drops relationship and does not rank as live");
        tracks.Begin();
        tracks.See(Contact(missile, new Vector3(99, 0, 0), AggressionLevel.Friendly), Vector3.zero, null);
        tracks.See(high, Vector3.zero, null);
        tracks.Finish(15.999f, false);
        check(ReferenceEquals(tracks.Find(missile), identity) && !identity.Lost &&
            identity.Contact.WorldPosition.x == 5099 && identity.Contact.Reputation == AggressionLevel.Friendly,
            "rediscovery reuses the marker at current position with current reputation");
        tracks.Begin();
        tracks.See(high, Vector3.zero, null);
        tracks.Finish(17f, true);
        check(tracks.Find(missile) == null, "changing radar filter hides excluded contacts immediately");
        tracks.Begin();
        tracks.Finish(20f, false);
        tracks.Begin();
        tracks.Finish(24.999f, false);
        check(tracks.Find(player)?.Lost == true, "lost position persists just below five seconds");
        tracks.Begin();
        tracks.Finish(25f, false);
        check(tracks.Find(player) == null && tracks.Ordered.Count == 0, "five seconds removes the last-known icon");
        check(ChartProjection.Point(new Vector3(120, 900, 400), new Vector3(100, 12, 340),
            new Vector2(300, 200), 2) == new Vector2(310, 170), "absolute chart projects east right and north up");
        check(Math.Abs(ChartProjection.HorizontalRange(500, new Vector3(30, 40, 0)) - 300) < .01f &&
            Math.Abs(ChartProjection.HorizontalRange(500, new Vector3(30, -40, 0)) - 300) < .01f &&
            ChartProjection.HorizontalRange(500, Vector3.up) == 0, "elevation and depression use the same horizontal projection");
        check(ChartProjection.ScaleBar(1080) == 1000 && ChartProjection.ScaleBar(800) == 500 &&
            ChartProjection.ScaleBar(45) == 20, "scale bar uses readable world distances as zoom changes");
        var inset = new Rect(270, 55, 480, 270);
        check(ChartProjection.TryInsetPoint(new Vector3(.5f,.5f,8), inset.size, out var pixel) &&
            inset.position + pixel == inset.center, "centered target on a moved inset");
        check(ChartProjection.TryInsetPoint(new Vector3(.25f,.75f,1), inset.size * 2, out pixel) &&
            pixel == new Vector2(240,135), "target projected to resized GUI coordinates");
        check(!ChartProjection.TryInsetPoint(new Vector3(.5f,.5f,-1), inset.size, out pixel) &&
            !ChartProjection.TryInsetPoint(new Vector3(1.1f,.5f,1), inset.size, out pixel), "hide targets behind or outside the inset");
        CheckLinkClipping(check);
        CheckLinkStrokes(check);
        var salvo = new ChartSalvoSize();
        var first = new MissileWeaponSystem();
        var second = new MissileWeaponSystem();
        salvo.Sync(first);
        salvo.Count = 8;
        salvo.ChosenOnMap(second);
        salvo.Sync(second);
        check(salvo.Count == 8, "map selection survives a later native state sample");
        salvo.Sync(second, true);
        check(salvo.Count == 1, "selecting the same group from the native HUD resets salvo size");
        salvo.Count = 16;
        salvo.Sync(first);
        check(salvo.Count == 1, "native group changes between samples reset salvo size");
        CheckDenseScene(check);
    }

    private static void CheckLinkClipping(Action<bool, string> check)
    {
        var inset = new Rect(0, 0, 480, 270);
        var start = inset.center;
        var end = new Vector2(40, 405);
        check(ChartProjection.ClipLine(inset, 1, ref start, ref end) && start == inset.center &&
            end.y == 269.5f && Math.Abs(end.x - 140.37037f) < .001f,
            "a diagonal link to an off-screen contact stops at the inset edge without changing slope");

        var sea = new Rect(0, 35, 2560, 1455);
        start = new Vector2(900, 1800);
        end = new Vector2(900, -100);
        check(ChartProjection.ClipLine(sea, 1, ref start, ref end) &&
            start == new Vector2(900, 1489.5f) && end == new Vector2(900, 35.5f),
            "a crossing line clears both full-screen menus even when both contacts are outside");
        start = new Vector2(-10000, 45);
        end = new Vector2(20000, 45);
        check(ChartProjection.ClipLine(inset, 1, ref start, ref end) &&
            start == new Vector2(.5f, 45) && end == new Vector2(479.5f, 45),
            "horizontal links span only the visible width after zooming");
        start = new Vector2(20, 30);
        end = new Vector2(320, 160);
        check(ChartProjection.ClipLine(inset, 1, ref start, ref end) &&
            start == new Vector2(20, 30) && end == new Vector2(320, 160), "visible links keep both anchors");
        start = new Vector2(-10, 12);
        end = new Vector2(-10, 300);
        check(!ChartProjection.ClipLine(inset, 1, ref start, ref end), "skip parallel links outside the chart");
        end = new Vector2(5, -20);
        check(!ChartProjection.ClipLine(inset, 1, ref start, ref end), "skip links that pass outside a corner");
    }

    private static void CheckLinkStrokes(Action<bool, string> check)
    {
        // Full chart at 150% UI scale. All five links used to exceed the horizontal
        // room to the right of the blue marker, even with both markers visible.
        var view = new Rect(0, 0, 2560, 1432);
        var origin = new Vector2(0, 42);
        var full = new ChartLinkStroke(view, origin, 1.5f);
        int[,] examples = { {1619,253,1084,1424}, {1637,306,1272,1326}, {1653,338,1359,1300},
            {1693,333,1481,1283}, {1695,341,1509,1340} };
        for (int i = 0; i < examples.GetLength(0); i++)
        {
            var a = new Vector2(examples[i,0], examples[i,1]) - origin;
            var b = new Vector2(examples[i,2], examples[i,3]) - origin;
            CheckStroke(check, full, view, origin, a, b, a, b, 2);
        }
        var top = new Vector2(1817, 785);
        var bottom = new Vector2(1821, 1223);
        CheckStroke(check, full, view, origin, top, bottom, top, bottom, 2);
        CheckStroke(check, full, view, origin, new Vector2(3300, 420), new Vector2(200, 420),
            new Vector2(2559, 420), new Vector2(200, 420), 2);
        check(!full.TryTransform(top, top, out _) &&
            !full.TryTransform(new Vector2(-50, 200), new Vector2(-50, 600), out _),
            "skip zero length strokes and segments entirely outside the chart");

        var inset = new Rect(0, 0, 819.2f, 461);
        var moved = new Vector2(1732.8f, 45.5f);
        foreach (float scale in new[] { .75f, 1f, 1.25f, 1.5f, 1.75f, 2f })
        {
            var stroke = new ChartLinkStroke(inset, moved, scale);
            float width = Math.Max(1.5f, 4 * scale / 3);
            float margin = width / 2;
            CheckStroke(check, stroke, inset, moved, new Vector2(700, 1000), new Vector2(700, 33),
                new Vector2(700, inset.height - margin), new Vector2(700, 33), width);
            CheckStroke(check, stroke, inset, moved, new Vector2(-30, -30), new Vector2(500, 500),
                new Vector2(margin, margin), new Vector2(inset.height - margin, inset.height - margin), width);
        }
    }

    private static void CheckStroke(Action<bool, string> check, ChartLinkStroke stroke, Rect view, Vector2 origin,
        Vector2 a, Vector2 b, Vector2 visibleA, Vector2 visibleB, float width)
    {
        Rect src = stroke.Source;
        check(view.Contains(src.min) && view.Contains(src.max), "texture fits before transformation");
        check(stroke.TryTransform(a, b, out var matrix), "visible segment produces a quad");
        Vector2 Project(float x, float y) => (Vector2)matrix.MultiplyPoint3x4(origin + new Vector2(x, y)) - origin;
        check((Project(src.xMin, src.center.y) - visibleA).magnitude < .002f &&
            (Project(src.xMax, src.center.y) - visibleB).magnitude < .002f, "both edge centres land on the clipped endpoints");
        foreach (float x in new[] { src.xMin, src.xMax })
        {
            Vector2 lo = Project(x, src.yMin), hi = Project(x, src.yMax);
            check(Math.Abs((hi - lo).magnitude - width) < .002f, "scaled stroke has consistent thickness");
            foreach (var p in new[] { lo, hi })
                check(p.x >= -.002f && p.y >= -.002f && p.x <= view.width + .002f && p.y <= view.height + .002f,
                    "all rendered corners stay inside the map");
        }
    }

    private static void CheckDenseScene(Action<bool, string> check)
    {
        var contacts = new MapContact[512];
        for (int i = 0; i < contacts.Length; ++i)
            contacts[i] = Contact(new EnemyWeaponMissileTarget { Name = "M" + i },
                new Vector3(512 - i, i % 20, i % 9), AggressionLevel.Hostile);
        var tracks = new ChartTracks();
        var timer = Stopwatch.StartNew();
        for (int sweep = 0; sweep < 60; sweep++)
        {
            tracks.Begin();
            foreach (var contact in contacts) tracks.See(contact, Vector3.forward, null);
            tracks.Finish(sweep * .08f, false);
        }
        timer.Stop();
        bool sorted = tracks.Ordered.Count == contacts.Length;
        for (int i = 1; i < tracks.Ordered.Count; ++i)
            sorted &= tracks.Ordered[i - 1].Contact.Distance <= tracks.Ordered[i].Contact.Distance;
        check(sorted, "512 contacts remain sorted after repeated sweeps");
        tracks.Begin();
        for (int i = 0; i < contacts.Length; i += 2) tracks.See(contacts[i], Vector3.forward, null);
        tracks.Finish(5, false);
        check(tracks.Ordered.Count == 512 && tracks.Ordered[255].Rank == 256 && tracks.Ordered[256].Lost,
            "dense boundaries keep 256 live markers in rank order ahead of 256 frozen markers");
        tracks.Begin();
        for (int i = 0; i < contacts.Length; i += 2) tracks.See(contacts[i], Vector3.forward, null);
        tracks.Finish(10, false);
        check(tracks.Ordered.Count == 256 && tracks.Find(contacts[1].Instance) == null,
            "expiring a burst of old markers preserves all live markers");
        Console.WriteLine("Offline track bookkeeping: 512 contacts x 60 sweeps in {0} ms (no renderer).",
            timer.ElapsedMilliseconds);
    }
}
