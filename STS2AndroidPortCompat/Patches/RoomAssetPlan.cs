using System;
using System.Collections.Generic;
using System.Reflection;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Events;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Monsters;
using MegaCrit.Sts2.Core.Models.Orbs;
using MegaCrit.Sts2.Core.Models.Powers;
using MegaCrit.Sts2.Core.Nodes.Cards;
using MegaCrit.Sts2.Core.Nodes.Combat;
using MegaCrit.Sts2.Core.Nodes.Ftue;
using MegaCrit.Sts2.Core.Nodes.HoverTips;
using MegaCrit.Sts2.Core.Nodes.Orbs;
using MegaCrit.Sts2.Core.Nodes.Relics;
using MegaCrit.Sts2.Core.Nodes.RestSite;
using MegaCrit.Sts2.Core.Nodes.Rewards;
using MegaCrit.Sts2.Core.Nodes.Rooms;
using MegaCrit.Sts2.Core.Nodes.Screens;
using MegaCrit.Sts2.Core.Nodes.Screens.CardSelection;
using MegaCrit.Sts2.Core.Nodes.Screens.GameOverScreen;
using MegaCrit.Sts2.Core.Nodes.Screens.Shops;
using MegaCrit.Sts2.Core.Nodes.Screens.TreasureRoomRelic;
using MegaCrit.Sts2.Core.Nodes.Vfx;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Saves;

namespace STS2Mobile.Patches;

// Snapshot on the game thread. Keep only names and code owners, never live models.
internal sealed class RoomAssetPlan(Func<bool> expired)
{
    // A large deck must not use up the room's owner quota. Count declarations,
    // not just accepted paths, so duplicate or invalid iterators are bounded too.
    private const int MaxRunOwners = 128, MaxRoomOwners = 64, MaxPathsPerModel = 64;
    private int _runOwners, _roomOwners;
    private HashSet<Type> _roomPowers;
    internal readonly HashSet<string> Shared = new(StringComparer.Ordinal);
    internal readonly HashSet<string> Local = new(StringComparer.Ordinal);
    internal readonly HashSet<Type> Types = new();

    // Don't resolve a card's pool (can enumerate mod providers), or ask an
    // encounter to generate its background. These are optional, already-set data.
    private const BindingFlags InstanceField = BindingFlags.Instance | BindingFlags.NonPublic;
    private static readonly FieldInfo CardPool = typeof(CardModel).GetField("_pool", InstanceField);
    private static readonly FieldInfo Background = typeof(EncounterModel).GetField("_backgroundAssets", InstanceField);

    private static readonly Type[] CommonPowers =
    {
        typeof(VulnerablePower), typeof(WeakPower), typeof(StrengthPower), typeof(DexterityPower),
        typeof(FrailPower), typeof(ArtifactPower), typeof(PlatingPower), typeof(ThornsPower),
        typeof(EnergyNextTurnPower), typeof(DrawCardsNextTurnPower), typeof(RetainHandPower)
    };

    // Earlier candidates get first use of a short transition. The caller checks
    // the actual cache, existence, user options and remaining budget.
    private static readonly string[] Common =
    {
        "res://scenes/ui/hover_tip_set.tscn",
        "res://scenes/ui/hover_tip.tscn",
        "res://materials/ui/hover_tip_debuff.tres",
        "res://images/packed/sprite_fonts/colorless_energy_icon.png",
        "res://images/packed/sprite_fonts/star_icon.png",
        "res://materials/ui/energy_orb_dark.tres",
        "res://scenes/cards/card.tscn",
        "res://scenes/cards/holders/hand_card_holder.tscn",
        "res://scenes/cards/holders/grid_card_holder.tscn",
        "res://scenes/combat/creature.tscn",
        "res://scenes/combat/power.tscn",
        "res://scenes/combat/intent.tscn",
        "res://scenes/combat/combat_start_banner.tscn",
        "res://scenes/combat/player_turn_banner.tscn",
        "res://scenes/combat/enemy_turn_banner.tscn",
        "res://scenes/screens/rewards_screen.tscn",
        "res://scenes/rewards/reward_button.tscn",
        "res://scenes/screens/card_selection/card_reward_selection_screen.tscn",
        "res://scenes/ui/card_reward_alternative_button.tscn",
        "res://scenes/rewards/linked_reward_set.tscn",
        "res://scenes/relics/relic_inventory_holder.tscn",
        "res://materials/vfx/potion/potion_liquid_overlay.tres",
        "res://scenes/screens/game_over_screen.tscn",
        "res://materials/transitions/game_over_transition_mat.tres",
        "res://images/ui/game_over_screen/score_elite.png",
        "res://images/ui/game_over_screen/score_boss.png",
        "res://images/ui/game_over_screen/score_dread.png",
        "res://scenes/screens/game_over_screen/discovered_item.tscn",
        "res://scenes/screens/game_over_screen/badge.tscn"
    };

    internal static RoomAssetPlan Collect(IRunState state, AbstractRoom room, Func<bool> expired)
    {
        var plan = new RoomAssetPlan(expired);
        if (!Stock(state) || expired()) return plan;
        plan.Shared.Add("res://scenes/ui/card_hover_tip.tscn");
        if (room == null || room is MapRoom or EventRoom)
            plan.AddTutorial(plan.Shared, "map_select_ftue", typeof(NMapSelectFtue));
        // Relic pickups can open these selectors even outside an event, before
        // the acquired model appears in the next room's player snapshot.
        plan.Shared.Add("res://scenes/screens/card_selection/deck_transform_select_screen.tscn");
        if (PreloadPolicy.VfxEnabled) plan.Shared.Add("res://scenes/vfx/vfx_card_enchant.tscn");
        plan.Shared.Add("res://scenes/screens/game_over_screen/score_line.tscn");
        plan.Shared.Add("res://images/ui/game_over_screen/score_floor.png");
        plan.Shared.Add("res://images/ui/game_over_screen/score_gold.png");
        plan.Shared.Add("res://images/ui/game_over_screen/score_ascension.png");
        // Give the actual encounter priority over a large modded deck, including
        // when the two groups later share a single room JIT submission.
        if (room != null && !expired()) plan.AddRoom(state, room);
        foreach (var player in state.Players)
        {
            if (expired()) return plan;
            try { plan.AddPlayer(player); }
            catch (Exception error) { Skipped(player.GetType(), "Player", error); }
        }
        if (expired()) return plan;
        foreach (Type power in CommonPowers) plan.AddPower(plan.Shared, power);
        plan.Shared.UnionWith(Common);
        if (PreloadPolicy.VfxEnabled) plan.Shared.UnionWith(WarmAssetPolicy.CombatEffects);
        plan.Types.Add(typeof(NCard));
        plan.Types.Add(typeof(NHoverTipSet));
        plan.Types.Add(typeof(NHoverTipCardContainer));
        plan.Types.Add(typeof(NRelic));
        plan.Types.Add(typeof(NRelicInventoryHolder));
        plan.Types.Add(typeof(NDeckTransformSelectScreen));
        plan.Types.Add(typeof(NCardRewardAlternativeButton));
        if (PreloadPolicy.VfxEnabled) plan.Types.Add(typeof(NCardEnchantVfx));
        plan.Types.Add(typeof(NRewardsScreen));
        plan.Types.Add(typeof(NRewardButton));
        plan.Types.Add(typeof(NCardRewardSelectionScreen));
        plan.Types.Add(typeof(NGameOverScreen));
        plan.Types.Add(typeof(NScoreLine));
        return plan;
    }

    internal static bool Stock(object value) => value?.GetType().Assembly == typeof(ModelDb).Assembly;

    private void AddTutorial(HashSet<string> paths, string id, Type owner)
    {
        // SeenFtue is a read-only progress lookup and also respects disabled
        // tutorials. Never create the modal or mark it seen while preparing.
        if (SaveManager.Instance.SeenFtue(id)) return;
        paths.Add($"res://scenes/ftue/{id}.tscn");
        Types.Add(owner);
    }

    private void AddPaths(HashSet<string> paths, IEnumerable<string> candidates)
    {
        if (candidates == null) return;
        int count = 0;
        foreach (string path in candidates)
        {
            AddPath(paths, path);
            if (++count == MaxPathsPerModel || expired()) break;
        }
    }

    private static void AddPath(HashSet<string> paths, string path)
    {
        if (WarmAssetPolicy.SafePath(path) && WarmAssetPolicy.PlanExtension(path)) paths.Add(path);
    }

    // Whitelist individual string declarations. In particular, never resolve
    // BigIcon/Outline/Icon fallbacks which probe the filesystem or mutate a model.
    private void AddDeclaredPaths(HashSet<string> paths, AbstractModel model, params ReadOnlySpan<string> names)
    {
        var type = model.GetType();
        foreach (string name in names)
        {
            if (expired()) break;
            try
            {
                var property = type.GetProperty(name, InstanceField | BindingFlags.Public);
                if (property?.PropertyType != typeof(string) || property.CanWrite || property.GetMethod == null ||
                    property.GetIndexParameters().Length != 0) continue;
                // Inherited relic paths call IconBaseName, which can roll RNG.
                // Potion.OutlinePath and Enchantment.IconPath resolve a fallback.
                if (property.DeclaringType == typeof(RelicModel) || property.DeclaringType == typeof(MonsterModel) ||
                    property.DeclaringType == typeof(PotionModel) && name == "OutlinePath" ||
                    property.DeclaringType == typeof(EnchantmentModel) && name == "IconPath") continue;
                AddPath(paths, property.GetValue(model) as string);
            }
            catch (Exception error) { Skipped(type, name, error); }
        }
    }

    private static void Skipped(Type type, string member, Exception error) =>
        PatchHelper.Log($"Warmup declaration skipped: {type.Name}.{member} ({error.GetType().Name})");

    private void AddModPaths(AbstractModel model, HashSet<string> paths)
    {
        switch (model)
        {
            case CharacterModel character:
                AddDeclaredPaths(paths, model, "VisualsPath", "CustomVisualPath", "EnergyCounterPath", "CustomEnergyCounterPath");
                if (!expired()) AddPaths(paths, character.AssetPaths);
                break;
            case MonsterModel:
                // Even the base AssetPaths constructs the monster's move machine.
                // CustomVisualPath is a declarative MOD escape hatch; VisualsPath
                // is accepted only when a MOD actually overrides the protected getter.
                AddDeclaredPaths(paths, model, "VisualsPath", "CustomVisualPath");
                break;
            case OrbModel orb:
                AddDeclaredPaths(paths, model, "IconPath", "SpritePath", "CustomIconPath", "CustomSpritePath");
                if (!expired()) AddPaths(paths, orb.AssetPaths);
                break;
            case RelicModel:
                AddDeclaredPaths(paths, model, "IconPath", "PackedIconPath", "PackedIconOutlinePath", "BigIconPath", "CustomIconPath");
                break;
            case PotionModel:
                AddDeclaredPaths(paths, model, "ImagePath", "OutlinePath", "LargeImagePath", "CustomPackedImagePath", "CustomPackedOutlinePath");
                break;
            case PowerModel:
                AddDeclaredPaths(paths, model, "IconPath", "PackedIconPath", "BigIconPath", "CustomPackedIconPath", "CustomBigIconPath");
                break;
            case EnchantmentModel:
                AddDeclaredPaths(paths, model, "IconPath", "IntendedIconPath", "CustomIconPath");
                break;
            case AfflictionModel:
                AddDeclaredPaths(paths, model, "OverlayPath", "CustomOverlayPath");
                break;
        }
    }

    // Model IDs are normally uppercase slugs. A mod can also replace a stock
    // model's ID, so don't accept path components from it.
    private static string Slug(ModelId id)
    {
        if (string.IsNullOrEmpty(id?.Entry)) return null;
        foreach (char c in id.Entry)
            if (c != '_' && !char.IsAsciiLetterOrDigit(c)) return null;
        return id.Entry.ToLowerInvariant();
    }

    // Combat comes first for the JIT queue, but an enemy's power can also
    // belong to the player. Promote its declarations exactly once per scope.
    private bool FirstOwner(Type type, HashSet<string> paths)
    {
        if (!Types.Add(type)) return paths == Shared && _roomPowers?.Remove(type) == true;
        if (paths == Local && typeof(PowerModel).IsAssignableFrom(type)) (_roomPowers ??= new()).Add(type);
        return true;
    }

    private bool Register(AbstractModel model, HashSet<string> paths)
    {
        if (model == null || expired()) return false;
        if (!Stock(model))
        {
            bool local = paths == Local;
            if ((local ? _roomOwners >= MaxRoomOwners : _runOwners >= MaxRunOwners) || !FirstOwner(model.GetType(), paths)) return false;
            if (local) _roomOwners++; else _runOwners++;
            try { AddModPaths(model, paths); }
            catch (Exception error) { Skipped(model.GetType(), "AssetPaths", error); }
            return true;
        }
        if (!Types.Add(model.GetType())) return false;
        if (PreloadPolicy.VfxEnabled) WarmAssetPolicy.AddModelEffects(paths, model.Id?.Entry);
        if (paths == Shared && FirstRunCodeWarmup.UsesOrbs(model.GetType())) AddBaseOrbs();
        if (FirstRunCodeWarmup.RelatedPowers(model.GetType()) is { } powers)
            foreach (Type power in powers) AddPower(paths, power);
        return true;
    }

    private string RegisterStockSlug(AbstractModel model, HashSet<string> paths) =>
        Register(model, paths) && Stock(model) ? Slug(model.Id) : null;

    private void AddPower(HashSet<string> paths, PowerModel power)
    {
        if (Stock(power)) AddPower(paths, power.GetType());
        else Register(power, paths);
    }

    private void AddPower(HashSet<string> paths, Type type)
    {
        if (type.Assembly != typeof(ModelDb).Assembly || !FirstOwner(type, paths)) return;
        // ResolvedBigIconPath probes disk and mutates the model's cached choice.
        if (Slug(ModelDb.GetId(type)) is not { } id) return;
        WarmAssetPolicy.AddPowerAssets(paths, id, PreloadPolicy.VfxEnabled);
    }

    private void AddPlayer(Player player)
    {
        var character = player.Character;
        string name = RegisterStockSlug(character, Shared);
        if (name != null)
        {
            Shared.Add($"res://images/packed/sprite_fonts/{name}_energy_icon.png");
            Shared.Add($"res://images/atlases/ui_atlas.sprites/card/energy_{name}.tres");
            switch (name)
            {
                case "defect":
                    AddPower(Shared, typeof(EchoFormPower));
                    AddBaseOrbs();
                    AddPower(Shared, typeof(BufferPower));
                    break;
                case "necrobinder":
                    AddPower(Shared, typeof(ReaperFormPower));
                    Types.Add(typeof(Osty));
                    AddPower(Shared, typeof(DoomPower));
                    break;
                case "silent":
                    AddPower(Shared, typeof(SerpentFormPower));
                    Shared.Add("res://scenes/vfx/vfx_shiv_throw.tscn");
                    AddPower(Shared, typeof(PoisonPower));
                    break;
                case "regent":
                    AddPower(Shared, typeof(VoidFormPower));
                    Shared.Add("res://scenes/vfx/vfx_starry_impact.tscn");
                    AddPower(Shared, typeof(StarNextTurnPower));
                    break;
                case "ironclad":
                    AddPower(Shared, typeof(DemonFormPower));
                    Shared.Add("res://scenes/vfx/vfx_heavy_blunt.tscn");
                    Shared.Add("res://scenes/vfx/vfx_bloody_impact.tscn");
                    break;
            }
            try { AddPaths(Shared, character.AssetPaths); }
            catch (Exception error) { Skipped(character.GetType(), "AssetPaths", error); }
        }

        if (player.BaseOrbSlotCount > 0) AddBaseOrbs();
        if (player.PlayerCombatState?.OrbQueue is { } queue)
            foreach (var orb in queue.Orbs)
            {
                if (expired()) return;
                if (Stock(orb)) AddOrb(orb.GetType());
                else Register(orb, Shared);
            }
        foreach (var power in player.Creature.Powers)
        {
            if (expired()) return;
            AddPower(Shared, power);
        }
        foreach (var card in player.Deck.Cards)
        {
            if (expired()) return;
            try { AddCard(card, name); }
            catch (Exception error) { Skipped(card.GetType(), "Card", error); }
        }
        foreach (var relic in player.Relics)
        {
            if (expired()) return;
            if (RegisterStockSlug(relic, Shared) is not { } id) continue;
            // Some IconBaseName overrides inspect the owner or roll a random character.
            if (id == "yummy_cookie") id += name == "necrobinder" ? "_necro" : "_" + name;
            if (id is "cracked_core" or "infused_core" or "symbiotic_virus" or "runic_capacitor") AddBaseOrbs();
            Shared.Add($"res://images/atlases/relic_atlas.sprites/{id}.tres");
            Shared.Add($"res://images/atlases/relic_outline_atlas.sprites/{id}.tres");
            Shared.Add($"res://images/relics/{id}.png");
            Shared.Add($"res://images/relics/beta/{id}.png");
        }
        foreach (var potion in player.PotionSlots)
        {
            if (expired()) return;
            if (RegisterStockSlug(potion, Shared) is not { } id) continue;
            if (id is "essence_of_darkness" or "potion_of_capacity") AddBaseOrbs();
            Shared.Add($"res://images/atlases/potion_atlas.sprites/{id}.tres");
            Shared.Add($"res://images/atlases/potion_outline_atlas.sprites/{id}.tres");
            Shared.Add($"res://images/potions/large/{id}.png");
        }
    }

    private void AddCard(CardModel card, string name)
    {
        if (RegisterStockSlug(card.Enchantment, Shared) is { } enchantment)
            Shared.Add($"res://images/enchantments/{enchantment}.png");
        if (RegisterStockSlug(card.Affliction, Shared) is { } affliction)
            Shared.Add($"res://scenes/cards/overlays/afflictions/{affliction}.tscn");
        if (!Register(card, Shared)) return;
        AddPaths(Shared, card.RunAssetPaths);
        if (expired()) return;
        if (CardPool?.GetValue(card) is CardPoolModel pool)
        {
            if (Stock(pool) && string.Equals(pool.Title, "defect", StringComparison.OrdinalIgnoreCase)) AddBaseOrbs();
            AddPaths(Shared, card.AllPortraitPaths);
        }
        else if (Stock(card) && name != null && Slug(card.Id) is { } id)
        {
            // Only stock starter cards have a predictable atlas before Pool resolves.
            Shared.Add($"res://images/atlases/card_atlas.sprites/{name}/{id}.tres");
        }
    }

    private void AddBaseOrbs()
    {
        // Older ModelDb.Orbs lists omit GlassOrb even though cards channel it.
        if (!Types.Add(typeof(NOrbManager))) return;
        Types.Add(typeof(NOrb));
        AddOrb(typeof(LightningOrb));
        AddOrb(typeof(FrostOrb));
        AddOrb(typeof(DarkOrb));
        AddOrb(typeof(PlasmaOrb));
        AddOrb(typeof(GlassOrb));
        AddPower(Shared, typeof(FocusPower));
        Shared.Add("res://scenes/orbs/orb_manager.tscn");
        Shared.Add("res://scenes/orbs/orb.tscn");
        Shared.Add("res://images/orbs/empty_orb.png");
        Shared.Add("res://scenes/vfx/vfx_attack_lightning.tscn");
        Shared.Add("res://scenes/vfx/orbs/frost/vfx_frost_orb_passive_shield.tscn");
        Shared.Add("res://scenes/vfx/orbs/frost/vfx_frost_orb_evoke_shield.tscn");
        Shared.Add("res://scenes/vfx/orbs/glass/vfx_glass_orb_passive_impact.tscn");
        Shared.Add("res://scenes/vfx/orbs/glass/vfx_glass_orb_evoke_impact.tscn");
        Shared.Add("res://scenes/vfx/orbs/dark/vfx_dark_orb_evoke_projectile_handler.tscn");
        Shared.Add("res://scenes/vfx/orbs/dark/vfx_dark_orb_evoke_projectile.tscn");
        Shared.Add("res://scenes/vfx/orbs/plasma/vfx_plasma_orb_projectile_handler.tscn");
        Shared.Add("res://scenes/vfx/orbs/plasma/vfx_plasma_orb_projectile.tscn");
    }

    private void AddOrb(Type type)
    {
        if (!Types.Add(type) || Slug(ModelDb.GetId(type)) is not { } id) return;
        Shared.Add($"res://scenes/orbs/orb_visuals/{id}.tscn");
        Shared.Add($"res://images/orbs/{id}.png");
        Shared.Add($"res://debug_audio/{id}_passive.mp3");
        Shared.Add($"res://debug_audio/{id}_evoke.mp3");
        Shared.Add($"res://debug_audio/{id}_channel.mp3");
        if (id.EndsWith("_orb", StringComparison.Ordinal))
            Shared.Add($"res://scenes/vfx/orbs/{id[..^4]}/vfx_{id}_evoke.tscn");
    }

    private void AddRoom(IRunState state, AbstractRoom room)
    {
        Types.Add(room.GetType());
        if (room is CombatRoom or EventRoom or TreasureRoom or RestSiteRoom)
        {
            AddTutorial(Shared, "obtain_relic_ftue", typeof(NRelicRewardFtue));
            AddTutorial(Shared, "power_card_ftue", typeof(NPowerCardFtue));
        }
        if (room is not MapRoom)
            AddTutorial(Shared, "obtain_potion_ftue", typeof(NObtainPotionFtue));
        switch (room)
        {
            case CombatRoom combat:
                AddCombat(combat);
                break;
            case EventRoom story:
                Types.Add(typeof(NEventRoom));
                Types.Add(typeof(NDeckCardSelectScreen));
                Local.Add("res://scenes/screens/card_selection/deck_card_select_screen.tscn");
                Local.Add("res://scenes/rooms/event_room.tscn");
                AddEvent(story.CanonicalEvent);
                break;
            case MerchantRoom:
                Types.Add(typeof(NMerchantRoom));
                Types.Add(typeof(NMerchantInventory));
                Types.Add(typeof(NMerchantSlot));
                AddTutorial(Local, "merchant_ftue", typeof(NMerchantFtue));
#if STS2_TARGET_1130
                if (state.GameMode == GameMode.Blitz)
                {
                    Types.Add(typeof(NBlitzMerchantRoom));
                    Local.Add("res://scenes/rooms/blitz_merchant_room.tscn");
                    Local.Add("res://scenes/merchant/blitz_merchant_entry.tscn");
                    break;
                }
                Types.Add(typeof(NStandardMerchantRoom));
                Local.Add("res://scenes/rooms/standard_merchant_room.tscn");
#else
                Local.Add("res://scenes/rooms/merchant_room.tscn");
#endif
                // The room already owns its inventory and slot subscenes.
                // The purchase flow uses the deck picker via AssetCache.
                Types.Add(typeof(NMerchantCard));
                Types.Add(typeof(NMerchantRelic));
                Types.Add(typeof(NMerchantPotion));
                Types.Add(typeof(NMerchantCardRemoval));
                Types.Add(typeof(NDeckCardSelectScreen));
                Local.Add("res://scenes/screens/card_selection/deck_card_select_screen.tscn");
                break;
            case TreasureRoom:
                Types.Add(typeof(NTreasureRoom));
                Types.Add(typeof(NTreasureRoomRelicCollection));
                Types.Add(typeof(NTreasureRoomRelicHolder));
                Local.Add("res://scenes/rooms/treasure_room.tscn");
                Local.Add("res://scenes/rooms/treasure_room/chest.tscn");
                Local.Add("res://scenes/ui/treasure_relic_holder.tscn");
                if (Stock(state.Act)) AddPath(Local, state.Act.ChestSpineResourcePath);
                break;
            case RestSiteRoom:
                Types.Add(typeof(NRestSiteRoom));
                Types.Add(typeof(NRestSiteButton));
                Types.Add(typeof(NRestSiteCharacter));
                Types.Add(typeof(NDeckUpgradeSelectScreen));
                AddTutorial(Local, "rest_site_ftue", typeof(NRestSiteFtue));
                Local.Add("res://scenes/rooms/rest_site_room.tscn");
                Local.Add("res://scenes/rest_site/rest_site_button.tscn");
                if (Stock(state.Act)) AddPath(Local, state.Act.RestSiteBackgroundPath);
                Local.Add("res://scenes/screens/card_selection/deck_upgrade_select_screen.tscn");
                break;
            case MapRoom:
                Types.Add(typeof(NMapRoom));
                Local.Add("res://scenes/rooms/map_room.tscn");
                Local.Add("res://images/packed/map/drawing_clear.png");
                Local.Add("res://images/packed/map/drawing_clear_glow.png");
                break;
        }
    }

    private void AddEvent(EventModel story)
    {
        if (RegisterStockSlug(story, Local) is not { } id) return;
        switch (story.LayoutType)
        {
            case EventLayoutType.Default:
                Local.Add("res://scenes/events/default_event_layout.tscn");
                Local.Add($"res://images/events/{id}.png");
                Local.Add($"res://images/events/{id}_phobia_mode.png");
                Local.Add($"res://scenes/vfx/events/{id}_vfx.tscn");
                break;
            case EventLayoutType.Ancient:
                Local.Add("res://scenes/events/ancient_event_layout.tscn");
                Local.Add("res://scenes/events/ancient_event_option_button.tscn");
                Local.Add("res://scenes/events/ancient_dialogue_line.tscn");
                Local.Add($"res://scenes/events/background_scenes/{id}.tscn");
                return;
            case EventLayoutType.Combat:
                Local.Add("res://scenes/events/combat_event_layout.tscn");
                Local.Add("res://scenes/rooms/combat_room.tscn");
                break;
            case EventLayoutType.Custom:
                Local.Add($"res://scenes/events/custom/{id}.tscn");
                return;
        }
        Local.Add("res://scenes/events/event_option_button.tscn");
    }

    private void AddCombat(CombatRoom combat)
    {
        Types.Add(typeof(NCombatRoom));
        Types.Add(typeof(NCreature));
        Types.Add(typeof(NPlayerHand));
        Types.Add(typeof(NCardPlay));
        Types.Add(typeof(NEnergyCounter));
        Types.Add(typeof(NIntent));
        Types.Add(typeof(NPower));
        Types.Add(typeof(NThoughtBubbleVfx));
        AddTutorial(Local, "cannot_play_card_ftue", typeof(NCannotPlayCardFtue));
        AddTutorial(Local, "combat_rules_ftue", typeof(NCombatRulesFtue));
        AddTutorial(Local, "can_play_cards_ftue", typeof(NCanPlayCardsFtue));
        AddTutorial(Local, "shuffle_ftue", typeof(NShuffleFtue));
        AddTutorial(Local, "combat_reward_ftue", typeof(NCombatRewardFtue));
        // Prefer the actual lineup, then the encounter's declarative superset
        // (e.g. LivingFogNormal also declares GasBomb). Never roll a formation.
        foreach (var enemy in combat.Enemies)
        {
            if (expired()) return;
            try
            {
                AddMonster(enemy.Monster);
                foreach (var power in enemy.Powers)
                {
                    if (expired()) return;
                    AddPower(Local, power);
                }
            }
            catch (Exception error) { Skipped(enemy.GetType(), "Monster", error); }
        }
        Local.Add("res://scenes/rooms/combat_room.tscn");
        AddEncounter(combat.Encounter);
    }

    private void AddEncounter(EncounterModel encounter)
    {
        if (!Register(encounter, Local)) return;
        try
        {
            if (encounter.HaveMonstersBeenGenerated)
                foreach (var slot in encounter.MonstersWithSlots)
                {
                    AddMonster(slot.Item1);
                    if (expired()) return;
                }
        }
        catch (Exception error) { Skipped(encounter.GetType(), "MonstersWithSlots", error); }
        try
        {
            int count = 0;
            foreach (var monster in encounter.AllPossibleMonsters)
            {
                AddMonster(monster);
                if (++count == MaxRoomOwners || expired()) break;
            }
        }
        catch (Exception error) { Skipped(encounter.GetType(), "AllPossibleMonsters", error); }
        if (expired()) return;
        if (Stock(encounter) && Slug(encounter.Id) is { } id)
        {
            if (encounter.HasScene) Local.Add($"res://scenes/encounters/{id}.tscn");
            if (encounter.RoomType == RoomType.Boss)
                Local.Add($"res://scenes/backgrounds/{id}/{id}_background.tscn");
        }
        try { AddPaths(Local, encounter.ExtraAssetPaths); }
        catch (Exception error) { Skipped(encounter.GetType(), "ExtraAssetPaths", error); }
        try
        {
            if (!expired() && Background?.GetValue(encounter) is BackgroundAssets background)
                AddPaths(Local, background.AssetPaths);
        }
        catch (Exception error) { Skipped(encounter.GetType(), "_backgroundAssets", error); }
    }

    private void AddMonster(MonsterModel monster)
    {
        if (RegisterStockSlug(monster, Local) is not { } id) return;
        // MonsterModel.AssetPaths builds a move state machine just to get intents.
        // Request the visual scene (including its Spine dependencies) directly.
        Local.Add($"res://scenes/creature_visuals/{id}.tscn");
        switch (monster)
        {
            case LivingFog:
                AddPower(Local, typeof(SmoggyPower));
                Local.Add("res://scenes/vfx/vfx_gaseous_impact.tscn");
                break;
            case GasBomb:
                AddPower(Local, typeof(MinionPower));
                Local.Add("res://scenes/vfx/vfx_gaseous_impact.tscn");
                break;
            case PhantasmalGardener:
                AddPower(Local, typeof(SkittishPower));
                Local.Add("res://scenes/vfx/vfx_bite.tscn");
                break;
            case ToughEgg:
                AddPower(Local, typeof(HatchPower));
                Local.Add("res://scenes/creature_visuals/hatchling.tscn");
                Local.Add("res://scenes/vfx/vfx_bite.tscn");
                break;
            case Ovicopter or TorchHeadAmalgam:
                AddPower(Local, typeof(MinionPower));
                break;
            case DecimillipedeSegment:
                Local.Add("res://scenes/creature_visuals/decimillipede.tscn");
                Local.Add("res://scenes/vfx/vfx_decimillipede_rocks.tscn");
                Local.Add($"res://images/monsters/phobia_mode/{id}_phobia.png");
                Local.Add($"res://images/monsters/phobia_mode/{id}_shriveled_phobia.png");
                break;
            case Crusher or Rocket:
                Local.Add("res://scenes/creature_visuals/kaiser_crab_boss.tscn");
                Local.Add("res://scenes/creature_visuals/kaiser_crab_boss_setup.tscn");
                Local.Add("res://scenes/vfx/monsters/kaiser_crab_boss_explosion.tscn");
                Local.Add("res://scenes/vfx/vfx_heavy_blunt.tscn");
                Local.Add("res://debug_audio/heavy_attack.mp3");
                break;
            case KinFollower:
                AddPower(Local, typeof(MinionPower));
                Local.Add("res://scenes/vfx/vfx_kin_poof.tscn");
                break;
            case KinPriest:
                Local.Add("res://scenes/vfx/monsters/kin_priest_grenade_vfx.tscn");
                Local.Add("res://scenes/vfx/monsters/kin_priest_beam_vfx.tscn");
                break;
            case CeremonialBeast:
                Local.Add("res://scenes/vfx/vfx_line_burst.tscn");
                Local.Add("res://scenes/vfx/whole_screen/horizontal_lines_vfx.tscn");
                break;
            case SlumberingBeetle or LagavulinMatriarch:
                Local.Add("res://scenes/vfx/vfx_sleeping.tscn");
                break;
            case TestSubject:
                Local.Add("res://scenes/vfx/monsters/test_subject_burn_vfx.tscn");
                break;
            case PhrogParasite or Wriggler:
                Local.Add("res://scenes/vfx/vfx_wormy_impact.tscn");
                break;
            case Flyconid:
                Local.Add("res://scenes/vfx/monsters/flyconid_spores_vfx.tscn");
                Local.Add("res://scenes/vfx/vfx_spore_impact.tscn");
                break;
            case VineShambler:
                Local.Add("res://scenes/vfx/monsters/vine_shambler_vines/vine_shambler_vines_vfx.tscn");
                break;
        }
    }
}
