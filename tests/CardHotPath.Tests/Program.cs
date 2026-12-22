using System.Runtime.CompilerServices;
using HarmonyLib;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Cards;
using MegaCrit.Sts2.Core.Nodes.Cards;
using MegaCrit.Sts2.Core.Nodes.Cards.Holders;
using STS2Mobile.Patches;

// Compare actual markup, not a frame or a hash. Include same-length preview
// changes, tags, empty descriptions, and non-BMP localized text.
foreach (var start in new[] { "[center]", "[center][font_size=40]" })
foreach (var end in new[] { "[/center]", "[/font_size][/center]" })
foreach (var text in new[] { "[b]8[/b]", "[b]9[/b]", "伤害𠀀", "", null })
{
    string expected = start + text + end;
    foreach (var current in new[] { expected, "[center][b]8[/b][/center]", expected[1..], expected + "!", "", null })
        if (CardHotPathPatches.Matches(current, start, text, end) != (expected == current))
            throw new Exception($"Incorrect preview equality: {current} vs {expected}");
}

// A new layout can have opposite results for the same size. A skipped
// measurement must not round sizes or presume a monotonic font metric.
foreach (bool oversize in new[] { false, true })
{
    var probes = new CardHotPathPatches.FontProbes();
    foreach (int size in new[] { 32, 18, 19, 32, 22, 18, 19, 17 })
    {
        bool expected = size == 18 ? !oversize : oversize;
        if (probes.TryGet(size, out bool result))
        {
            if (result != expected) throw new Exception($"Font measurement reused across layouts: {size}");
        }
        else probes.Remember(size, expected);
    }
}

// Exercise the actual exit-side event removals without constructing Godot
// nodes. Duplicate subscriptions are legal: each exit removes exactly one.
var harmony = new Harmony("test.card.ui.scopes");
try
{
    var model = (CardModel)RuntimeHelpers.GetUninitializedObject(typeof(StrikeIronclad));
    var card = Identity<NCard>();
    var holder = Identity<NHandCardHolder>();
    long before = RemoveEvents(model, card, holder);
    CardHotPathPatches.Apply(harmony);
    long after = RemoveEvents(model, card, holder);
    CheckQueries(harmony, model);
    if (after >= before) throw new Exception($"Repeated exits still allocate delegates: {before} -> {after}");
    Console.WriteLine($"PASS: nested UI queries, live preview, font probes and card/holder exit subscriptions ({before} -> {after} bytes).");
}
finally { harmony.UnpatchAll(harmony.Id); }

static void CheckQueries(Harmony harmony, CardModel model)
{
    // Count real detached-card evaluations without replacing CanPlay itself.
    var state = AccessTools.DeclaredPropertyGetter(typeof(CardModel), nameof(CardModel.CombatState));
    harmony.Patch(state, prefix: new HarmonyMethod(typeof(Observer), nameof(Observer.Count)));
    var other = (CardModel)RuntimeHelpers.GetUninitializedObject(typeof(StrikeIronclad));
    Observer.Reads = 0;
    using (new CardHotPathPatches.CostScope(model))
    {
        CardHotPathPatches.QueryCost(model, out var reason, out var preventer);
        int reads = Observer.Reads;
        if (reads == 0) throw new Exception("Detached card never checked combat state");
        try
        {
            using var inner = new CardHotPathPatches.CostScope(other);
            CardHotPathPatches.QueryCost(other, out _, out _);
            throw new OperationCanceledException();
        }
        catch (OperationCanceledException) { }
        if (CardHotPathPatches.QueryCost(model, out var second, out var blocker) ||
            second != reason || blocker != preventer || Observer.Reads != reads * 2)
            throw new Exception("Nested refresh corrupted the paired resource display");
        CardHotPathPatches.QueryCost(other, out _, out _);
        model.CanPlay(out _, out _);
        if (Observer.Reads != reads * 4) throw new Exception("A new model or direct play used a stale UI result");
    }
    var before = Observer.Reads;
    CardHotPathPatches.QueryCost(model, out _, out _);
    if (Observer.Reads <= before) throw new Exception("Playability escaped the visual update");

    var canPlay = typeof(CardModel).GetMethods().Single(m => m.Name == "CanPlay" && m.GetParameters().Length == 2);
    harmony.Patch(canPlay, prefix: new HarmonyMethod(typeof(Observer), nameof(Observer.Count)));
    using var next = new CardHotPathPatches.CostScope(model);
    CardHotPathPatches.QueryCost(model, out _, out _);
    before = Observer.Reads;
    CardHotPathPatches.QueryCost(model, out _, out _);
    if (Observer.Reads <= before) throw new Exception("A late CanPlay observer missed a display query");
}

static T Identity<T>() where T : class
{
    var value = (T)RuntimeHelpers.GetUninitializedObject(typeof(T));
    GC.SuppressFinalize(value);
    return value;
}

static long RemoveEvents(CardModel model, NCard card, NHandCardHolder holder)
{
    var leave = AccessTools.DeclaredMethod(typeof(NCard), "UnsubscribeFromModel").CreateDelegate<Action<CardModel>>(card);
    var release = AccessTools.DeclaredMethod(typeof(NHandCardHolder), "UnsubscribeFromEvents").CreateDelegate<Action<CardModel>>(holder);
    var affliction = AccessTools.DeclaredMethod(typeof(NCard), "OnAfflictionChanged").CreateDelegate<Action>(card);
    var enchantment = AccessTools.DeclaredMethod(typeof(NCard), "OnEnchantmentChanged").CreateDelegate<Action>(card);
    var flash = AccessTools.DeclaredMethod(typeof(NHandCardHolder), "Flash").CreateDelegate<Action>(holder);
    var observers = AccessTools.DeclaredField(typeof(CardModel), nameof(CardModel.AfflictionChanged));
    var enchantments = AccessTools.DeclaredField(typeof(CardModel), nameof(CardModel.EnchantmentChanged));
    model.AfflictionChanged += affliction;
    model.AfflictionChanged += flash;
    model.AfflictionChanged += affliction;
    model.EnchantmentChanged += enchantment;
    leave(model);
    if (!((Action)observers.GetValue(model)).GetInvocationList().SequenceEqual(new Delegate[] { affliction, flash }) ||
        enchantments.GetValue(model) != null) throw new Exception("Exit changed the order or count of model subscriptions");
    release(model);
    if (!Equals(observers.GetValue(model), affliction)) throw new Exception("Holder removed another owner's callback");
    leave(model);
    if (observers.GetValue(model) != null) throw new Exception("A pooled card is still subscribed");
    long start = GC.GetAllocatedBytesForCurrentThread();
    for (int i = 0; i < 128; ++i)
    {
        leave(model);
        release(model);
    }
    return GC.GetAllocatedBytesForCurrentThread() - start;
}

static class Observer
{
    public static int Reads;
    public static void Count() => ++Reads;
}
