using System.Reflection;
using System.Runtime.CompilerServices;
using HarmonyLib;
using MegaCrit.Sts2.addons.mega_text;
using MegaCrit.Sts2.Core.Modding;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Cards;
using MegaCrit.Sts2.Core.Nodes.Cards;
using MegaCrit.Sts2.Core.Nodes.Cards.Holders;
using STS2Mobile.Patches;
#if STS2_TARGET_1110 || STS2_TARGET_1130
using System.Reflection.Emit;

// Examine the rewritten game IL without entering Godot. A continuation must
// preserve already published rows, and an empty filter must clear stale focus
// without entering the factory loop. Both paths differ from a synchronous grid.
var grid = typeof(NCardGrid);
var init = AccessTools.DeclaredMethod(grid, "InitGrid", Type.EmptyTypes);
var splitRows = AccessTools.DeclaredMethod(typeof(LibraryGridPatches), "SplitRows")
    .CreateDelegate<Func<IEnumerable<CodeInstruction>, ILGenerator, IEnumerable<CodeInstruction>>>();
var stock = PatchProcessor.GetOriginalInstructions(init, out var generator);
var rewritten = splitRows(stock, generator).ToList();
var rows = typeof(List<List<NGridCardHolder>>);
var focus = AccessTools.DeclaredField(grid, "_lastFocusedHolder");
var clearRows = rows.GetMethod("Clear");
var addRow = rows.GetMethod("Add");
var position = AccessTools.DeclaredMethod(grid, "UpdateGridPositions");
int clear = rewritten.FindIndex(i => i.Calls(clearRows));
int reset = rewritten.FindIndex(i => i.StoresField(focus));
int publish = rewritten.FindIndex(i => i.Calls(addRow));
int layout = rewritten.FindIndex(i => i.Calls(position));
if (clear < 0 || reset <= clear || rewritten[reset - 1].opcode != OpCodes.Ldnull ||
    rewritten.Count(i => i.StoresField(focus)) != 1 || rewritten[2].opcode != OpCodes.Brtrue ||
    rewritten[2].operand is not Label resume)
    throw new Exception("Grid rebuild lost its focus reset or continuation");
int cursor = rewritten.FindIndex(i => i.labels.Contains(resume));
if (cursor <= reset || cursor >= publish || publish >= layout || rewritten[cursor - 1].opcode != OpCodes.Brfalse ||
    rewritten[cursor - 1].operand is not Label empty ||
    rewritten.FindIndex(publish + 1, layout - publish - 1, i => i.labels.Contains(empty)) < 0)
    throw new Exception("Grid continuation clears earlier rows or an empty filter builds holders");
// A deadline can expire on a wide row, at a row boundary, or on the
// partially filled final row. The recycler must see the same contiguous
// window in every case, including when the full deck does not fit.
int visits120 = DeckVisits(120, 7, 4, 51);
int visits60 = DeckVisits(60, 7, 4, 51);
if (visits120 <= visits60 || visits60 <= 1)
    throw new Exception("High refresh displays no longer leave enough frame time for rendering");
DeckVisits(120, 7, 3, 19);
DeckVisits(60, 1, 3, 5);
DeckVisits(120, 8, 1, 3);
if (DeckVisits(120, 7, 4, 51, externalRead: true) != 2)
    throw new Exception("Synchronous consumers saw a partial card list after a read barrier");
Console.WriteLine("PASS: deck slices preserve holder order, the visible window and the short last row.");

static int DeckVisits(float refresh, int columns, int visible, int count, bool externalRead = false)
{
    var slice = new LibraryGridPatches.DeckWindow(columns, refresh);
    var window = new List<List<NGridCardHolder>>();
    var expected = Enumerable.Range(0, Math.Min(count, columns * visible)).Select(_ => Identity<NGridCardHolder>()).ToArray();
    int visits = 0;
    do
    {
        if (++visits > expected.Length) throw new Exception("A deck slice made no progress");
        int first = window.Count == 0 ? 0 : slice.Cursor(window.Count, window[^1].Count);
        slice.Start(first, 0, externalRead && visits == 2);
        int next = slice.First;
        // Simulate a cold, already over-budget entry. It must still make one card.
        long now = visits == 1 ? slice.Budget : 0;
        for (int i = 0; i < slice.RowLimit(visible); i++)
        {
            var row = slice.ResumeRow(window) ?? new List<NGridCardHolder>();
            for (int j = slice.Column; j < slice.ColumnLimit(row.Count, now) && next < count; j++)
            {
                row.Add(expected[next++]);
                now += System.Diagnostics.Stopwatch.Frequency / 1000;
            }
            if (slice.Column == 0) window.Add(row);
        }
        if (next <= first || visits == 1 && next != 1) throw new Exception("An expired deadline split or skipped a card");
    } while (slice.More(window.Count, window[^1].Count, visible, count));
    if (window.Count != visible || window.Take(visible - 1).Any(row => row.Count != columns) ||
        !window.SelectMany(row => row).SequenceEqual(expected, ReferenceEqualityComparer.Instance))
        throw new Exception("Resuming a short row duplicated, omitted or reordered a deck selection");
    return visits;
}
Console.WriteLine("PASS: library grid resumes past cleanup and skips empty rows.");
PreviewTests.Run();
RewardWarmTests.Run();
#endif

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
    var probes = new TextLayoutPatches.FontProbes();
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

// Recycled labels can have new input despite matching dimensions and text length.
var layouts = new TextLayoutPatches.SizeCache(2);
var title = new TextLayoutPatches.LayoutKey("厚甲", "zhs", "", 1, new(90, 26), 0, 12, 26, 0, 1, 1, default, default, false, true, true, false);
var description = title with { Text = "厚甲", Rich = true, Bbcode = true };
layouts.Store(title, 24);
layouts.Store(description, 18);
foreach (var other in new[] {
    title with { Text = "護甲" }, title with { Locale = "zht" }, title with { Language = "zh" },
    title with { FontVersion = 2 }, title with { Bounds = new(90.001f, 26) }, title with { Bounds = new(90, 25) },
    title with { Spacing = -1 }, title with { Minimum = 24 }, title with { Maximum = 32 },
    title with { Previous = 22 }, title with { Scale = 1.2f }, title with { Oversampling = 1.5f },
    title with { Wrap = Godot.TextServer.AutowrapMode.Word }, title with { Direction = Godot.Control.TextDirection.Rtl },
    description with { Horizontal = false }, description with { Vertical = false }, description with { Bbcode = false }
})
    if (layouts.TryGet(other, out _)) throw new Exception($"Stale label size for {other}");
if (!layouts.TryGet(title with { Text = new string(title.Text.ToCharArray()) }, out var titleSize) || titleSize != 24)
    throw new Exception("Equivalent localized titles failed to share layout");
layouts.Store(title with { Text = "護甲" }, 21);
if (layouts.TryGet(description, out _) || !layouts.TryGet(title, out var sizeAfterEviction) || sizeAfterEviction != 24)
    throw new Exception("A frequently drawn title was evicted before a cold description");

// Exercise the actual exit-side event removals without constructing Godot
// nodes. Duplicate subscriptions are legal: each exit removes exactly one.
var harmony = new Harmony("test.card.ui.scopes");
try
{
    var model = (CardModel)RuntimeHelpers.GetUninitializedObject(typeof(StrikeIronclad));
    var card = Identity<NCard>();
    var modelField = PatchProcessor.GetOriginalInstructions(AccessTools.DeclaredPropertyGetter(typeof(NCard), nameof(NCard.Model)))
        .Select(i => i.operand).OfType<FieldInfo>().Single(f => f.FieldType == typeof(CardModel));
    // FieldInfo.SetValue eagerly runs NCard's native StringName initializer.
    ref var boundModel = ref AccessTools.FieldRefAccess<NCard, CardModel>(modelField)(card);
    boundModel = model;
    var holder = Identity<NHandCardHolder>();
    long before = RemoveEvents(model, card, holder);
    CheckModded(model, card, holder, before);
    CardHotPathPatches.Apply(harmony);
    TextLayoutPatches.Install(harmony);
    long after = RemoveEvents(model, card, holder);
    CheckQueries(harmony, model, card);
    if (after >= before) throw new Exception($"Repeated exits still allocate delegates: {before} -> {after}");
    Console.WriteLine($"PASS: nested UI queries, live preview, font probes and card/holder exit subscriptions ({before} -> {after} bytes).");
}
finally { harmony.UnpatchAll(harmony.Id); }

static void CheckModded(CardModel model, NCard card, NHandCardHolder holder, long vanillaBytes)
{
    var mod = new Harmony("test.card.foreign");
    var compat = new Harmony("test.card.modded");
    var title = AccessTools.DeclaredMethod(typeof(NCard), "UpdateTitleLabel");
    var rich = AccessTools.DeclaredMethod(typeof(MegaRichTextLabel), "AdjustFontSize");
    var plain = AccessTools.DeclaredMethod(typeof(MegaLabel), "AdjustFontSize");
    bool Owned(MethodInfo method) => Harmony.GetPatchInfo(method)?.Owners.Contains(compat.Id) == true;
    try
    {
        mod.Patch(AccessTools.DeclaredMethod(typeof(ModManager), nameof(ModManager.IsRunningModded)),
            postfix: new HarmonyMethod(typeof(Observer), nameof(Observer.Modded)));
        var count = new HarmonyMethod(typeof(Observer), nameof(Observer.Count));
        mod.Patch(title, prefix: count);
        mod.Patch(rich, prefix: count);
        mod.Patch(AccessTools.DeclaredPropertyGetter(typeof(CardModel), nameof(CardModel.CombatState)), prefix: count);
        CardHotPathPatches.Apply(compat);
        if (Owned(title) || !Owned(AccessTools.DeclaredMethod(typeof(NCard), "UpdateEnergyCostColor")) ||
            !Owned(AccessTools.DeclaredMethod(typeof(NCard), "_Ready")) ||
            AccessTools.DeclaredMethod(typeof(NCard), "UpdatePortrait") is { } portrait && !Owned(portrait))
            throw new Exception("An unrelated presentation conflict disabled safe card optimizations or was overwritten");
        if (Owned(plain)) throw new Exception("Card installation bypassed the separate text build gate");
        TextLayoutPatches.Install(compat);
        if (!Owned(plain) || Owned(rich)) throw new Exception("A rich label hook must not disable plain label layout");
        if (Owned(AccessTools.DeclaredMethod(typeof(NCard), "UpdateVisuals")) ||
            Owned(AccessTools.DeclaredMethod(typeof(NHandCardHolder), "UpdateCard")) ||
            RemoveEvents(model, card, holder) != vanillaBytes)
            throw new Exception("Modded cards must retain their original visual queries and event accessors");

        // Observe a side effect below CanPlay, not a Harmony hook on CanPlay
        // itself (which independently prevents reuse even without mods).
        Observer.Reads = 0;
        using var costs = new CardHotPathPatches.CostScope(card);
        CardHotPathPatches.QueryCost(model, out _, out _);
        int first = Observer.Reads;
        CardHotPathPatches.QueryCost(model, out _, out _);
        if (first == 0 || Observer.Reads != first * 2) throw new Exception("A modded playability query was suppressed");
    }
    finally
    {
        compat.UnpatchAll(compat.Id);
        mod.UnpatchAll(mod.Id);
        AccessTools.DeclaredField(typeof(CardHotPathPatches), "_installed").SetValue(null, false);
    }
}

static void CheckQueries(Harmony harmony, CardModel model, NCard card)
{
    // Count real detached-card evaluations without replacing CanPlay itself.
    var state = AccessTools.DeclaredPropertyGetter(typeof(CardModel), nameof(CardModel.CombatState));
    harmony.Patch(state, prefix: new HarmonyMethod(typeof(Observer), nameof(Observer.Count)));
    var other = (CardModel)RuntimeHelpers.GetUninitializedObject(typeof(StrikeIronclad));
    Observer.Reads = 0;
    using (new CardHotPathPatches.CostScope(card))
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
    public static void Modded(ref bool __result) => __result = true;
    public static void Count() => ++Reads;
}
