using System.Reflection;
using System.Runtime.CompilerServices;
using Godot;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Characters;
using MegaCrit.Sts2.Core.Entities.Creatures;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Entities.Potions;
using MegaCrit.Sts2.Core.Entities.Powers;
using MegaCrit.Sts2.Core.Entities.Relics;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.CardPools;
using MegaCrit.Sts2.Core.MonsterMoves.MonsterMoveStateMachine;
using MegaCrit.Sts2.Core.Rooms;
using STS2Mobile.Android;
using STS2Mobile.Patches;

// Use real game base classes, without booting ModelDb, Godot, or a run.
internal static class Program
{
    const BindingFlags Instance = BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance;
    const BindingFlags Static = BindingFlags.NonPublic | BindingFlags.Static;
    static Type Patch(string name) => typeof(LifecycleAndPerformancePatches).Assembly.GetType("STS2Mobile.Patches." + name, true);
    static readonly Type Plan = Patch("RoomAssetPlan");
    static T Empty<T>() => (T)RuntimeHelpers.GetUninitializedObject(typeof(T));
    static void Set<T>(T target, string name, object value) => typeof(T).GetField(name, Instance).SetValue(target, value);
    static T Model<T>() where T : AbstractModel
    {
        var model = Empty<T>();
        Set<AbstractModel>(model, "<Id>k__BackingField", new ModelId("TEST", typeof(T).Name.ToUpperInvariant()));
        return model;
    }
    static object Snapshot(Func<bool> expired) => Activator.CreateInstance(Plan, Instance, null, [expired], null);
    static HashSet<T> Items<T>(object plan, string name) => (HashSet<T>)Plan.GetField(name, Instance).GetValue(plan);
    static void Collect(object plan, string method, params object[] args) => Plan.GetMethod(method, Instance).Invoke(plan, args);
    static Func<string, bool> Predicate(string type, string name) => Patch(type).GetMethod(name, Static).CreateDelegate<Func<string, bool>>();
    static void Check(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException(message);
    }

    static void Main(string[] args)
    {
        bool vfx = args is not ["--no-vfx"];
        string path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, vfx ? "{}" : "{\"android_optimization_vfx_enabled\":false}");
            typeof(AppPaths).GetField("_settingsPath", Static).SetValue(null, path);
            Paths(vfx);
            PlayerAssets();
            EncounterAssets();
            Console.WriteLine($"PASS: scoped MOD paths, deck, pool, encounter, slots, visual-only monsters, isolation and budget (VFX={vfx}).");
        }
        finally { File.Delete(path); }
    }

    static void Paths(bool vfx)
    {
        var allowed = Predicate("TransitionWarmup", "Allowed");
        var loadable = Predicate("LifecycleAndPerformancePatches", "IsLoadableWarmPath");
        var gles = Predicate("GlesProgramWarmup", "IsInput");
        var startup = Predicate("GlesProgramWarmup", "IsStartupInput");
        var visual = Predicate("RoomVisualWarmup", "IsVisualPath");
        var add = Plan.GetMethod("AddPath", Static).CreateDelegate<Action<HashSet<string>, string>>();
        var paths = new HashSet<string>();
        foreach (string root in new[] { "mods/角色 包", "custom_pack", "自定义" })
        foreach (string ext in new[] { "tscn", "scn", "tres", "res", "png", "webp", "gdshader" })
        {
            string path = $"res://{root}/敌人/龙.{ext}";
            add(paths, path);
            Check(paths.Contains(path) && loadable(path) && allowed(path) && !startup(path), "Wrong transient scope: " + path);
            Check(gles(path) == (ext is not ("png" or "webp")), "Wrong program input: " + path);
            if (ext is "tscn" or "scn") Check(visual(path), "Missing MOD scene: " + path);
        }
        foreach (string bad in new[] { "../mods/x.tscn", "res://mod/../x.tscn", "res://user/x.tscn", "res://scenes/debug/x.tscn",
            "res://./user/x.tscn", "res://mods/a\\x.scn", "res://mod/坏\t名.tres", "res://mod/\0.gdshader", "res://mod/a.cs", "user://mods/test.tscn" })
        {
            add(paths, bad);
            Check(!paths.Contains(bad) && !allowed(bad) && !loadable(bad) && !gles(bad) && !visual(bad), "Unsafe path: " + bad);
        }
        Check(!visual("res://mods/a/ui/panel.tscn") && !visual("res://pack/debug/a.scn") &&
            !visual("res://scenes/ui/button.tscn") && visual("res://scenes/creature_visuals/bat.tscn"), "UI/debug visual selection");
        Check(startup("res://scenes/combat/power.tscn") && startup("res://materials/cards/frame.tres") &&
            startup("res://shaders/main.gdshader"), "Stock shader cold scan was disabled");
        Check(allowed("res://mods/a/vfx/hit.tscn") == vfx && allowed("res://scenes/vfx/hit.tscn") == vfx, "VFX opt-out bypassed");
    }

    static void PlayerAssets()
    {
        var player = Empty<Player>();
        Set(player, "<Character>k__BackingField", Model<Hero>());
        var creature = Empty<Creature>();
        Set(creature, "_powers", new List<PowerModel> { Model<Buff>() });
        Set(player, "<Creature>k__BackingField", creature);
        Set(player, "_relics", new List<RelicModel> { Model<Charm>() });
        Set(player, "_potionSlots", new List<PotionModel> { null, Model<Drink>() });
        var card = Model<Skill>();
        Set<CardModel>(card, "<Enchantment>k__BackingField", Model<Enchant>());
        Set<CardModel>(card, "<Affliction>k__BackingField", Model<Hex>());
        var deck = Empty<CardPile>();
        Set(deck, "_cards", new List<CardModel> { Model<BrokenCard>(), card });
        Set(player, "<Deck>k__BackingField", deck);
        object plan = Snapshot(() => false);
        Collect(plan, "AddPlayer", player);
        var shared = Items<string>(plan, "Shared");
        Collect(plan, "Register", Model<Ball>(), shared);
        Check(shared.IsSupersetOf(["res://mods/hero/本体.scn", "res://hero/energy.tscn", "res://hero/extra.res", "res://hero/card.gdshader",
            "res://hero/charm.png", "res://hero/drink.webp", "res://hero/buff.png", "res://hero/球.scn", "res://hero/enchant.png", "res://hero/hex.scn"]),
            "Missing shared declarations after a broken card: " + string.Join(",", shared));
        Check(Items<Type>(plan, "Types").IsSupersetOf([typeof(Hero), typeof(Buff), typeof(Ball), typeof(Skill), typeof(Enchant), typeof(Hex), typeof(Charm), typeof(Drink)])
            && Items<string>(plan, "Local").Count == 0, "Player owners and resource lifetimes disagree");
        Check(card.Portraits == 0 && card.PoolReads == 0 && Charm.Rolls == 0, "A cold card pool, portrait or random icon was evaluated");
        var overlap = Snapshot(() => false);
        Collect(overlap, "Register", Model<Buff>(), Items<string>(overlap, "Local"));
        Collect(overlap, "AddPlayer", player);
        Check(Items<string>(overlap, "Shared").Contains("res://hero/buff.png"), "An enemy power prevented retention of the player's icon");
        Set<CardModel>(card, "_pool", Empty<IroncladCardPool>());
        plan = Snapshot(() => false);
        Collect(plan, "AddCard", card, "ironclad");
        Check(Items<string>(plan, "Shared").Contains("res://hero/card.webp") && card.Portraits == 1 && card.PoolReads == 0,
            "Portrait must use an already populated pool without resolving a lazy pool");
    }

    static void EncounterAssets()
    {
        var encounter = Model<Battle>();
        encounter.Monsters = [Model<BrokenMonster>(), Model<Enemy>(), Model<NoVisual>()];
        var plan = Snapshot(() => false);
        Collect(plan, "AddEncounter", encounter);
        Check(!encounter.HaveMonstersBeenGenerated && Battle.Generations == 0 && Enemy.Reads == 0, "Warmup constructed a formation or move machine");
        Check(Items<string>(plan, "Local").SetEquals(["res://mods/敌人/小龙.tscn", "res://pack/战斗.tres"]) && Items<string>(plan, "Shared").Count == 0,
            "An invalid getter suppressed a sibling, leaked to the run or guessed a stock monster scene");
        Check(Items<Type>(plan, "Types").IsSupersetOf([typeof(Battle), typeof(Enemy), typeof(NoVisual), typeof(BrokenMonster)]), "Lost combat owner on a malformed declaration");
        Set<AbstractModel>(encounter, "<IsMutable>k__BackingField", true);
        Set<EncounterModel>(encounter, "_monstersWithSlots", new (MonsterModel, string)[] { (Model<SlotEnemy>(), "slot") });
        var background = Empty<BackgroundAssets>();
        Set(background, "<BackgroundScenePath>k__BackingField", "res://pack/背景.tscn");
        Set(background, "<BgLayers>k__BackingField", new List<string> { "res://pack/layer.scn" });
        Set<EncounterModel>(encounter, "_backgroundAssets", background);
        encounter.Monsters = null;
        plan = Snapshot(() => false);
        Collect(plan, "AddEncounter", encounter);
        Check(Items<string>(plan, "Local").IsSupersetOf(["res://pack/背景.tscn", "res://pack/layer.scn", "res://pack/slot.scn", "res://pack/战斗.tres"]) &&
            Battle.Generations == 0 && Enemy.Reads == 0, "Generated slots/background lost after a failing possible-monsters provider");
        plan = Snapshot(() => true);
        Collect(plan, "AddEncounter", encounter);
        Check(Items<string>(plan, "Local").Count == 0 && Items<Type>(plan, "Types").Count == 0, "Expired plan still consumed declarations");
    }
}

sealed class Hero : CharacterModel
{
    public string VisualsPath => "res://mods/hero/本体.scn";
    public new string EnergyCounterPath => "res://hero/energy.tscn";
    protected override IEnumerable<string> ExtraAssetPaths => ["res://hero/extra.res"];
    public override Color NameColor => default;
    public override CharacterGender Gender => default;
    protected override CharacterModel UnlocksAfterRunAs => null;
    public override int StartingHp => 1;
    public override int StartingGold => 0;
    public override CardPoolModel CardPool => throw new InvalidOperationException();
    public override RelicPoolModel RelicPool => throw new InvalidOperationException();
    public override PotionPoolModel PotionPool => throw new InvalidOperationException();
    public override IEnumerable<CardModel> StartingDeck => throw new InvalidOperationException();
    public override IReadOnlyList<RelicModel> StartingRelics => throw new InvalidOperationException();
    public override float AttackAnimDelay => 0;
    public override float CastAnimDelay => 0;
    public override List<string> GetArchitectAttackVfx() => throw new InvalidOperationException();
}
class Skill() : CardModel(1, default, default, default)
{
    public int Portraits, PoolReads;
    public override CardPoolModel Pool { get { PoolReads++; throw new InvalidOperationException(); } }
    public override IEnumerable<string> AllPortraitPaths { get { Portraits++; return ["res://hero/card.webp"]; } }
    protected override IEnumerable<string> ExtraRunAssetPaths => ["res://hero/card.gdshader"];
}
sealed class BrokenCard : Skill
{
    protected override IEnumerable<string> ExtraRunAssetPaths => throw new InvalidOperationException();
}
sealed class Charm : RelicModel
{
    public static int Rolls;
    public override RelicRarity Rarity => default;
    protected override string IconBaseName { get { Rolls++; throw new InvalidOperationException(); } }
    public override string PackedIconPath => "res://hero/charm.png";
}
sealed class Drink : PotionModel
{
    public override PotionRarity Rarity => default;
    public override PotionUsage Usage => default;
    public override TargetType TargetType => default;
    public new string ImagePath => "res://hero/drink.webp";
}
sealed class Buff : PowerModel
{
    public override PowerType Type => default;
    public override PowerStackType StackType => default;
    public new string IconPath => "res://hero/buff.png";
}
sealed class Ball : OrbModel
{
    public override decimal PassiveVal => 0;
    public override decimal EvokeVal => 0;
    public override Color DarkenedColor => default;
    public string CustomSpritePath => "res://hero/球.scn";
}
sealed class Enchant : EnchantmentModel { public string CustomIconPath => "res://hero/enchant.png"; }
sealed class Hex : AfflictionModel { public new string OverlayPath => "res://hero/hex.scn"; }
class NoVisual : MonsterModel
{
    public static int Reads;
    public override int MinInitialHp => 1;
    public override int MaxInitialHp => 1;
    public override IEnumerable<string> AssetPaths { get { Reads++; throw new InvalidOperationException(); } }
    protected override MonsterMoveStateMachine GenerateMoveStateMachine() { Reads++; throw new InvalidOperationException(); }
}
sealed class Enemy : NoVisual { protected override string VisualsPath => "res://mods/敌人/小龙.tscn"; }
sealed class SlotEnemy : NoVisual { protected override string VisualsPath => "res://pack/slot.scn"; }
sealed class BrokenMonster : NoVisual { protected override string VisualsPath => throw new InvalidOperationException(); }
sealed class Battle : EncounterModel
{
    public static int Generations;
    public MonsterModel[] Monsters;
    public override RoomType RoomType => RoomType.Monster;
    public override IEnumerable<MonsterModel> AllPossibleMonsters => Monsters ?? throw new InvalidOperationException();
    public override IEnumerable<string> ExtraAssetPaths => ["res://pack/战斗.tres", "res://user/blocked.tscn"];
    protected override IReadOnlyList<(MonsterModel, string)> GenerateMonsters() { Generations++; throw new InvalidOperationException(); }
}
