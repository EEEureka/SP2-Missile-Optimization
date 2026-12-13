using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.Serialization;
using Assets.Scripts.Flight.Combat;
using Assets.Scripts.Flight.UI.Targeting;
using Assets.Scripts.Flight.WorldObjects.Combat.Targets;
using Assets.Scripts.Multiplayer;
using HarmonyLib;
using Jundroo.Juicy.Widgets;
using SP2MissileOptimization.Hud;
using UnityEngine;
using UnityEngine.UI;

internal static class HudTests
{
    public static void Main(string[] paths)
    {
        AppDomain.CurrentDomain.AssemblyResolve += (s, e) =>
        {
            string file = new AssemblyName(e.Name).Name + ".dll";
            string path = paths.Select(dir => Path.Combine(dir, file)).FirstOrDefault(File.Exists);
            return path == null ? null : Assembly.LoadFrom(path);
        };
        Run();
    }

    private static void Check(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private static void Run()
    {
        var missile = (Target)FormatterServices.GetUninitializedObject(typeof(EnemyWeaponMissileTarget));
        var bomb = (Target)FormatterServices.GetUninitializedObject(typeof(EnemyWeaponBombTarget));
        var player = (Target)FormatterServices.GetUninitializedObject(typeof(PlayerTarget));
        player.Name = missile.Name = "Missile · Sample";
        string text = MissileHudPatch.DisplayName(missile);
        Check(text == "Sample" && missile.Name == "Missile · Sample", "The game name must stay intact");
        Check(ReferenceEquals(text, MissileHudPatch.DisplayName(missile)), "Unchanged labels should be reused");
        Check(MissileHudPatch.DisplayName(player) == player.Name, "Players can use the same prefix");
        bomb.Name = "Bomb · Sample";
        Check(MissileHudPatch.DisplayName(bomb) == "Sample" && bomb.Name == "Bomb · Sample", "Short bomb label");
        player.Name = bomb.Name;
        Check(MissileHudPatch.DisplayName(player) == player.Name, "Player name with bomb prefix changed");
        foreach (var empty in new[] { null, "", "  ", "Bomb ·", "Bomb ·   " })
        {
            bomb.Name = empty;
            Check(MissileHudPatch.DisplayName(bomb) == "Bomb", "Missing bomb name fallback");
        }
        foreach (var empty in new[] { null, "", "  ", "Missile ·", "Missile ·   " })
        {
            missile.Name = empty;
            Check(MissileHudPatch.DisplayName(missile) == "Missile", "Missing name fallback");
        }
        missile.Name = "Missile · 已改名 · B";
        Check(MissileHudPatch.DisplayName(missile) == "已改名 · B", "Changed labels and nested separators");
        missile.Name = "Sample";
        Check(MissileHudPatch.DisplayName(missile) == "Sample", "Already-short name");
        var getter = new CodeInstruction(OpCodes.Callvirt, typeof(Target).GetProperty("Name").GetGetMethod());
        var status = new CodeInstruction(OpCodes.Ldstr, "OBSCURED");
        var result = MissileHudPatch.Labels(new[] { getter, status }).ToArray();
        Check(result[0].opcode == OpCodes.Call && ((MethodInfo)result[0].operand).Name == "DisplayName" &&
            result[1].opcode == OpCodes.Ldstr && (string)result[1].operand == "OBSCURED", "Unexpected HUD rewrite");
        Console.WriteLine("PASS labels, cached text, real SP2 target types and HUD name read");

        var box = new TargetBoxScriptJuicy();
        var root = new Widget(null, "target-root-container");
        var parent = new ImageWidget(root);
        var shadow = new ImageWidget(parent).Image;
        var widget = new ImageWidget(parent, "box");
        var lockFill = new ImageWidget(root, "target-lock-fill").Image;
        var image = widget.Image;
        Sprite original = image.sprite;
        shadow.sprite = original;
        Sprite lockSprite = lockFill.sprite;
        box.TrackedTarget.Target = player;
        MissileHudPatch.Bind(box, widget);
        Check(shadow.enabled && image.overrideSprite == original && image.GetComponent<MissileHudFrame>() == null,
            "Player frame or shadow changed");
        box.TrackedTarget.Target = missile;
        MissileHudPatch.Bind(box, widget);
        var brackets = image.overrideSprite;
        Check(brackets != original && image.sprite == original, "Native sprite changed");
        Check(!shadow.enabled && shadow.overrideSprite == original && parent.Image.enabled &&
            image.enabled && lockFill.enabled && lockFill.overrideSprite == lockSprite,
            "Only the stock box shadow should be hidden");
        MissileHudPatch.Bind(box, widget);
        Check(!shadow.enabled && image.overrideSprite == brackets, "Repeated bind lost the shadow or sprite");
        CheckArt(image, brackets);
        box.TrackedTarget.Target = bomb;
        MissileHudPatch.Bind(box, widget);
        Check(!shadow.enabled && image.overrideSprite == brackets && image.sprite == original &&
            lockFill.enabled && lockFill.overrideSprite == lockSprite, "Bomb must use the same frame without stock shadow");
        CheckArt(image, brackets);
        Console.WriteLine("PASS bomb and missile share the same bracket sprite, mesh tint and lock diamond");
        box.TrackedTarget.Target = player;
        MissileHudPatch.Bind(box, widget);
        Check(shadow.enabled && image.overrideSprite == original, "Reused player box did not restore");
        box.TrackedTarget.Target = missile;
        MissileHudPatch.Bind(box, widget);
        var other = new Sprite();
        image.overrideSprite = other;
        Check(shadow.enabled, "Foreign override did not release the shadow");
        MissileHudPatch.Release(widget);
        MissileHudPatch.Bind(box, widget);
        Check(shadow.enabled && image.overrideSprite == other, "Third-party override lost");
        image.overrideSprite = null;
        MissileHudPatch.Bind(box, widget);
        image.sprite = other;
        Check(shadow.enabled && image.overrideSprite == other, "New base sprite hidden");
        MissileHudPatch.Bind(box, widget);
        Check(shadow.enabled, "Unrelated sibling hidden");
        MissileHudPatch.Release(widget);
        Check(image.overrideSprite == other, "Destroy did not restore the base sprite");
        image.sprite = original;
        MissileHudPatch.Bind(box, widget);
        MissileHudPatch.Release(widget);
        Check(shadow.enabled && image.overrideSprite == original, "Unbind left a hidden shadow");
        CheckShadowGuards(box, widget, shadow, other);
        MissileHudPatch.Bind(box, widget);
        Check(!shadow.enabled, "Shadow did not rebind");
        MissileHudPatch.Shutdown();
        Check(shadow.enabled && image.overrideSprite == original, "Shutdown did not restore the frame and shadow");
        Console.WriteLine("PASS UI recycling, foreign overrides, replacement, teardown and shutdown");
    }

    private static void CheckShadowGuards(TargetBoxScriptJuicy box, ImageWidget widget, Image shadow, Sprite other)
    {
        shadow.enabled = false;
        MissileHudPatch.Bind(box, widget);
        MissileHudPatch.Release(widget);
        Check(!shadow.enabled, "A disabled shadow was enabled on release");
        shadow.enabled = true;
        shadow.overrideSprite = other;
        MissileHudPatch.Bind(box, widget);
        Check(shadow.enabled && shadow.overrideSprite == other, "Shadow skin changed");
        MissileHudPatch.Release(widget);
        shadow.overrideSprite = null;

        var image = widget.Image;
        Action claim = () => { if (image.overrideSprite != other) image.overrideSprite = other; };
        image.RegisterDirtyVerticesCallback(claim);
        MissileHudPatch.Bind(box, widget);
        image.UnregisterDirtyVerticesCallback(claim);
        Check(shadow.enabled && image.overrideSprite == other, "Failed bind hid the shadow");
        image.overrideSprite = null;

        var parent = new ImageWidget();
        var earlier = new ImageWidget(parent).Image;
        var named = new ImageWidget(parent, "named-decoration").Image;
        var test = new ImageWidget(parent, "box");
        earlier.sprite = named.sprite = test.Image.sprite;
        MissileHudPatch.Bind(box, test);
        Check(earlier.enabled && named.enabled, "Hidden nonadjacent or named decoration");
        MissileHudPatch.Release(test);

        MissileHudPatch.Bind(box, widget);
        Check(!shadow.enabled, "Shadow was not hidden before component teardown");
        image.GetComponent<MissileHudFrame>().DestroyForTest();
        Check(shadow.enabled && image.overrideSprite == image.sprite, "Effect teardown did not restore shadow");
        Console.WriteLine("PASS native shadow, disabled and custom images, rejected bind and component teardown");
    }

    private static void CheckArt(Image image, Sprite brackets)
    {
        var vertices = new VertexHelper { Vertices = new[] {
            new UIVertex { uv0 = new Vector4(0,0,0,0), color = new Color32(20, 30, 40, 50) },
            new UIVertex { uv0 = new Vector4(1,1,0,0) }
        } };
        image.GetComponent<MissileHudFrame>().ModifyMesh(vertices);
        Check(vertices.Vertices[0].position.x == -33.75f && vertices.Vertices[1].position.x == 33.75f &&
            vertices.Vertices[0].position.y == -27 && vertices.Vertices[1].position.y == 27 &&
            vertices.Vertices[0].color.a == 50 && vertices.Vertices[0].color.g == 30, "Mesh bounds or tint");
        Color32[] pixels = brackets.Texture.Pixels;
        int solid = 0;
        for (int i = 0; i < pixels.Length; ++i)
        {
            int x = i % 160, y = i / 160;
            byte a = pixels[i].a;
            Check(a == pixels[y * 160 + 159 - x].a && a == pixels[(127 - y) * 160 + x].a, "Broken symmetry");
            if (a == 0) continue;
            if (a == 255) ++solid;
            float manhattan = (Math.Abs(x - 79.5f) + Math.Abs(y - 63.5f)) * 54f / 128f;
            Check(manhattan > 26f && manhattan < 33f, "Frame crosses the lock diamond or outer corners");
        }
        Check(solid > 1000 && MissileHudFrame.Coverage(0.55f, 0) == 255 &&
            MissileHudFrame.Coverage(0.35f, 0.2f) == 255 &&
            MissileHudFrame.Coverage(0.25f, 0.3f) == 0, "Arm length or angle");
        Console.WriteLine("PASS 54 px frame, parallel strokes, stock tint, clearance around 44 px diamond");
    }
}
