using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Nodes;

namespace STS2Mobile.Patches;

public static partial class ShaderCompatibilityPatches
{
    private const string Characters = "res://scenes/screens/char_select/char_select_bg_";
    private const string CreatureArt = "res://scenes/creature_visuals/";
    private const string Merchant = "res://scenes/rooms/";

    // Installed at first menu, after MOD initialization. Optional boundaries
    // differ across builds. Never patch an inherited Godot method or walk an
    // arbitrary AddChild subtree to compensate for a missing factory.
    private static void InstallPowerArt(Harmony harmony)
    {
        Hook("Models.AfflictionModel", "CreateOverlay", nameof(PowerCreated), factory: true);
        foreach (string effect in new[] { "NCardExhaustVfx", "NCardExhaustQuickVfx", "NCardRemoveVfx", "NCardTransformVfx" })
            Hook("Nodes.Vfx.Cards." + effect, "Create", nameof(PowerCreated), factory: true);
        Hook("Nodes.Combat.NCreatureVisuals", "AddFormVfx", nameof(PowerForm));
        Hook("Nodes.Screens.CharacterSelect.NCharacterSelectScreenBg", "_Ready", nameof(WatchCharacterArt));
        Hook("Nodes.Vfx.NMirrorVfx", "_Ready", nameof(PowerMirror));
        Hook("Nodes.Vfx.NBezierTrail", "_Ready", nameof(PowerTrail));
        foreach (string type in new[] { "Rooms.NMerchantRoom", "Rooms.NBlitzMerchantButton", "Events.Custom.NFakeMerchant",
                     "Screens.Shops.NMerchantCharacter", "Vfx.NSovereignBladeVfx" })
            Hook("Nodes." + type, "_Ready", nameof(PowerReady));

        PowerParticles.Install(harmony);

        void Hook(string typeName, string method, string callback, bool factory = false) =>
            HookArt(harmony, typeName, method, typeof(ShaderCompatibilityPatches), callback, factory, method == "AddFormVfx");
    }

    internal static void HookArt(Harmony harmony, string typeName, string method, Type handler, string callback, bool factory, bool argument)
    {
        var type = typeof(NGame).Assembly.GetType("MegaCrit.Sts2.Core." + typeName);
        if (type == null) return;
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
        foreach (var target in type.GetMethods(flags))
        {
            if (target.Name != method || target.ContainsGenericParameters || target.GetMethodBody() == null ||
                Harmony.GetPatchInfo(target)?.Owners.Any(id => id != harmony.Id) == true) continue;
            if (factory)
            {
                if (!typeof(Node).IsAssignableFrom(target.ReturnType)) continue;
            }
            else
            {
                if (target.IsStatic || target.ReturnType != typeof(void)) continue;
                var args = target.GetParameters();
                if (argument ? args.Length != 1 || !typeof(Node).IsAssignableFrom(args[0].ParameterType) : args.Length != 0) continue;
            }
            var patch = new HarmonyMethod(handler, callback);
            try { harmony.Patch(target, prefix: factory ? null : patch, postfix: factory ? patch : null); }
            catch (Exception error) { PatchHelper.Log($"Power art hook skipped: {typeName}.{method}: {error.Message}"); }
        }
    }

    private static void PowerReady(Node __instance) => PrepareArt(__instance);
    private static void PowerCreated(Node __result) => PrepareArt(__result);
    private static void PowerForm(Node __0) => PrepareArt(__0);

    private static void WatchCharacterArt(Node __instance)
    {
        if (__instance.Name != "AnimatedBg" || __instance.Owner is not { } owner || !StockResource(owner.SceneFilePath)) return;
        var callback = Callable.From<Node>(PrepareArt);
        if (!__instance.IsConnected(Node.SignalName.ChildEnteredTree, callback))
            __instance.Connect(Node.SignalName.ChildEnteredTree, callback);
        for (int i = 0; i < __instance.GetChildCount(); i++) PrepareArt(__instance.GetChild(i));
    }

    private static void PowerTrail(Line2D __instance)
    {
        if (__instance.Owner is { SceneFilePath: Vfx + "orbs/dark/vfx_dark_orb_evoke_projectile.tscn" } owner &&
            PowerSavingBackgrounds.IsStock(owner.SceneFilePath) && !__instance.UseParentMaterial &&
            __instance.Material is ShaderMaterial source && TryPowerMaterial(source, "projectile_flipbook", out var copy))
            __instance.Material = copy;
    }

    private static bool ArtScene(string path) => path.EndsWith(".tscn", StringComparison.Ordinal) &&
        (path.StartsWith(Vfx, StringComparison.Ordinal) || path.StartsWith(Characters, StringComparison.Ordinal) || PowerParticles.ExtraHost(path) ||
         path.StartsWith("res://scenes/cards/overlays/afflictions/", StringComparison.Ordinal) ||
         path.StartsWith("res://scenes/orbs/orb_visuals/", StringComparison.Ordinal) ||
         path.StartsWith("res://scenes/combat/energy_counters/", StringComparison.Ordinal) ||
         path.StartsWith("res://scenes/merchant/characters/", StringComparison.Ordinal) ||
         path is Merchant + "merchant_room.tscn" or Merchant + "standard_merchant_room.tscn" or
             Merchant + "blitz_merchant.tscn" or Merchant + "blitz_merchant_button.tscn" or "res://scenes/events/custom/fake_merchant.tscn" or
             CreatureArt + "cubex_construct.tscn" or CreatureArt + "decimillipede.tscn");

    internal static void PrepareArt(Node root)
    {
        if (root == null || root is BackBufferCopy || root.HasMeta(EffectNames.Art) ||
            root.GetType().Assembly != typeof(NGame).Assembly && Scripted(root)) return;
        string path = root.SceneFilePath;
        if (!ArtScene(path) || !StockResource(path)) return;
        root.SetMeta(EffectNames.Art, true);
        var visitor = new PowerArt();
        visitor.Visit(root, root);
    }

    // A visitor lives for exactly one factory result. Never cross into dynamic
    // children, a player's live card in a SubViewport, or a copy/clip owner.
    internal struct PowerArt
    {
        private Dictionary<ShaderMaterial, ShaderMaterial> _fire;

        internal void Visit(Node node, Node owner)
        {
            if (node is BackBufferCopy or Viewport) return;
            if (node != owner)
            {
                if (node.Owner != owner) return;
                string nested = node.SceneFilePath;
                if (nested.Length != 0)
                {
                    if (!ArtScene(nested) || !StockResource(nested) || node.GetType().Assembly != typeof(NGame).Assembly && Scripted(node)) return;
                    owner = node;
                }
            }
            if (node is CanvasItem item)
            {
                if (item is GpuParticles2D or CpuParticles2D) PowerParticles.Apply(item, owner);
                Apply(item, owner);
            }
            for (int i = 0, n = node.GetChildCount(); i < n; ++i) Visit(node.GetChild(i), owner);
        }

        internal void Apply(CanvasItem item, Node owner)
        {
            if (item is not (GpuParticles2D or CpuParticles2D or Sprite2D or TextureRect or ColorRect or Line2D or MeshInstance2D or SubViewportContainer) ||
                item.Material is not ShaderMaterial source || item.UseParentMaterial || Culled(item) || Scripted(item)) return;
            if (_fire != null && _fire.TryGetValue(source, out var shared))
            {
                item.Material = shared;
                return;
            }
            string name = PowerVariant(source);
            // These programs require a paired owner/cached-field change. A
            // plain material swap could leave a live explicit copy or tween.
            if (name is null or "menu" or "hurt" or "grayscale" or "doom_overlay" or "radial" or "distortion" or
                "chromatic" or "scream_distortion" or "projectile_flipbook") return;
            if (name == "scythe_noise")
            {
                using var secondary = source.GetShaderParameter(EffectNames.Noise2);
                if (item is not GpuParticles2D || secondary.VariantType != Variant.Type.Nil) return;
            }
            if (name == "blood_wall" && (item is not GpuParticles2D { Texture.ResourcePath: "res://images/vfx/vfx_blood_wall/blood_wall_asset.png" } ||
                owner.SceneFilePath != Vfx + "vfx_blood_wall.tscn" || item.Name != "bloodwall_main" && item.Name != "bloodwall_fill_in")) return;
            if (name is "decimillipede_spray" or "cubex_rings" && item is not MeshInstance2D) return;
            if (name is "stepped_fire_flat" or "stepped_fire_add" or "stepped_fire_dark" &&
                (item is not (Sprite2D or TextureRect) || owner.SceneFilePath.StartsWith(CreatureArt, StringComparison.Ordinal) ||
                 item.GetParent() is TextureRect { ClipChildren: CanvasItem.ClipChildrenMode.AndDraw } &&
                 owner.SceneFilePath.StartsWith(DockLayer, StringComparison.Ordinal))) return;
            if (!CopyPowerMaterial(source, name, out var copy)) return;
            // Hundreds of flame sprites, six static materials. Preserve their
            // sharing inside this artwork only, never across instances.
            if (owner.SceneFilePath == "res://scenes/events/background_scenes/tezcatara.tscn" &&
                name is "stepped_fire_flat" or "stepped_fire_add") (_fire ??= new()).Add(source, copy);
            item.Material = copy;
        }
    }
}
