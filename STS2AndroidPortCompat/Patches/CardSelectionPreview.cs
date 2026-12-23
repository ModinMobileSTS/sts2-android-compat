#if STS2_TARGET_1110 || STS2_TARGET_1130
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Multiplayer.Game;
using MegaCrit.Sts2.Core.Nodes.Cards;
using MegaCrit.Sts2.Core.Nodes.Cards.Holders;
using MegaCrit.Sts2.Core.Nodes.Screens.CardSelection;
using MegaCrit.Sts2.Core.Runs;

namespace STS2Mobile.Patches;

internal static class CardSelectionPolicy
{
    private static readonly HashSet<Type> Modified = new();

    internal static void Snapshot(Harmony harmony)
    {
        // Called after normal mod loading. Never enumerate a card pool or invoke
        // a model provider just to decide whether a presentation shortcut is safe.
        Modified.Clear();
        foreach (var method in Harmony.GetAllPatchedMethods())
            if (method.DeclaringType is { } owner && owner.Assembly == typeof(CardModel).Assembly &&
                typeof(AbstractModel).IsAssignableFrom(owner) && !Clean(method, harmony)) Modified.Add(owner);
    }

    internal static bool Clean(MethodBase method, Harmony harmony) => method != null &&
        Harmony.GetPatchInfo(method)?.Owners.Any(id => id != harmony.Id) != true;

    internal static bool Solo() => OS.GetThreadCallerId() == OS.GetMainThreadId() &&
        RunManager.Instance.NetService?.Type == NetGameType.Singleplayer && !RunManager.Instance.IsCleaningUp;

    internal static bool Stock(CardModel card) => card != null && StockModel(card) &&
        (card.Enchantment == null || StockModel(card.Enchantment)) &&
        (card.Affliction == null || StockModel(card.Affliction));

    private static bool StockModel(AbstractModel model)
    {
        var type = model.GetType();
        if (type.Assembly != typeof(CardModel).Assembly) return false;
        for (; type != typeof(object); type = type.BaseType)
            if (Modified.Contains(type)) return false;
        return true;
    }
}

// Preserve the original public factories, selection and preview handlers. The
// sole skipped block creates a detached upgraded copy of an unmodified card.
internal static class CardSelectionPreview
{
    // Holders can outlive a run in NodePool. Never root a previous card / player here.
    private static readonly ConditionalWeakTable<NGridCardHolder, WeakReference<CardModel>> Pending = new();
    private static AccessTools.FieldRef<NCardGrid, List<CardModel>> _cards;
    private static AccessTools.FieldRef<NGridCardHolder, CardModel> _upgrade;
    private static AccessTools.FieldRef<NGridCardHolder, bool> _showing;
    private static Action<NGridCardHolder> _update;
    [ThreadStatic] private static Candidates _active;
    [ThreadStatic] private static bool _installing;
    private static bool _guarded;

    internal readonly record struct Candidates(IReadOnlyList<CardModel> Deck, IReadOnlyList<CardCreationResult> Rewards)
    {
        internal bool Contains(CardModel card)
        {
            if (Deck != null)
                for (int i = 0; i < Deck.Count; i++)
                    if (ReferenceEquals(Deck[i], card)) return true;
            if (Rewards != null)
                for (int i = 0; i < Rewards.Count; i++)
                    if (Rewards[i]?.GetType() == typeof(CardCreationResult) && ReferenceEquals(Rewards[i].Card, card)) return true;
            return false;
        }
    }

    internal static void Install(Harmony harmony)
    {
        var holder = typeof(NGridCardHolder);
        if (PerformanceGameBuild.Series(holder.Assembly) < 111) return;
        var update = AccessTools.DeclaredMethod(holder, "UpdateCardModel", Type.EmptyTypes);
        var display = AccessTools.DeclaredMethod(holder, "SetIsPreviewingUpgrade", [typeof(bool)]);
        bool Clean(MethodBase m) => CardSelectionPolicy.Clean(m, harmony);
        if (!Clean(update) || !Clean(display) || !Clean(AccessTools.DeclaredMethod(holder, "Create", [typeof(NCard)])) ||
            !Clean(AccessTools.DeclaredMethod(holder, "_Ready")) || !Clean(AccessTools.DeclaredMethod(typeof(AbstractModel), "MutableClone")) ||
            !Clean(AccessTools.DeclaredMethod(typeof(CardModel), "UpgradeInternal")) ||
            !Clean(AccessTools.DeclaredPropertyGetter(typeof(CardModel), "IsUpgradable"))) return;
        _cards = AccessTools.FieldRefAccess<NCardGrid, List<CardModel>>("_cards");
        _upgrade = AccessTools.FieldRefAccess<NGridCardHolder, CardModel>("_upgradedCard");
        _showing = AccessTools.FieldRefAccess<NGridCardHolder, bool>("_isPreviewingUpgrade");
        _update = update.CreateDelegate<Action<NGridCardHolder>>();
        var patch = typeof(CardSelectionPreview);
        harmony.Patch(display, prefix: new HarmonyMethod(patch, nameof(EnsurePreview)));
        try
        {
            _installing = true;
            harmony.Patch(update, transpiler: new HarmonyMethod(patch, nameof(GuardCopy)));
        }
        finally { _installing = false; }
        if (!_guarded) return;
        var grid = AccessTools.DeclaredMethod(typeof(NCardGrid), "InitGrid", Type.EmptyTypes);
        var refresh = AccessTools.DeclaredMethod(typeof(NCardRewardSelectionScreen), "RefreshOptions");
        if (Clean(grid)) harmony.Patch(grid, prefix: new HarmonyMethod(patch, nameof(EnterGrid)),
            finalizer: new HarmonyMethod(patch, nameof(Leave)));
        if (Clean(refresh) && Clean(AccessTools.DeclaredPropertyGetter(typeof(CardCreationResult), "Card")) &&
            refresh.GetParameters() is [{ ParameterType: var options }, _] && options == typeof(IReadOnlyList<CardCreationResult>))
            harmony.Patch(refresh, prefix: new HarmonyMethod(patch, nameof(EnterRewards)),
                finalizer: new HarmonyMethod(patch, nameof(Leave)));
    }

    private static void EnterGrid(NCardGrid __instance, out Candidates __state)
    {
        __state = _active;
        _active = __instance.GetType() == typeof(NCardGrid) && !__instance.IsShowingUpgrades &&
            __instance.GetParent() is NDeckCardSelectScreen && CardSelectionPolicy.Solo()
            ? new(_cards(__instance), null) : default;
    }

    private static void EnterRewards(NCardRewardSelectionScreen __instance, IReadOnlyList<CardCreationResult> __0, out Candidates __state)
    {
        __state = _active;
        _active = __instance.GetType() == typeof(NCardRewardSelectionScreen) && CardSelectionPolicy.Solo() &&
            __0 is List<CardCreationResult> or CardCreationResult[] ? new(null, __0) : default;
    }

    private static void Leave(Candidates __state) => _active = __state;

    private static bool Defer(NGridCardHolder holder, CardModel model) => TryDefer(holder, model, _active);

    internal static bool TryDefer(NGridCardHolder holder, CardModel model, Candidates active)
    {
        if (holder.GetType() != typeof(NGridCardHolder) || !active.Contains(model) || _showing(holder) ||
            !CardSelectionPolicy.Stock(model) || model.Enchantment != null || model.Affliction != null)
        {
            Pending.Remove(holder);
            return false;
        }
        using var trace = FrameTrace.Measure("cards.defer_preview");
        _upgrade(holder) = null; // The pool may still hold the previous card's copy.
        Pending.GetValue(holder, static _ => new(null)).SetTarget(model);
        return true;
    }

    internal static bool Take(NGridCardHolder holder, CardModel model)
    {
        if (!Pending.TryGetValue(holder, out var pending) || !pending.TryGetTarget(out var expected)) return false;
        pending.SetTarget(null);
        return ReferenceEquals(expected, model);
    }

    private static void EnsurePreview(NGridCardHolder __instance, bool __0)
    {
        if (!__0 || !Pending.TryGetValue(__instance, out _) || !__instance.Visible || __instance.CardNode?.Model is not { } model ||
            !ReferenceEquals(__instance.CardModel, model) || !model.IsUpgradable || !Take(__instance, model)) return;
        // Re-enter vanilla with deferral off, so its own upgrade semantics and
        // input validation remain authoritative, even on a reentrant preview.
        var saved = _active;
        _active = default;
        using var trace = FrameTrace.Measure("cards.upgrade_clone");
        try { _update(__instance); }
        finally { _active = saved; }
    }

    private static IEnumerable<CodeInstruction> GuardCopy(IEnumerable<CodeInstruction> instructions, ILGenerator generator)
    {
        // If a later Harmony owner rebuilds the method, restore eager behavior.
        if (!_installing) return instructions;
        var code = instructions.ToList();
        var clone = AccessTools.DeclaredMethod(typeof(AbstractModel), "MutableClone");
        var upgrade = AccessTools.DeclaredMethod(typeof(CardModel), "UpgradeInternal", [typeof(bool)]);
        var copy = AccessTools.DeclaredField(typeof(NGridCardHolder), "_upgradedCard");
        int start = code.FindIndex(i => i.Calls(clone)) - 2;
        int end = start + 9;
        if (start < 2 || end >= code.Count || !code[start - 2].Calls(AccessTools.DeclaredPropertyGetter(typeof(CardModel), "IsUpgradable")) ||
            code[start - 1].opcode.FlowControl != FlowControl.Cond_Branch || !code[start].IsLdarg(0) || !code[start + 1].IsLdloc() ||
            code[start + 3].opcode != OpCodes.Castclass || !Equals(code[start + 3].operand, typeof(CardModel)) ||
            !code[start + 4].StoresField(copy) || !code[start + 5].IsLdarg(0) || !code[start + 6].LoadsField(copy) ||
            !code[start + 7].LoadsConstant(0) || !code[start + 8].Calls(upgrade) || !code[end].IsLdarg(0) ||
            code.Skip(start).Take(9).Any(i => i.labels.Count != 0 || i.blocks.Count != 0)) return code;
        _guarded = true;
        var skip = generator.DefineLabel();
        code[end].labels.Add(skip);
        code.InsertRange(start, [new CodeInstruction(OpCodes.Ldarg_0), code[start + 1].Clone(),
            CodeInstruction.Call(typeof(CardSelectionPreview), nameof(Defer)), new CodeInstruction(OpCodes.Brtrue, skip)]);
        return code;
    }
}
#endif
