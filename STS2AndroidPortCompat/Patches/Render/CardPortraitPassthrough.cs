#nullable enable
using System.Reflection;
using Godot;
using HarmonyLib;

namespace STS2Mobile.Patches.Render;

// Every card has a CanvasGroup around its portrait, which renders the portrait into its own offscreen buffer.
// Normal cards leave the group without a material, so the buffer does nothing but cost a pass per card; screens
// with many cards (deck view, merchant, smithing, drawing many cards) pay it dozens of times per frame.
// When the group has no material, move its children into a plain Node2D in the same place; move them back as
// soon as the game assigns a mask/blur material (ancient, locked or hidden cards).
internal static class CardPortraitPassthrough
{
    private const string ProxyName = "PortraitPassthrough";
    private static readonly FieldInfo? GroupField = GameTypes.Card == null ? null : AccessTools.Field(GameTypes.Card, "_portraitCanvasGroup");

    public static void Apply(Harmony harmony)
    {
        if (GroupField == null)
        {
            PatchHelper.Log("Card portrait CanvasGroup field not found; card rendering option disabled");
            return;
        }
        // Run after other postfixes (e.g. the Android port's shader compatibility pass), which may still
        // change the card's materials
        RenderPatches.Patch(harmony, GameTypes.Card, "Reload", typeof(CardPortraitPassthrough), postfix: nameof(Sync), priority: Priority.Last);
        RenderPatches.Patch(harmony, GameTypes.Card, "OnReturnedFromPool", typeof(CardPortraitPassthrough), postfix: nameof(Sync), priority: Priority.Last);
    }

    private static void Sync(object __instance)
    {
        if (GameTypes.Get<CanvasGroup>(GroupField, __instance) is not { } group) return;
        if (!GodotObject.IsInstanceValid(group) || group.GetParent() is not { } parent) return;
        var proxy = parent.GetNodeOrNull<Node2D>(ProxyName);
        var bypass = RenderOptions.SimplifyCardRendering && group.Material == null;

        if (bypass && proxy == null)
        {
            proxy = new Node2D { Name = ProxyName, Transform = group.Transform, Visible = group.Visible, Modulate = group.Modulate };
            parent.AddChild(proxy);
            parent.MoveChild(proxy, group.GetIndex() + 1);
            MoveChildren(group, proxy);
            // An empty but visible CanvasGroup may still set up its offscreen buffer
            group.Visible = false;
        }
        else if (!bypass && proxy != null)
        {
            MoveChildren(proxy, group);
            group.Visible = proxy.Visible;
            proxy.QueueFree();
        }
    }

    private static void MoveChildren(Node from, Node to)
    {
        foreach (var child in from.GetChildren())
        {
            from.RemoveChild(child);
            to.AddChild(child);
        }
    }
}
