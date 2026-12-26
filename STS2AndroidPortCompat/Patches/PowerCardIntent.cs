using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Modding;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Nodes.Cards;
using Update = Godot.SubViewport.UpdateMode;

namespace STS2Mobile.Patches;

internal static class PowerCardIntent
{
    private const string Handler = "Nodes.Multiplayer.NMultiplayerPlayerIntentHandler";
    private const string Scene = "res://scenes/combat/multiplayer_player_intent.tscn";
    private const string Card = "res://scenes/cards/card.tscn";
    private const string Target = "CardIntent/CardSubViewport";
    private static bool? _stock;

    internal static void Apply(Harmony harmony)
    {
        if (!ShaderCompatibilityPatches.PowerSavingEnabled || !PerformanceGameBuild.IsCompatible(typeof(NGame).Assembly)) return;
        // Only Create filters out both single-player and fake multiplayer on every supported ABI.
        ShaderCompatibilityPatches.HookArt(harmony, Handler, "Create", typeof(PowerCardIntent), nameof(Created), true, false);
    }

    private static void Created(Node __result)
    {
        if (__result is not Control { SceneFilePath: Scene } host || ModManager.IsRunningModded() ||
            host.GetType() != typeof(NGame).Assembly.GetType("MegaCrit.Sts2.Core." + Handler) ||
            !(_stock ??= PowerSavingBackgrounds.IsStock(Scene) && PowerSavingBackgrounds.IsStock(Card) &&
                FileAccess.FileExists(Scene) && FileAccess.GetSha256(Scene) is
                    "04f0065635cda4ff0f1c408448e82ec44866db412ac255a01fcadc3ae5370790" or
                    "66e06c4ff68f08ad8b79695a5f01c6674f6618a47ff386b32be441cd6af92558")) return;

        // The scene-local ViewportTexture binds on the root's ready signal, after _Ready.
        host.Connect(Node.SignalName.Ready, Callable.From(() =>
        {
            if (host.GetChildCount(true) != 6 || host.GetNodeOrNull<Control>("CardIntent") is not { } intent ||
                intent.GetType() != typeof(NGame).Assembly.GetType("MegaCrit.Sts2.Core.Nodes.Multiplayer.NMultiplayerCardIntent") ||
                intent.GetChildCount(true) != 2 || intent.GetNodeOrNull<RichTextLabel>("ThinkyDots") is not { } dots ||
                dots.GetType() != typeof(MegaCrit.Sts2.addons.mega_text.MegaRichTextLabel) ||
                host.GetNodeOrNull<SubViewport>(Target) is not { } view ||
                view.GetNodeOrNull<Node>("Card") is not { SceneFilePath: Card } card || card.Owner != host ||
                card.GetType() != typeof(NCard)) return;
            Observe(host, intent, view);
        }), (uint)GodotObject.ConnectFlags.OneShot);
    }

    // NMultiplayerCardIntent inherits Control in C#, but its native node is a TextureRect.
    private static bool SoleConsumer(Control host, Control intent, SubViewport view)
    {
        ViewportTexture texture;
        using (var value = intent.Get(TextureRect.PropertyName.Texture)) texture = value.AsGodotObject() as ViewportTexture;
        // One native owner and one C# binding each. Check both the scene proxy and GetTexture().
        if (texture == null || texture.GetLocalScene() != host || texture.GetReferenceCount() != 2 ||
            view.GetTexture().GetReferenceCount() != 2) return false;
        using var path = texture.ViewportPath;
        return path.ToString() == Target;
    }

    internal static void Observe(Control host, Control intent, SubViewport view)
    {
        if (!ShaderCompatibilityPatches.PowerSavingEnabled || ModManager.IsRunningModded() ||
            intent.GetClass() != "TextureRect" || intent.Owner != host || intent.GetParent() != host ||
            intent.Material != null || intent.UseParentMaterial || host.Material != null || host.UseParentMaterial ||
            view.GetParent() != intent || view.Owner != host || view.GetChildCount(true) != 1 ||
            view.Size != new Vector2I(180, 225) || !view.TransparentBg || !view.GuiDisableInput ||
            view.RenderTargetUpdateMode != Update.Always || view.RenderTargetClearMode != SubViewport.ClearMode.Always) return;
        using var script = view.GetScript();
        if (script.VariantType != Variant.Type.Nil) return;

        bool paused = false;
        int children = host.GetChildCount(true);
        int contents = intent.GetChildCount(true);
        void Sync()
        {
            if (view.RenderTargetUpdateMode != (paused ? Update.Disabled : Update.Always)) { Stop(); return; }
            bool hide = !intent.IsVisibleInTree();
            if (hide == paused) return;
            if (hide && !SoleConsumer(host, intent, view)) { Stop(); return; }
            // Never defer wake-up: hover shows before setting Card, player choice does the reverse.
            view.RenderTargetUpdateMode = hide ? Update.Disabled : Update.Always;
            paused = hide;
        }
        void Changed()
        {
            // The game temporarily reparents Hitbox and ThinkyDots during player choice.
            if (host.GetChildCount(true) > children || intent.GetChildCount(true) > contents || view.GetChildCount(true) != 1)
                Stop();
        }
        void Exit()
        {
            Stop();
            Reenter(view, host.GetInstanceId(), intent.GetInstanceId());
        }
        void Stop()
        {
            intent.VisibilityChanged -= Sync;
            host.ChildOrderChanged -= Changed;
            intent.ChildOrderChanged -= Changed;
            view.ChildOrderChanged -= Changed;
            view.SizeChanged -= Stop;
            view.TreeExiting -= Exit;
            if (paused && view.RenderTargetUpdateMode == Update.Disabled) view.RenderTargetUpdateMode = Update.Always;
        }
        intent.VisibilityChanged += Sync;
        host.ChildOrderChanged += Changed;
        intent.ChildOrderChanged += Changed;
        view.ChildOrderChanged += Changed;
        view.SizeChanged += Stop;
        view.TreeExiting += Exit;
        Sync();
    }

    // Tree exits do not imply another _Ready. Do not retain the old scene if a viewport is moved.
    private static void Reenter(SubViewport view, ulong hostId, ulong intentId)
    {
        view.Connect(Node.SignalName.TreeEntered, Callable.From(() =>
        {
            if (view.GetParent() is Control intent && intent.GetInstanceId() == intentId &&
                intent.GetParent() is Control host && host.GetInstanceId() == hostId)
                Observe(host, intent, view);
        }), (uint)GodotObject.ConnectFlags.OneShot);
    }
}
