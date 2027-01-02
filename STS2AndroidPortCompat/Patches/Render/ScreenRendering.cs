#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Godot;
using HarmonyLib;

namespace STS2Mobile.Patches.Render;

// The current room keeps rendering behind the 85% opaque map screen and behind full-screen in-run screens
// (deck view, draw/discard pile, card selection at the smith or merchant, card rewards...). Hide it while one
// of them fully covers it.
internal static class HideRoomBehindScreens
{
    private static readonly string[] Backstops =
    [
        "GlobalUi/CapstoneScreenContainer/CapstoneBackstop",
        "GlobalUi/OverlayScreensContainer/OverlayBackstop"
    ];

    private static readonly PropertyInfo? MapIsOpen = GameTypes.MapScreen == null ? null : AccessTools.Property(GameTypes.MapScreen, "IsOpen");
    private static bool _hiddenByUs;

    public static void Apply(Harmony harmony)
    {
        RenderPatches.Patch(harmony, GameTypes.MapScreen, "Open", typeof(HideRoomBehindScreens), postfix: nameof(AfterMapOpen));
        RenderPatches.Patch(harmony, GameTypes.MapScreen, "Close", typeof(HideRoomBehindScreens), prefix: nameof(BeforeMapClose));
    }

    public static void Hook() => RenderPatches.OnEveryFrame(UpdateOverlays);

    private static CanvasItem? RoomContainer(Node mapScreen) =>
        mapScreen.GetParent()?.GetParent()?.GetNodeOrNull<CanvasItem>("RoomContainer");

    private static void AfterMapOpen(object __instance)
    {
        if (!RenderOptions.HideRoomBehindScreens || __instance is not Node map) return;
        // Wait for the backstop fade-in (0.25 s) before hiding the room
        RenderPatches.After(map, 0.3, () =>
        {
            if (!GodotObject.IsInstanceValid(map) || MapIsOpen?.GetValue(map) is not true) return;
            if (RoomContainer(map) is { } room) room.Visible = false;
        });
    }

    private static void BeforeMapClose(object __instance)
    {
        if (__instance is Node map && RoomContainer(map) is { Visible: false } room) room.Visible = true;
    }

    private static void UpdateOverlays()
    {
        if (Engine.GetMainLoop() is not SceneTree tree) return;
        if (tree.Root.GetNodeOrNull("Game/RootSceneContainer/Run") is not { } run) return;
        if (run.GetNodeOrNull<CanvasItem>("RoomContainer") is not { } room) return;

        var covered = RenderOptions.HideRoomBehindScreens && Backstops.Any(path =>
            run.GetNodeOrNull<CanvasItem>(path) is { } backstop && backstop.IsVisibleInTree() && backstop.Modulate.A >= 0.99f);

        if (covered && room.Visible)
        {
            room.Visible = false;
            _hiddenByUs = true;
        }
        else if (!covered && _hiddenByUs)
        {
            room.Visible = true;
            _hiddenByUs = false;
        }
    }
}

// The full-screen transition rect stays visible with its shader set to "transparent" after every fade,
// which costs a full-screen shader pass on every frame. Hide it while no transition is running.
internal static class IdleTransitionHider
{
    private static readonly StringName Threshold = "threshold";
    private static readonly PropertyInfo? InTransition =
        GameTypes.Transition == null ? null : AccessTools.Property(GameTypes.Transition, "InTransition");
    private static bool _hiddenByUs;

    public static void Hook() => RenderPatches.OnEveryFrame(OnProcessFrame);

    private static void OnProcessFrame()
    {
        if (Engine.GetMainLoop() is not SceneTree tree) return;
        if (tree.Root.GetNodeOrNull("Game")?.GetNodeOrNull<CanvasItem>("%GameTransitionRect") is not { } transition) return;

        if (!RenderOptions.HideIdleTransitionOverlay || InTransition?.GetValue(transition) is not false)
        {
            if (_hiddenByUs) transition.Visible = true;
            _hiddenByUs = false;
            return;
        }

        if (!transition.Visible) return;
        if (transition.Material is not ShaderMaterial material) return;
        if (material.GetShaderParameter(Threshold).AsSingle() >= 1e-6f) return;
        transition.Visible = false;
        _hiddenByUs = true;
    }
}

// Every Timeline epoch slot draws a blurred copy of its picture into its own SubViewport and shows that as the slot
// image. It only changes with the slot state or blur strength, yet the 57 viewports re-rendered every frame
// (17 FPS on the Timeline, 43 without them). Let each one render for a couple of frames after such a change and
// keep it off otherwise; its texture keeps the last image. A per-frame watcher is needed because the
// SubViewportContainer switches its viewport back on whenever its visibility changes. No visible change.
internal static class TimelineSlotViewports
{
    private const int RenderFrames = 2;
    private static readonly Type? EpochSlot = AccessTools.TypeByName("MegaCrit.Sts2.Core.Nodes.Screens.Timeline.NEpochSlot");
    private static readonly FieldInfo? Viewport = EpochSlot == null ? null : AccessTools.Field(EpochSlot, "_subViewport");
    private static readonly Dictionary<SubViewport, int> Pending = new();

    public static void Apply(Harmony harmony)
    {
        if (Viewport == null)
        {
            PatchHelper.Log("Timeline slot viewport field not found; Timeline saving disabled");
            return;
        }
        foreach (var method in new[] { "SetState", "UpdateBlurLod" })
            RenderPatches.Patch(harmony, EpochSlot, method, typeof(TimelineSlotViewports), postfix: nameof(AfterChange));
    }

    public static void Hook() => RenderPatches.OnEveryFrame(OnProcessFrame);

    private static void AfterChange(object __instance)
    {
        if (Viewport?.GetValue(__instance) is not SubViewport viewport) return;
        viewport.RenderTargetUpdateMode = SubViewport.UpdateMode.Always;
        Pending[viewport] = RenderFrames;
    }

    // Reused every frame: the Timeline keeps all its slots in Pending while it is open
    private static readonly List<SubViewport> Keys = new();

    private static void OnProcessFrame()
    {
        if (Pending.Count == 0) return;
        Keys.Clear();
        Keys.AddRange(Pending.Keys);
        foreach (var viewport in Keys)
        {
            if (!GodotObject.IsInstanceValid(viewport)) { Pending.Remove(viewport); continue; }
            var frames = Pending[viewport];
            if (frames > 0)
                Pending[viewport] = frames - 1;
            else if (viewport.RenderTargetUpdateMode != SubViewport.UpdateMode.Disabled)
                viewport.RenderTargetUpdateMode = SubViewport.UpdateMode.Disabled;
        }
    }
}

// The shop keeps drawing the merchant and the room behind its item list, which only darkens them to 80%.
// While the list is fully open, stop drawing what it covers and make its backstop opaque. Visible: the shop no
// longer shows through the backstop.
internal static class ShopBehindItems
{
    private static readonly Type? MerchantRoom = AccessTools.TypeByName("MegaCrit.Sts2.Core.Nodes.Rooms.NMerchantRoom");
    private static readonly PropertyInfo? Instance = MerchantRoom == null ? null : AccessTools.Property(MerchantRoom, "Instance");
    private static readonly PropertyInfo? Inventory = MerchantRoom == null ? null : AccessTools.Property(MerchantRoom, "Inventory");
    private static readonly List<CanvasItem> Hidden = new();
    private static CanvasItem? _backstop;
    // Looked up on the inventory's own class the first time a shop is open
    private static PropertyInfo? _isOpen;

    public static void Hook() => RenderPatches.OnEveryFrame(OnProcessFrame);

    private static void OnProcessFrame()
    {
        var room = Instance?.GetValue(null) as Node;
        var inventory = room == null || !GodotObject.IsInstanceValid(room) ? null : Inventory?.GetValue(room) as Control;
        var backstop = inventory?.GetNodeOrNull<CanvasItem>("Backstop");
        if (inventory != null) _isOpen ??= AccessTools.Property(inventory.GetType(), "IsOpen");
        // Fully faded in: the opening tween ends at 0.8
        var open = RenderOptions.HideShopBehindItems && backstop != null && inventory!.IsVisibleInTree()
                   && _isOpen?.GetValue(inventory) is true && backstop.Modulate.A >= 0.79f;

        if (open && Hidden.Count == 0)
            Cover(room!, inventory!, backstop!);
        else if (!open && Hidden.Count > 0)
            Uncover();
    }

    // Hides everything drawn below the item list, from the list up to the shop room
    private static void Cover(Node room, Node inventory, CanvasItem backstop)
    {
        for (Node node = inventory; node != room && node.GetParent() is { } parent; node = parent)
        {
            foreach (var sibling in parent.GetChildren())
            {
                if (sibling == node) break;
                if (sibling is CanvasItem { Visible: true } item)
                {
                    item.Visible = false;
                    Hidden.Add(item);
                }
            }
        }
        backstop.Modulate = backstop.Modulate with { A = 1f };
        _backstop = backstop;
    }

    private static void Uncover()
    {
        foreach (var item in Hidden)
        {
            if (GodotObject.IsInstanceValid(item)) item.Visible = true;
        }
        Hidden.Clear();
        // Back to the darkness the shop uses, unless the closing tween already took over
        if (_backstop != null && GodotObject.IsInstanceValid(_backstop) && _backstop.Modulate.A > 0.99f)
            _backstop.Modulate = _backstop.Modulate with { A = 0.8f };
        _backstop = null;
    }
}

// The main menu's BlurBackstop is a full-screen blur shader that is never hidden: with no submenu open the game
// only sets its strength to 0, but it still copies and blurs the whole screen every frame.
// - HideIdleMenuBlur: hide it while its strength is 0 (no visible change).
// - SimpleMenuBackdrop: while a submenu is open, stop drawing the animated menu behind it and show the backstop
//   as a plain colour instead of a blur.
internal static class MenuBlurOptimizer
{
    private static readonly StringName MixPercentage = "mix_percentage";
    private static readonly FieldInfo? BlurField = GameTypes.MainMenu == null ? null : AccessTools.Field(GameTypes.MainMenu, "_blur");

    // Close to what the 70% dark blur looks like over the night-sky menu
    private static readonly Color BackdropColor = new(0.07f, 0.08f, 0.11f);

    private static bool _blurHiddenByUs, _backdropSimplifiedByUs;
    private static Color _originalColor;

    public static void Hook()
    {
        if (BlurField == null)
        {
            PatchHelper.Log("Main menu blur field not found; menu blur options disabled");
            return;
        }
        RenderPatches.OnEveryFrame(Update);
    }

    private static void Update()
    {
        if (Engine.GetMainLoop() is not SceneTree tree) return;
        if (tree.Root.GetNodeOrNull("Game/RootSceneContainer/MainMenu") is not { } menu) return;
        if (menu.GetNodeOrNull<CanvasItem>("BlurBackstop") is not { } backstop) return;
        if (GameTypes.Get<ShaderMaterial>(BlurField, menu) is not { } blur) return;
        var mix = blur.GetShaderParameter(MixPercentage).AsSingle();
        var background = menu.GetNodeOrNull<CanvasItem>("MainMenuBg");

        // Fully faded-in backstop (submenu open): optionally swap the blur for the plain backstop colour
        var simplify = RenderOptions.SimpleMenuBackdrop && mix >= 0.69f;
        if (simplify && !_backdropSimplifiedByUs)
        {
            backstop.Material = null;
            // Without the shader the backstop shows its own colour, which is white
            if (backstop is ColorRect rect)
            {
                _originalColor = rect.Color;
                rect.Color = BackdropColor;
            }
            if (background != null) background.Visible = false;
            _backdropSimplifiedByUs = true;
        }
        else if (!simplify && _backdropSimplifiedByUs)
        {
            backstop.Material = blur;
            if (backstop is ColorRect rect) rect.Color = _originalColor;
            if (background != null) background.Visible = true;
            _backdropSimplifiedByUs = false;
        }

        // Blur at strength 0: hide it entirely
        var hide = RenderOptions.HideIdleMenuBlur && mix < 0.001f;
        if (hide && backstop.Visible)
        {
            backstop.Visible = false;
            _blurHiddenByUs = true;
        }
        else if (!hide && _blurHiddenByUs)
        {
            backstop.Visible = true;
            _blurHiddenByUs = false;
        }
    }
}
