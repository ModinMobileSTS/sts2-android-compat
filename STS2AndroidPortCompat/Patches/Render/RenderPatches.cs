#nullable enable
using System;
using System.Reflection;
using Godot;
using HarmonyLib;

namespace STS2Mobile.Patches.Render;

// Game classes are looked up by name, so the same source compiles for every target;
// a class or method a version lacks only disables that feature.
public static class RenderPatches
{
    private static readonly Type? Game = AccessTools.TypeByName("MegaCrit.Sts2.Core.Nodes.NGame");
    private static bool _hooksStarted;

    // Only installs Harmony patches, so it is safe during early init.
    // The per-frame watchers start once the game node is ready.
    public static void Apply(Harmony harmony)
    {
        Run("character select portrait", () => CharacterSelectPortrait.Apply(harmony));
        Run("combat backgrounds", () => CombatBackgroundRendering.Apply(harmony));
        Run("room behind screens", () => HideRoomBehindScreens.Apply(harmony));
        Run("card portraits", () => CardPortraitPassthrough.Apply(harmony));
        Run("self-test", () => RenderSelfTest.Apply(harmony));
        Run("timeline slots", () => TimelineSlotViewports.Apply(harmony));
        Run("visual effects", () => EffectPatches.Apply(harmony));
        Run("per-frame watchers", () => Patch(harmony, Game, "_Ready", typeof(RenderPatches), postfix: nameof(GameReadyPostfix)));
        PatchHelper.Log("Render patches installed");
    }

    // Also called by the PC smoke-test mod, which loads after NGame._Ready has already started
    internal static void GameReadyPostfix()
    {
        if (_hooksStarted) return;
        _hooksStarted = true;
        Run("room behind screens", HideRoomBehindScreens.Hook);
        Run("idle transition overlay", IdleTransitionHider.Hook);
        Run("shop behind items", ShopBehindItems.Hook);
        Run("self-test", RenderSelfTest.Hook);
        Run("timeline slots", TimelineSlotViewports.Hook);
        Run("main menu blur", MenuBlurOptimizer.Hook);
        Run("game-over preload", GameOverPreloader.Hook);
    }

    private static void Run(string feature, Action install)
    {
        try
        {
            install();
        }
        catch (Exception exception)
        {
            PatchHelper.Log($"Render patch '{feature}' disabled: {exception.Message}");
        }
    }

    internal static bool Patch(Harmony harmony, Type? target, string method, Type patches, string? prefix = null,
        string? postfix = null, int priority = Priority.Normal)
    {
        var original = target == null ? null : AccessTools.Method(target, method);
        if (original == null)
        {
            PatchHelper.Log($"Render patch target {target?.Name ?? "(missing class)"}.{method} not found; skipped");
            return false;
        }

        harmony.Patch(original,
            prefix: prefix == null ? null : new HarmonyMethod(AccessTools.Method(patches, prefix), priority),
            postfix: postfix == null ? null : new HarmonyMethod(AccessTools.Method(patches, postfix), priority));
        return true;
    }

    internal static void OnEveryFrame(Action update)
    {
        if (Engine.GetMainLoop() is SceneTree tree)
            tree.Connect(SceneTree.SignalName.ProcessFrame, Callable.From(update));
    }

    internal static void After(Node node, double seconds, Action action)
    {
        if (!node.IsInsideTree()) return;
        node.GetTree().CreateTimer(seconds).Connect(SceneTreeTimer.SignalName.Timeout, Callable.From(action));
    }
}

internal static class GameTypes
{
    public static readonly Type? CharacterSelectScreen =
        AccessTools.TypeByName("MegaCrit.Sts2.Core.Nodes.Screens.CharacterSelect.NCharacterSelectScreen");
    public static readonly Type? CombatBackground = AccessTools.TypeByName("MegaCrit.Sts2.Core.Nodes.Rooms.NCombatBackground");
    public static readonly Type? MapScreen = AccessTools.TypeByName("MegaCrit.Sts2.Core.Nodes.Screens.Map.NMapScreen");
    public static readonly Type? Card = AccessTools.TypeByName("MegaCrit.Sts2.Core.Nodes.Cards.NCard");
    public static readonly Type? MainMenu = AccessTools.TypeByName("MegaCrit.Sts2.Core.Nodes.Screens.MainMenu.NMainMenu");
    public static readonly Type? Transition = AccessTools.TypeByName("MegaCrit.Sts2.Core.Nodes.NTransition");
    public static readonly Type? CombatRoom = AccessTools.TypeByName("MegaCrit.Sts2.Core.Nodes.Rooms.NCombatRoom");

    public static T? Get<T>(MemberInfo? member, object instance) where T : class => member switch
    {
        PropertyInfo property => property.GetValue(instance) as T,
        FieldInfo field => field.GetValue(instance) as T,
        _ => null
    };
}
