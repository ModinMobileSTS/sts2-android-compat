#nullable enable
using System.Collections.Generic;
using Godot;
using HarmonyLib;

namespace STS2Mobile.Patches.Render;

// Spine sprites are animated through the native spine-godot SpineSprite node. Switching it to manual updates
// and advancing it every Nth frame keeps the animation (at a lower rate) while skipping most skeleton/mesh work.
public static class SpineThrottle
{
    private const string SpineSpriteClass = "SpineSprite";
    private const int UpdateModeManual = 2;
    private const string OriginalModeMeta = "sts2mobile_spine_mode";

    private static readonly List<Entry> Entries = [];
    private static bool _hooked;
    private static int _frame;

    private sealed class Entry(GodotObject sprite, int divisor)
    {
        public readonly GodotObject Sprite = sprite;
        public readonly int Divisor = divisor;
        public double Pending;
    }

    public static int Divisor(SpineRate rate) => rate switch
    {
        SpineRate.Half => 2,
        SpineRate.Third => 3,
        SpineRate.Frozen => 0,
        _ => 1
    };

    public static void Apply(Node root, SpineRate rate)
    {
        var divisor = Divisor(rate);
        if (divisor == 1) return;

        var count = 0;
        foreach (var sprite in FindSpineSprites(root))
        {
            if (!sprite.HasMeta(OriginalModeMeta)) sprite.SetMeta(OriginalModeMeta, sprite.Get("update_mode"));
            sprite.Set("update_mode", UpdateModeManual);
            if (divisor > 1) Entries.Add(new Entry(sprite, divisor));
            count++;
        }
        PatchHelper.Log($"Spine throttle {rate} applied to {count} sprite(s) under {root.Name}");

        if (_hooked || Entries.Count == 0) return;
        RenderPatches.OnEveryFrame(OnProcessFrame);
        _hooked = true;
    }

    // Gives the sprites under root their own update mode back
    public static void Restore(Node root)
    {
        foreach (var sprite in FindSpineSprites(root))
        {
            if (!sprite.HasMeta(OriginalModeMeta)) continue;
            sprite.Set("update_mode", sprite.GetMeta(OriginalModeMeta));
            sprite.RemoveMeta(OriginalModeMeta);
            Entries.RemoveAll(entry => entry.Sprite == sprite);
        }
    }

    private static IEnumerable<GodotObject> FindSpineSprites(Node root)
    {
        if (root.GetClass() == SpineSpriteClass) yield return root;
        foreach (var child in root.FindChildren("*", recursive: true, owned: false))
        {
            if (child.GetClass() == SpineSpriteClass) yield return child;
        }
    }

    private static void OnProcessFrame()
    {
        if (Engine.GetMainLoop() is not SceneTree tree) return;
        var delta = tree.Root.GetProcessDeltaTime();
        _frame++;

        for (var i = Entries.Count - 1; i >= 0; i--)
        {
            var entry = Entries[i];
            if (!GodotObject.IsInstanceValid(entry.Sprite))
            {
                Entries.RemoveAt(i);
                continue;
            }

            entry.Pending += delta;
            if (_frame % entry.Divisor != 0) continue;
            entry.Sprite.Call("update_skeleton", entry.Pending);
            entry.Pending = 0;
        }
    }
}

// The large animated portrait on the character select screen
internal static class CharacterSelectPortrait
{
    public static void Apply(Harmony harmony) =>
        RenderPatches.Patch(harmony, GameTypes.CharacterSelectScreenBg, "_Ready", typeof(CharacterSelectPortrait),
            postfix: nameof(AfterReady));

    private static void AfterReady(object __instance)
    {
        if (RenderOptions.PortraitAnimationRate == SpineRate.Full || __instance is not Node background) return;
        // The portrait scene is added after _Ready, so wait one frame
        Callable.From(() =>
        {
            if (GodotObject.IsInstanceValid(background)) SpineThrottle.Apply(background, RenderOptions.PortraitAnimationRate);
        }).CallDeferred();
    }
}
