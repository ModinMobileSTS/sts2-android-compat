using System;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Nodes;

namespace STS2Mobile.Patches;

internal static partial class PowerParticles
{
    private const string BlitzRoom = "res://scenes/rooms/blitz_merchant_room.tscn";
    private const string TreasureRoom = "res://scenes/rooms/treasure_room.tscn";

    private static void InstallInterface(Harmony harmony)
    {
        // The modern card effects and orb visuals already enter through PowerArt.
        // Only change the initial card trail. The game still owns its tween
        // from the current amount to a single spark during fade-out.
        Hook(harmony, "Nodes.Vfx.NCardTrailVfx", "Create", nameof(VisitCreated), factory: true);
        Hook(harmony, "Nodes.Vfx.Cards.NExhaustVfx", "Create", nameof(VisitCreated), factory: true);
        if (typeof(NGame).Assembly.GetType("MegaCrit.Sts2.Core.Nodes.Orbs.NOrbVfx") == null)
            Hook(harmony, "Models.OrbModel", "CreateSprite", nameof(VisitCreated), factory: true);

        const string timeline = "Nodes.Screens.Timeline.";
        Hook(harmony, timeline + "NTimelineScreen", "Create", nameof(VisitCreated), factory: true);
        Hook(harmony, timeline + "NEpochInspectScreen", "_Ready", nameof(VisitReady));
        foreach (string kind in new[] { "Cards", "Character", "Misc", "Potions", "Relics" })
            Hook(harmony, timeline + "UnlockScreens.NUnlock" + kind + "Screen", "Create", nameof(VisitCreated), factory: true);
        Hook(harmony, "Nodes.Screens.CharacterSelect.NCharacterSelectButton", "_Ready", nameof(VisitReady));
        Hook(harmony, "Nodes.Rooms.NBlitzMerchantRoom", "Create", nameof(VisitRoomDecoration), factory: true);
        Hook(harmony, "Nodes.Rooms.NTreasureRoom", "Create", nameof(VisitRoomDecoration), factory: true);
    }

    // Look up only the decoration, not the inventory, relic holders or gold shower.
    private static void VisitRoomDecoration(Node __result)
    {
        if (__result is not Control || __result.GetType().Assembly != typeof(NGame).Assembly) return;
        string scene = __result.SceneFilePath;
        if (scene is not (BlitzRoom or TreasureRoom) || !Stock(scene)) return;
        using var path = new NodePath(scene == BlitzRoom ? "SceneContainer/stars" : "EmptyLabel/SmokePuffVfx");
        if (__result.GetNodeOrNull<CanvasItem>(path) is { } emitter && emitter.Owner == __result &&
            emitter.SceneFilePath.Length == 0 && emitter.GetParent() is Control parent && parent.Owner == __result &&
            parent.SceneFilePath.Length == 0) Apply(emitter, __result);
    }

    private static Variant Interface(CanvasItem emitter, string scene, string texture)
    {
        const string root = "res://scenes/";
        const string cards = root + "vfx/ui/card/";
        const string orbs = root + "vfx/orbs/";
        const string timeline = root + "timeline_screen/";
        const string art = "res://images/vfx/";
        const string fake = root + "events/custom/fake_merchant.tscn";
        const string merchant = root + "rooms/merchant_room.tscn";
        const string standard = root + "rooms/standard_merchant_room.tscn";

        if (emitter is CpuParticles2D cpu)
        {
            const string trail = root + "vfx/card_trail_";
            if (scene is trail + "ironclad.tscn" or trail + "silent.tscn" or trail + "regent.tscn" or
                trail + "defect.tscn" or trail + "necrobinder.tscn" or trail + "fool.tscn")
            {
                if (cpu.IsInsideTree() || cpu.Amount != 64 || cpu.OneShot || !cpu.Emitting || cpu.GetParent()?.Name != "Sprites") return Variant.None;
                return texture switch
                {
                    art + "brush_particle_2.png" when cpu.Name == "BigSparks" && cpu.Lifetime == 2 => Variant.Accent,
                    art + "vfx_ghostly_power_up/sparkle.png" when cpu.Name == "LittleSparks" && Math.Abs(cpu.Lifetime - 0.3) < 0.001 => Variant.Sparks,
                    _ => Variant.None,
                };
            }
            bool portrait = scene.StartsWith(root + "screens/char_select/char_select_bg_", StringComparison.Ordinal);
            if (!portrait && scene is not (merchant or standard or BlitzRoom or fake)) return Variant.None;
            if (cpu is not { Emitting: true, OneShot: false, Explosiveness: 0, Preprocess: > 0 }) return Variant.None;
            using var key = cpu.Name;
            ReadOnlySpan<char> name = key.ToString();
            return texture switch
            {
                art + "dot.png" when name is "stars" && cpu.Amount == 300 => Variant.Sparks,
                art + "dot.png" or art + "short_grain_rice_particle.png" or art + "short_rice_no_glow_particle.png"
                    when portrait && name is "ash" or "ash2" or "ash3" => Variant.Sparks,
                art + "light.png" when portrait && name is "fireflies" => Variant.Sparks,
                _ => Variant.None
            };
        }
        if (emitter is not GpuParticles2D gpu) return Variant.None;
        if (scene.StartsWith(timeline + "unlock_", StringComparison.Ordinal) && scene.EndsWith("_screen.tscn", StringComparison.Ordinal) &&
            texture == "res://images/timeline/epoch_card_back.png" && gpu is { OneShot: false, Emitting: true, Amount: 64 })
            return Variant.Sparks;

        // Only background layers and idle decoration. Keep focus, supercharge,
        // shop state, rarity, off-screen indicators and energy counters intact.
        switch (scene)
        {
            case timeline + "timeline_screen.tscn" when texture == art + "timeline_bg_star_vfx.png" &&
                gpu is { OneShot: false, Emitting: true, Amount: 256 or 64 }:
            case merchant or standard when texture == art + "fire/cinder_particle.png" &&
                gpu is { OneShot: false, Emitting: true, Amount: 40 }:
            case fake when texture == "res://images/packed/vfx/generic/square_speck.png" &&
                gpu is { OneShot: false, Emitting: true, Amount: 30 }:
                return Variant.Sparks;
            case root + "orbs/orb_visuals/plasma_orb.tscn" when texture == art + "orbs/plasma_orb_particle_no_glow.png" &&
                gpu is { OneShot: false, Emitting: true, Amount: 10 or 20 }:
            case root + "orbs/orb_visuals/dark_orb.tscn" when texture == art + "orbs/dark_orb_particle.png" &&
                gpu is { OneShot: false, Emitting: true, Amount: 6 }:
            case root + "vfx/forms/void/vfx_void_form_idle_vfx.tscn" when texture == "res://images/packed/vfx/generic/sparkle_2.png" &&
                gpu is { OneShot: false, Emitting: true, Amount: 4 }:
                return Variant.Accent;
            case cards + "vfx_card_exhaust.tscn" when texture == art + "shared_use/smoke_vfx.png" &&
                gpu is { OneShot: false, Emitting: false, Amount: 200 }:
                return Variant.Mist;
            case root + "screens/char_select/char_select_button.tscn" when texture == art + "vfx_dramatic_stab/sparks.png" &&
                !gpu.Emitting && gpu is { OneShot: false, Amount: 12 } or { OneShot: true, Amount: 8 }:
                return Variant.Accent;
        }

        // These are armed later by timers or animation cues. Shared orb scenes
        // also appear in live status containers, so require their outer host.
        if (!gpu.OneShot || gpu.Emitting) return Variant.None;
        return scene switch
        {
            cards + "vfx_card_exhaust_quick.tscn" or cards + "vfx_card_remove.tscn"
                when texture == art + "shared_use/smoke_vfx.png" && gpu.Amount is 48 or 24 => Variant.Burst,
            root + "vfx/cards/exhaust_vfx.tscn" when texture is art + "shared_use/ash_particle.png" or
                art + "shared_use/smoke_vfx.png" => Variant.Burst,
            TreasureRoom when texture == art + "shared_use/smoke_vfx_flat.png" && gpu.Amount == 36 => Variant.Burst,
            orbs + "frost/vfx_frost_orb_evoke_shield.tscn" when texture == art + "orbs/frost_orb_particle.png" => Variant.Accent,
            orbs + "frost/vfx_frost_orb_snow.tscn" when texture == art + "common/common_glow_speck.png" &&
                gpu.Owner?.SceneFilePath is orbs + "frost/vfx_frost_orb_evoke.tscn" or orbs + "frost/vfx_frost_orb_evoke_shield.tscn" or
                    orbs + "frost/vfx_frost_orb_passive_shield.tscn" => Variant.Accent,
            orbs + "plasma/vfx_plasma_orb_goopy_particles.tscn" when texture == art + "orbs/plasma_orb_particle.png" &&
                gpu.Owner?.SceneFilePath == orbs + "plasma/vfx_plasma_orb_evoke.tscn" => Variant.Accent,
            root + "vfx/ui/vfx_ui_epoch_unlock_chain_shards.tscn" when texture == art + "ui/epoch_unlock/ui_epoch_unlock_chain_shards.png" &&
                gpu.Owner?.SceneFilePath is timeline + "epoch_inspect_screen.tscn" or orbs + "glass/vfx_glass_orb_evoke.tscn" => Variant.Accent,
            _ => Variant.None
        };
    }
}
