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

    // A frozen sprite still runs this many frames first: in manual mode a sprite that has never been updated
    // has no pose and is not drawn at all (the character select portrait, Neow, Tezcatara)
    // Counted only while the sprite is on screen: a run loads its scene before showing it
    private const int FrozenWarmupFrames = 20;

    private static readonly List<Entry> Entries = [];
    private static bool _hooked;
    private static int _frame;

    private sealed class Entry(GodotObject sprite, int divisor)
    {
        public readonly GodotObject Sprite = sprite;
        public readonly int Divisor = divisor;
        public double Pending;
        public int Warmup = FrozenWarmupFrames;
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
            // Already throttled (the random character pick adds a portrait without clearing the container):
            // a second entry would advance the sprite twice per tick
            if (sprite.HasMeta(OriginalModeMeta)) continue;
            sprite.SetMeta(OriginalModeMeta, sprite.Get("update_mode"));
            sprite.Set("update_mode", UpdateModeManual);
            Entries.Add(new Entry(sprite, divisor));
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

            if (entry.Divisor == 0)
            {
                entry.Sprite.Call("update_skeleton", delta);
                if (entry.Sprite is CanvasItem { } item && !item.IsVisibleInTree()) continue;
                if (--entry.Warmup <= 0) Entries.RemoveAt(i);
                continue;
            }

            entry.Pending += delta;
            if (_frame % entry.Divisor != 0) continue;
            entry.Sprite.Call("update_skeleton", entry.Pending);
            entry.Pending = 0;
        }
    }
}

// The large animated portrait on the character select screen. The screen puts a new portrait scene into its
// AnimatedBg container every time a character is picked, so slow down whatever that container holds afterwards.
internal static class CharacterSelectPortrait
{
    public static void Apply(Harmony harmony)
    {
        foreach (var method in new[] { "SelectCharacter", "OnLocalCharacterChangedForRandom" })
            RenderPatches.Patch(harmony, GameTypes.CharacterSelectScreen, method, typeof(CharacterSelectPortrait),
                postfix: nameof(AfterPortraitChanged));
    }

    private static void AfterPortraitChanged(object __instance)
    {
        if (RenderOptions.PortraitAnimationRate == SpineRate.Full) return;
        if (Traverse.Create(__instance).Field("_bgContainer").GetValue() is not Node container) return;
        // The portrait's sprites are set up during its _Ready, so wait one frame
        Callable.From(() =>
        {
            if (GodotObject.IsInstanceValid(container)) SpineThrottle.Apply(container, RenderOptions.PortraitAnimationRate);
        }).CallDeferred();
    }
}
