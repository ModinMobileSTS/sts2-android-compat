using System;
using System.Threading.Tasks;
using HarmonyLib;
#if STS2_TARGET_1130 || STS2_TARGET_1110
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using Godot;
using MegaCrit.Sts2.Core.Assets;
using MegaCrit.Sts2.Core.Commands;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Modding;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Multiplayer.Game;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Nodes.Cards;
using MegaCrit.Sts2.Core.Nodes.Cards.Holders;
using MegaCrit.Sts2.Core.Nodes.Combat;
using MegaCrit.Sts2.Core.Nodes.Pooling;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;
#endif

namespace STS2Mobile.Patches;

internal static class HandBatchPatches
{
#if STS2_TARGET_1130 || STS2_TARGET_1110
    private const int Capacity = 12;
    private const string CardPath = "res://scenes/cards/card.tscn";
    private const string HolderPath = "res://scenes/cards/holders/hand_card_holder.tscn";
    private static readonly Stack<NHandCardHolder> Holders = new(Capacity);
    private static readonly WeakReference<CardModel> Drawing = new(null);
    private static readonly WeakReference<Task> Adding = new(null);
    private static readonly Callable FlushLayout = Callable.From(Flush);
    private static PackedScene _source;
    private static CombatRoom _room;
    private static NPlayerHand _dirty;
    private static int _generation;
    private static bool _installed, _inner, _outer, _draw, _factory;
    [ThreadStatic] private static bool _installing;

    internal static void Install(Harmony harmony)
    {
        if (_installed || PerformanceGameBuild.Series(typeof(NGame).Assembly) < 111 || ModManager.IsRunningModded()) return;
        _installed = true;
        try
        {
            var hand = typeof(NPlayerHand);
            var inner = AccessTools.DeclaredMethod(hand, "AddCardHolder", [typeof(NHandCardHolder), typeof(int)]);
            var outer = AccessTools.DeclaredMethod(hand, nameof(NPlayerHand.Add), [typeof(NCard), typeof(int)]);
            var create = AccessTools.DeclaredMethod(typeof(NHandCardHolder), nameof(NHandCardHolder.Create), [typeof(NCard), hand]);
            var draw = AccessTools.DeclaredMethod(typeof(CardPileCmd), "DrawInternal");
            var machine = draw?.GetCustomAttribute<AsyncStateMachineAttribute>()?.StateMachineType;
            var move = machine?.GetMethod("MoveNext", BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Instance);
            var cleanup = AccessTools.DeclaredMethod(typeof(RunManager), nameof(RunManager.CleanUp), [typeof(bool)]);
            bool Stock(MethodInfo m) => m != null && Harmony.GetPatchInfo(m)?.Owners.Any(owner => owner != harmony.Id) != true;
            if (inner?.ReturnType != typeof(void) || outer?.ReturnType != typeof(NHandCardHolder) ||
                create?.ReturnType != typeof(NHandCardHolder) || !Stock(create) || !Stock(inner) || !Stock(outer) ||
                !Stock(AccessTools.DeclaredMethod(hand, "RefreshLayout", Type.EmptyTypes)) ||
                !Stock(AccessTools.DeclaredMethod(hand, nameof(NPlayerHand.ForceRefreshCardIndices), Type.EmptyTypes)) ||
                !Stock(cleanup) || !Stock(draw) || !Stock(move) || !Stock(PileAdd()) ||
                !Stock(AccessTools.DeclaredMethod(typeof(NCard), nameof(NCard.OnInstantiated), Type.EmptyTypes)) ||
                !Stock(AccessTools.DeclaredMethod(typeof(NCard), nameof(NCard._Ready), Type.EmptyTypes)) ||
                !Stock(AccessTools.DeclaredMethod(typeof(NHandCardHolder), nameof(NHandCardHolder._Ready), Type.EmptyTypes)) ||
                Harmony.GetAllPatchedMethods().Any(m => m.DeclaringType is { IsGenericType: true } t &&
                    t.GetGenericTypeDefinition() == typeof(NodePool<>))) return;

            _installing = true;
            harmony.Patch(cleanup, prefix: new HarmonyMethod(typeof(HandBatchPatches), nameof(Clear)));
            RunManager.Instance.RoomExited += Clear;
            NGame.Instance.TreeExiting += Clear;
            harmony.Patch(create, transpiler: new HarmonyMethod(typeof(HandBatchPatches), nameof(Factory)));
            harmony.Patch(outer, transpiler: new HarmonyMethod(typeof(HandBatchPatches), nameof(Layout)));
            if (_outer) harmony.Patch(inner, transpiler: new HarmonyMethod(typeof(HandBatchPatches), nameof(Layout)));
            if (_inner) harmony.Patch(move, transpiler: new HarmonyMethod(typeof(HandBatchPatches), nameof(Draw)));
        }
        catch (Exception error)
        {
            _inner = _outer = _draw = _factory = false;
            PatchHelper.Log($"Hand batching unavailable: {error.Message}");
        }
        finally { _installing = false; }
    }

    private static bool SinglePlayer() => OS.GetThreadCallerId() == OS.GetMainThreadId() &&
        RunManager.Instance.NetService?.Type == NetGameType.Singleplayer && !RunManager.Instance.IsCleaningUp;

    // Only omit the intermediate layout. The final one must run AFTER Add
    // restores GlobalPosition, since SetTargetPosition immediately starts lerping.
    private static IEnumerable<CodeInstruction> Layout(IEnumerable<CodeInstruction> instructions, MethodBase __originalMethod)
    {
        bool outer = __originalMethod.Name == nameof(NPlayerHand.Add);
        if (outer) _outer = false;
        else _inner = false;
        if (!_installing) return instructions;
        var code = instructions.ToList();
        var refresh = AccessTools.DeclaredMethod(typeof(NPlayerHand), "RefreshLayout", Type.EmptyTypes);
        int at = code.FindIndex(i => i.Calls(refresh));
        if (at < 1 || !code[at - 1].IsLdarg(0) || code[at].labels.Count != 0 || code[at].blocks.Count != 0 ||
            code.Count(i => i.Calls(refresh)) != 1) return code;
        if (outer)
        {
            var add = AccessTools.DeclaredMethod(typeof(NPlayerHand), "AddCardHolder", [typeof(NHandCardHolder), typeof(int)]);
            if (!code.Take(at).Any(i => i.Calls(add))) return code;
            code.Insert(at++, new CodeInstruction(OpCodes.Ldarg_1));
        }
        code[at].opcode = OpCodes.Call;
        code[at].operand = PatchHelper.Method(typeof(HandBatchPatches), outer ? nameof(AfterPosition) : nameof(BeforeFocus));
        if (outer) _outer = true;
        else _inner = true;
        return code;
    }

    private static bool Interactive(NPlayerHand hand) => hand.IsInCardSelection || hand.InCardPlay ||
        hand.FocusedHolder != null || hand.CardHolderContainer.HasFocus();

    private static void BeforeFocus(NPlayerHand hand)
    {
        // Preserve the synchronous focus navigation graph for TryGrabFocus.
        if (!_inner || !_outer || !SinglePlayer() || Interactive(hand)) hand.ForceRefreshCardIndices();
    }

    private static void AfterPosition(NPlayerHand hand, NCard card)
    {
        if (_outer && _inner && _draw && SinglePlayer() && Drawing.TryGetTarget(out var model) && ReferenceEquals(model, card.Model) &&
            Adding.TryGetTarget(out var add) && !add.IsCompleted && !Interactive(hand) && hand == NPlayerHand.Instance)
        {
            Drawing.SetTarget(null);
            if (_dirty == hand) return;
            _dirty = hand;
            FlushLayout.CallDeferred();
            return;
        }
        if (_dirty == hand) _dirty = null;
        hand.ForceRefreshCardIndices();
    }

    private static void Flush()
    {
        var hand = _dirty;
        _dirty = null;
        if (GodotObject.IsInstanceValid(hand) && hand.IsInsideTree() && !hand.IsQueuedForDeletion() && hand == NPlayerHand.Instance)
            hand.ForceRefreshCardIndices();
    }

    private static MethodInfo PileAdd() => AccessTools.DeclaredMethod(typeof(CardPileCmd), nameof(CardPileCmd.Add),
        [typeof(CardModel), typeof(CardPile), typeof(CardPilePosition), typeof(AbstractModel), typeof(bool)]);

    private static IEnumerable<CodeInstruction> Draw(IEnumerable<CodeInstruction> instructions, MethodBase __originalMethod)
    {
        _draw = false;
        if (!_installing) return instructions;
        var code = instructions.ToList();
        var count = AccessTools.DeclaredField(__originalMethod.DeclaringType, "count");
        var add = PileAdd();
        if (count?.FieldType != typeof(decimal) || count.IsStatic || add?.ReturnType != typeof(Task<CardPileAddResult>) ||
            !add.IsStatic || code.Count(i => i.Calls(add)) != 1) return code;
        int at = code.FindIndex(i => i.Calls(add));
        if (code[at].labels.Count != 0 || code[at].blocks.Count != 0) return code;
        code[at].operand = PatchHelper.Method(typeof(HandBatchPatches), nameof(AddDrawnCard));
        code.InsertRange(at, [new(OpCodes.Ldarg_0), new(OpCodes.Ldfld, count)]);
        _draw = true;
        return code;
    }

    // DrawInternal already awaits a nonzero scale tween per card, including
    // Instant (10 ms). Never add a second wait to the action or a model hook.
    // Scope batching to the exact pending Add, not an ambient async flag: the
    // tween callback runs outside the draw's ExecutionContext. Overlapping
    // draws can evict this hint; the displaced card simply lays out normally.
    private static Task<CardPileAddResult> AddDrawnCard(CardModel card, CardPile pile, CardPilePosition position,
        AbstractModel clonedBy, bool skipVisuals, decimal count)
    {
        var task = CardPileCmd.Add(card, pile, position, clonedBy, skipVisuals);
        if (_draw && _inner && _outer && count > 1 && !task.IsCompleted && SinglePlayer())
        {
            Drawing.SetTarget(card);
            Adding.SetTarget(task);
        }
        return task;
    }

    // Substitute only the allocation in Create. Stock naming, card binding,
    // hand assignment, signals and Ready still run once on a virgin subtree.
    private static IEnumerable<CodeInstruction> Factory(IEnumerable<CodeInstruction> instructions)
    {
        _factory = false;
        if (!_installing) return instructions;
        var code = instructions.ToList();
        var call = code.SingleOrDefault(i => i.opcode == OpCodes.Callvirt && i.operand is MethodInfo m &&
            m.DeclaringType == typeof(PackedScene) && m.Name == nameof(PackedScene.Instantiate) &&
            m.ReturnType == typeof(NHandCardHolder) && m.GetParameters() is [{ ParameterType: var p }] &&
            p == typeof(PackedScene.GenEditState));
        if (call == null) return code;
        call.opcode = OpCodes.Call;
        call.operand = PatchHelper.Method(typeof(HandBatchPatches), nameof(TakeHolder));
        _factory = true;
        return code;
    }

    private static NHandCardHolder TakeHolder(PackedScene scene, PackedScene.GenEditState edit)
    {
        if (edit == PackedScene.GenEditState.Disabled && Holders.Count > 0 && ReferenceEquals(scene, _source) &&
            SinglePlayer() && ReferenceEquals(_room, RunManager.Instance.DebugOnlyGetState()?.CurrentRoom))
        {
            var holder = Holders.Pop();
            if (Holders.Count == 0) _source = null;
            if (GodotObject.IsInstanceValid(holder)) return holder;
        }
        return scene.Instantiate<NHandCardHolder>(edit);
    }

    private static void Clear()
    {
        _generation++;
        _dirty = null;
        _room = null;
        _source = null;
        Drawing.SetTarget(null);
        Adding.SetTarget(null);
        while (Holders.TryPop(out var holder))
            if (GodotObject.IsInstanceValid(holder)) holder.Free();
    }

    // Vanilla already seeds 30 cards. Top up only a depleted pool, exactly
    // like its constructor. Get/Free is NOT safe on nodes before first Ready:
    // OnFreedToPool dereferences controls initialized by Ready.
    private static List<NCard> FreeCards()
    {
        var type = typeof(NodePool<NCard>);
        if (AccessTools.DeclaredField(typeof(NodePool), "_pools")?.GetValue(null) is not IDictionary pools ||
            pools[typeof(NCard)] is not NodePool<NCard> pool || pool.GetType() != type ||
            AccessTools.DeclaredField(type, "_scenePath")?.GetValue(pool) is not CardPath ||
            AccessTools.DeclaredField(type, "_freeObjects")?.GetValue(pool) is not List<NCard> free) return null;
        return free;
    }

    internal static async Task WarmAsync(ulong deadline, Func<bool> active)
    {
        if (!_factory || !SinglePlayer() || !active() || Time.GetTicksUsec() >= deadline ||
            RunManager.Instance.DebugOnlyGetState()?.CurrentRoom is not CombatRoom room || _room == room) return;
        Clear();
        _room = room;
        int generation = _generation;
        try
        {
            var slice = new WarmupSlice(Time.GetTicksUsec(), deadline);
            var cards = FreeCards();
            while (generation == _generation && active() && Time.GetTicksUsec() < deadline &&
                   (Holders.Count < Capacity || cards?.Count < Capacity))
            {
                if (slice.NeedsFrame(Time.GetTicksUsec()))
                {
                    await RunEntryCollection.WaitForDraw();
                    slice.Restart(Time.GetTicksUsec());
                    continue;
                }
                bool card = cards != null && cards.Count < Capacity && cards.Count <= Holders.Count;
                string path = card ? CardPath : HolderPath;
                var scene = PreloadManager.Cache.GetScene(path);
                if (scene?.ResourcePath != path || !slice.Take(Time.GetTicksUsec())) break;
                if (!card && _source != null && !ReferenceEquals(_source, scene)) break;
                var node = scene.Instantiate();
                try
                {
                    if (generation != _generation || !active()) break;
                    if (card && node?.GetType() == typeof(NCard))
                    {
                        var fresh = (NCard)node;
                        fresh.OnInstantiated();
                        cards.Add(fresh);
                    }
                    else if (!card && node?.GetType() == typeof(NHandCardHolder))
                    {
                        _source = scene;
                        Holders.Push((NHandCardHolder)node);
                    }
                    else break;
                    node = null;
                }
                finally { if (GodotObject.IsInstanceValid(node)) node.Free(); }
            }
            if (generation == _generation && !active()) Clear();
        }
        catch (OperationCanceledException)
        {
            if (generation == _generation) Clear();
            throw;
        }
        catch (Exception error)
        {
            if (generation == _generation) Clear();
            PatchHelper.Log($"Hand prewarm skipped: {error.Message}");
        }
    }
#endif
}
