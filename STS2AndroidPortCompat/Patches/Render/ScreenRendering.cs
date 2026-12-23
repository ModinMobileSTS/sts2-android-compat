#nullable enable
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
