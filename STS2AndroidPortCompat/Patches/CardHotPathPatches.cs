using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.addons.mega_text;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Entities.Text;
using MegaCrit.Sts2.Core.Helpers.Models;
using MegaCrit.Sts2.Core.Modding;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Nodes.Cards;
using MegaCrit.Sts2.Core.Nodes.Cards.Holders;
using MegaCrit.Sts2.Core.Nodes.Combat;
using Label = Godot.Label;

namespace STS2Mobile.Patches;

internal static class CardHotPathPatches
{
    private static readonly Type Card = typeof(NCard);
    private static readonly Type Holder = typeof(NHandCardHolder);
    private static readonly MethodInfo Check = Method(typeof(CardModel), "CanPlay", typeof(bool),
        typeof(UnplayableReason).MakeByRefType(), typeof(AbstractModel).MakeByRefType());
    private static readonly MethodInfo Playable = Method(typeof(CardModel), "CanPlay", typeof(bool));
    [ThreadStatic] private static bool _installing;
    private static bool _installed;

    internal static void Apply(Harmony harmony)
    {
        // Modded rules, event accessors and presentation hooks can all have side effects.
        // In particular, matching card/model IDs do not imply a pure ShouldPlay hook.
        try
        {
            if (_installed || ModManager.IsRunningModded()) return;
            _installed = true;
            _installing = true;
            Install(harmony, Method(typeof(NPlayerHand), "RefreshLayout", typeof(void)), nameof(HandLayout));
            Install(harmony, Method(Card, "_Ready", typeof(void)), nameof(ReadyPaths));
            Install(harmony, Method(Holder, "_Ready", typeof(void)), nameof(ReadyPaths));
            Install(harmony, Method(typeof(NCardHolder), "ConnectSignals", typeof(void)), nameof(ReadyPaths));
            Install(harmony, Method(Card, "SubscribeToModel", typeof(void), typeof(CardModel)), nameof(CardEvents));
            Install(harmony, Method(Card, "UnsubscribeFromModel", typeof(void), typeof(CardModel)), nameof(CardEvents));
            Install(harmony, Method(Holder, "SubscribeToEvents", typeof(void), typeof(CardModel)), nameof(HolderEvents));
            Install(harmony, Method(Holder, "UnsubscribeFromEvents", typeof(void), typeof(CardModel)), nameof(HolderEvents));
            Install(harmony, Method(Card, "UpdateTitleLabel", typeof(void)), nameof(Colors));
            Install(harmony, Method(Card, "UpdateEnergyCostColor", typeof(void), typeof(PileType)), nameof(Colors));
            Install(harmony, Method(Card, "UpdateStarCostColor", typeof(void), typeof(PileType)), nameof(Colors));
            Install(harmony, Method(Card, "UpdatePortrait", typeof(void)), nameof(Portrait));
            Install(harmony, Method(typeof(MegaLabel), "AdjustFontSize", typeof(void)), nameof(LabelLayout));
            Install(harmony, Method(typeof(MegaRichTextLabel), "AdjustFontSize", typeof(void)), nameof(FontLayout));
            InstallQueries(harmony);
        }
        catch (Exception error)
        {
            PatchHelper.Log($"Card UI optimization unavailable: {error.Message}");
        }
        finally { _installing = false; }
    }

    private static MethodInfo Method(Type type, string name, Type result, params Type[] args)
    {
        const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly;
        MethodInfo method = type.GetMethod(name, flags | BindingFlags.ExactBinding, null, args, null);
        return method?.ReturnType == result && !method.ContainsGenericParameters ? method : null;
    }

    private static bool Unpatched(MethodInfo method) => method != null && Harmony.GetPatchInfo(method)?.Owners.Count is null or 0;

    private static bool Install(Harmony harmony, MethodInfo method, string transpiler)
    {
        if (method == null || Harmony.GetPatchInfo(method)?.Owners.Any(id => id != harmony.Id) == true) return false;
        try
        {
            harmony.Patch(method, transpiler: new HarmonyMethod(typeof(CardHotPathPatches), transpiler));
            return true;
        }
        catch (Exception error)
        {
            PatchHelper.Log($"Skipping {method.DeclaringType.Name}.{method.Name}: {error.Message}");
            return false;
        }
    }

    private static void Call(CodeInstruction instruction, string helper)
    {
        instruction.opcode = OpCodes.Call;
        instruction.operand = PatchHelper.Method(typeof(CardHotPathPatches), helper);
    }

    // A query belongs to just one synchronous pair of UI consumers. Never patch
    // CardModel itself. Direct plays, targeting, queue validation, standalone cost
    // animations and the next refresh (even in this frame) always query again.
    private readonly record struct Query(CardModel Model, bool Result, UnplayableReason Reason, AbstractModel Preventer);
    [ThreadStatic] private static Query _cost;
    [ThreadStatic] private static CardModel _painting;
    [ThreadStatic] private static Query _glow;
    private static Action<NCard, PileType> _energy;
    private static Action<NCard, PileType> _stars;
    private static Func<NHandCardHolder, bool> _gold;
    private static volatile bool _shareCosts;

    private static void InstallQueries(Harmony harmony)
    {
        var energy = Method(Card, "UpdateEnergyCostVisuals", typeof(void), typeof(PileType));
        var stars = Method(Card, "UpdateStarCostVisuals", typeof(void), typeof(PileType));
        var visuals = Method(Card, "UpdateVisuals", typeof(void), typeof(PileType), typeof(CardPreviewMode));
        var gold = Method(Holder, "get_ShouldGlowGold", typeof(bool));
        var update = Method(Holder, "UpdateCard", typeof(void));
        bool canShare = Unpatched(Check) && Check.GetParameters().All(p => p.IsOut) && Unpatched(Playable);
        var state = typeof(CardModel).GetProperty("CombatState")?.PropertyType;
        var energyColor = CostColor("GetEnergyCostColor", state);
        var starColor = CostColor("GetStarCostColor", state);
        if (canShare && Unpatched(visuals) && Unpatched(energy) && Unpatched(stars) &&
            Unpatched(energyColor) && Unpatched(starColor) &&
            Install(harmony, energyColor, nameof(CostQuery)) && Install(harmony, starColor, nameof(CostQuery)) &&
            Install(harmony, energy, nameof(CostQuery)) && Install(harmony, stars, nameof(CostQuery)))
        {
            _energy = energy.CreateDelegate<Action<NCard, PileType>>();
            _stars = stars.CreateDelegate<Action<NCard, PileType>>();
            _shareCosts = true;
        }
        Install(harmony, visuals, nameof(Visuals));
        if (canShare && Unpatched(update) && Unpatched(gold) && Install(harmony, gold, nameof(GoldQuery)))
        {
            _gold = gold.CreateDelegate<Func<NHandCardHolder, bool>>();
            Install(harmony, update, nameof(Highlight));
        }
    }

    private static MethodInfo CostColor(string name, Type state)
    {
        if (state?.FullName is not ("MegaCrit.Sts2.Core.Combat.CombatState" or "MegaCrit.Sts2.Core.Combat.ICombatState")) return null;
        var color = typeof(CardCostHelper).GetMethod(name, [typeof(CardModel), state]);
        return color?.ReturnType == typeof(CardCostColor) && color.IsStatic ? color : null;
    }

    private static IEnumerable<CodeInstruction> CostQuery(IEnumerable<CodeInstruction> instructions)
    {
        // A later owner rebuilding any of these methods can introduce mutations
        // between consumers. Stop sharing across all four sites in that case.
        if (!_installing)
        {
            _shareCosts = false;
            return instructions;
        }
        var code = instructions.ToList();
        int check = code.FindIndex(i => i.Calls(Check));
        if (check < 0 || check != code.FindLastIndex(i => i.Calls(Check))) return code;
        Call(code[check], nameof(QueryCost));
        return code;
    }

    internal readonly ref struct CostScope
    {
        private readonly CardModel _outer;
        private readonly Query _previous;

        internal CostScope(CardModel model)
        {
            _outer = _painting;
            _previous = _cost;
            _painting = model;
            _cost = default;
        }

        public void Dispose() { _cost = _previous; _painting = _outer; }
    }

    private static void PaintCosts(NCard card, PileType pile)
    {
        using var scope = new CostScope(_shareCosts ? card.Model : null);
        _energy(card, pile);
        _stars(card, pile);
    }

    // Both cost colors and both blocked icons ask the same question. Each
    // still computes its own display, including local and hooked modifiers.
    internal static bool QueryCost(CardModel model, out UnplayableReason reason, out AbstractModel preventer)
    {
        if (!ReferenceEquals(_painting, model) || _painting == null)
            return model.CanPlay(out reason, out preventer);
        if (_cost.Model == null)
        {
            bool result = model.CanPlay(out reason, out preventer);
            _cost = new(model, result, reason, preventer);
            return result;
        }
        if (!Unpatched(Check)) return model.CanPlay(out reason, out preventer);
        reason = _cost.Reason;
        preventer = _cost.Preventer;
        return _cost.Result;
    }

    private static IEnumerable<CodeInstruction> Highlight(IEnumerable<CodeInstruction> instructions, ILGenerator generator)
    {
        if (!_installing) return instructions;
        var code = instructions.ToList();
        int first = code.FindIndex(i => i.Calls(Playable));
        if (first < 0 || first != code.FindLastIndex(i => i.Calls(Playable)) ||
            code.FindIndex(i => i.Calls(_gold.Method)) <= first || code.Count(i => i.Calls(_gold.Method)) != 2) return code;
        var query = generator.DeclareLocal(typeof(Query));
        for (int i = code.Count - 1; i >= first; --i)
        {
            if (i != first && !code[i].Calls(_gold.Method)) continue;
            Call(code[i], i == first ? nameof(QueryHighlight) : nameof(ReadGold));
            code.Insert(i, new CodeInstruction(i == first ? OpCodes.Ldloca : OpCodes.Ldloc, query).MoveLabelsFrom(code[i]));
        }
        return code;
    }

    private static bool QueryHighlight(CardModel model, out Query query)
    {
        bool result = model.CanPlay();
        query = new(model, result, default, null);
        return result;
    }

    private static bool ReadGold(NHandCardHolder holder, Query query)
    {
        var outer = _glow;
        try { _glow = query; return _gold(holder); }
        finally { _glow = outer; }
    }

    private static IEnumerable<CodeInstruction> GoldQuery(IEnumerable<CodeInstruction> instructions)
    {
        if (!_installing) return instructions;
        var code = instructions.ToList();
        int check = code.FindIndex(i => i.Calls(Playable));
        if (check >= 0 && check == code.FindLastIndex(i => i.Calls(Playable))) Call(code[check], nameof(QueryGold));
        return code;
    }

    // The original getter still runs, including the selection override and
    // version-specific turn/phase and enchantment rules. Flash has no scope.
    private static bool QueryGold(CardModel model) =>
        ReferenceEquals(_glow.Model, model) && Unpatched(Playable) && Unpatched(Check) ? _glow.Result : model.CanPlay();

    private static IEnumerable<CodeInstruction> Visuals(IEnumerable<CodeInstruction> instructions)
    {
        if (!_installing) return instructions;
        var code = instructions.ToList();
        if (_shareCosts)
        {
            int i = code.FindIndex(c => c.Calls(_energy.Method));
            int j = i + 1;
            while (j < code.Count && code[j].opcode == OpCodes.Nop) ++j;
            if (i >= 2 && j + 2 < code.Count && code[i - 2].IsLdarg(0) && code[i - 1].IsLdarg(1) &&
                code[j].IsLdarg(0) && code[j + 1].IsLdarg(1) && code[j + 2].Calls(_stars.Method) &&
                code.Skip(i + 1).Take(j + 2 - i).All(c => c.labels.Count == 0 && c.blocks.Count == 0))
            {
                Call(code[i], nameof(PaintCosts));
                code.RemoveRange(i + 1, j + 2 - i);
            }
        }

        var direction = Method(typeof(RichTextLabel), "set_TextDirection", typeof(void), typeof(Control.TextDirection));
        if (Unpatched(direction))
            foreach (var instruction in code)
                if (instruction.Calls(direction)) Call(instruction, nameof(SetDirection));

        // Always regenerate the target-dependent preview and description. Avoid
        // building a second, wrapped copy if the actual label already matches.
        var setter = Method(typeof(MegaRichTextLabel), "SetTextAutoSize", typeof(void), typeof(string));
        var concat = typeof(string).GetMethod(nameof(string.Concat), [typeof(string), typeof(string), typeof(string)]);
        if (Unpatched(setter))
        {
            for (int i = 1; i < code.Count; ++i)
            {
                if (!code[i].Calls(setter) || !code[i - 1].Calls(concat) || code[i].labels.Count != 0) continue;
                Call(code[i], nameof(SetDescription));
                code[i - 1].opcode = OpCodes.Nop;
                code[i - 1].operand = null;
            }
        }
        return code;
    }

    private static void SetDirection(RichTextLabel label, Control.TextDirection direction)
    {
        if (label.TextDirection != direction) label.TextDirection = direction;
    }

    private static void SetDescription(MegaRichTextLabel label, string start, string text, string end)
    {
        if (!Matches(label.Text, start, text, end)) label.SetTextAutoSize(string.Concat(start, text, end));
    }

    internal static bool Matches(string current, string start, string text, string end)
    {
        var value = current.AsSpan();
        return value.Length == start.Length + text.AsSpan().Length + end.Length && value.StartsWith(start.AsSpan()) &&
            value.EndsWith(end.AsSpan()) && value.Slice(start.Length, text.AsSpan().Length).SequenceEqual(text.AsSpan());
    }

    // Newer versions re-apply every portrait layer on each UpdateVisuals.
    // Keep all model lookups and blur updates; a zoomed or pooled card can have
    // a different actual texture even if the model did not change.
    private static IEnumerable<CodeInstruction> Portrait(IEnumerable<CodeInstruction> instructions)
    {
        if (!_installing) return instructions;
        var texture = Method(typeof(TextureRect), "set_Texture", typeof(void), typeof(Texture2D));
        var material = Method(typeof(CanvasItem), "set_Material", typeof(void), typeof(Material));
        if (!Unpatched(texture) || !Unpatched(material)) return instructions;
        var code = instructions.ToList();
        foreach (var instruction in code)
        {
            if (instruction.Calls(texture)) Call(instruction, nameof(SetTexture));
            else if (instruction.Calls(material)) Call(instruction, nameof(SetMaterial));
        }
        return code;
    }

    private static void SetTexture(TextureRect rect, Texture2D texture)
    {
        if (!ReferenceEquals(rect.Texture, texture)) rect.Texture = texture;
    }

    private static void SetMaterial(CanvasItem item, Material material)
    {
        if (!ReferenceEquals(item.Material, material)) item.Material = material;
    }

    private static IEnumerable<CodeInstruction> Colors(IEnumerable<CodeInstruction> instructions)
    {
        if (!_installing) return instructions;
        var setter = Method(typeof(Control), nameof(Control.AddThemeColorOverride), typeof(void), typeof(StringName), typeof(Color));
        if (setter == null) return instructions;
        var code = instructions.ToList();
        foreach (var instruction in code)
            if (instruction.Calls(setter)) Call(instruction, nameof(SetColor));
        return code;
    }

    private static void SetColor(Control control, StringName name, Color color)
    {
        // An inherited theme color is not a local override. Inspect live values,
        // not last frame's writes: the card can be pooled or externally restyled.
        if (!control.HasThemeColorOverride(name) || control.GetThemeColor(name) != color)
            control.AddThemeColorOverride(name, color);
    }

    // Plain labels marshal the same native string for each probe, including
    // every iteration of the font search. Do not carry it across resizes.
    private static IEnumerable<CodeInstruction> LabelLayout(IEnumerable<CodeInstruction> instructions, ILGenerator generator)
    {
        if (!_installing) return instructions;
        var getter = Method(typeof(Label), "get_Text", typeof(string));
        if (!Unpatched(getter)) return instructions;
        var code = instructions.ToList();
        if (code.Count(i => i.Calls(getter)) != 4) return code;
        var text = generator.DeclareLocal(typeof(string));
        for (int i = code.Count - 1; i >= 0; --i)
        {
            if (!code[i].Calls(getter)) continue;
            Call(code[i], nameof(LabelText));
            code.Insert(i, new CodeInstruction(OpCodes.Ldloca, text).MoveLabelsFrom(code[i]));
        }
        return code;
    }

    private static string LabelText(Label label, ref string text) => text ??= label.Text;

    // Keep the game's font search and overflow decisions. Its max/last/last+1
    // probes are often measured again by the binary search over the same parsed
    // BBCode. Only remember exact probes in this invocation, never font resources.
    internal struct FontProbes
    {
        private int _count;
        private (int Size, bool Result) _max, _last, _next;

        internal bool TryGet(int size, out bool result)
        {
            if (_count > 0 && _max.Size == size) result = _max.Result;
            else if (_count > 1 && _last.Size == size) result = _last.Result;
            else if (_count > 2 && _next.Size == size) result = _next.Result;
            else { result = false; return false; }
            return true;
        }

        internal void Remember(int size, bool result)
        {
            if (_count == 0) _max = (size, result);
            else if (_count == 1) _last = (size, result);
            else if (_count == 2) _next = (size, result);
            else return;
            ++_count;
        }
    }

    private static IEnumerable<CodeInstruction> FontLayout(IEnumerable<CodeInstruction> instructions, ILGenerator generator)
    {
        if (!_installing) return instructions;
        var measure = typeof(MegaLabelHelper).GetMethod(nameof(MegaLabelHelper.IsTooBig), [typeof(TextParagraph),
            typeof(List<BbcodeObject>), typeof(Font), typeof(int), typeof(float), typeof(Vector2), typeof(bool), typeof(bool)]);
        if (!Unpatched(measure) || measure.ReturnType != typeof(bool) || !measure.IsStatic) return instructions;
        var code = instructions.ToList();
        if (code.Count(i => i.Calls(measure)) != 4 || code.Count(i => i.operand is MethodInfo { Name: "ParseBbcode" }) != 1)
            return code;
        var cache = generator.DeclareLocal(typeof(FontProbes));
        for (int i = code.Count - 1; i >= 0; --i)
        {
            if (!code[i].Calls(measure)) continue;
            Call(code[i], nameof(Measure));
            code.Insert(i, new CodeInstruction(OpCodes.Ldloca, cache).MoveLabelsFrom(code[i]));
        }
        return code;
    }

    private static bool Measure(TextParagraph paragraph, List<BbcodeObject> text, Font font, int size,
        float spacing, Vector2 bounds, bool horizontal, bool vertical, ref FontProbes cache)
    {
        if (cache.TryGet(size, out bool result)) return result;
        result = MegaLabelHelper.IsTooBig(paragraph, text, font, size, spacing, bounds, horizontal, vertical);
        cache.Remember(size, result);
        return result;
    }

    // RefreshLayout obtains a count once, but otherwise builds two lists and a
    // Godot child array for virtually every index/neighbor access. Keep exactly
    // one local snapshot per call. Nested layouts and the mobile postfix each
    // see their own current tree; never cache the public getter itself.
    private static IEnumerable<CodeInstruction> HandLayout(IEnumerable<CodeInstruction> instructions, ILGenerator generator)
    {
        if (!_installing) return instructions;
        var getter = Method(typeof(NPlayerHand), "get_ActiveHolders", typeof(IReadOnlyList<NHandCardHolder>));
        if (!Unpatched(getter)) return instructions;
        var code = instructions.ToList();
        int first = code.FindIndex(i => i.Calls(getter));
        if (first < 1 || code.Count(i => i.Calls(getter)) != 8 || !code[first - 1].IsLdarg(0) ||
            code.Take(first - 1).Any(i => i.opcode != OpCodes.Nop)) return code;
        for (int i = first + 1; i < code.Count; ++i)
            if (code[i].Calls(getter) && (!code[i - 1].IsLdarg(0) || code[i].labels.Count != 0)) return code;
        var holders = generator.DeclareLocal(getter.ReturnType);
        for (int i = first + 1; i < code.Count; ++i)
        {
            if (!code[i].Calls(getter)) continue;
            code[i - 1].opcode = OpCodes.Ldloc;
            code[i - 1].operand = holders;
            code[i].opcode = OpCodes.Nop;
            code[i].operand = null;
        }
        code.InsertRange(first + 1, [new(OpCodes.Dup), new(OpCodes.Stloc, holders)]);
        return code;
    }

    // Only literal paths passed straight to GetNode on the scene thread.
    // The lookups and signal connections still run against every new subtree.
    private static readonly Dictionary<string, NodePath> Paths = new(StringComparer.Ordinal);

    private static NodePath ReadyPath(string path)
    {
        if (!Paths.TryGetValue(path, out var value)) Paths.Add(path, value = new NodePath(path));
        return value;
    }

    private static IEnumerable<CodeInstruction> ReadyPaths(IEnumerable<CodeInstruction> instructions)
    {
        if (!_installing) return instructions;
        var code = instructions.ToList();
        for (int i = 1; i + 1 < code.Count; ++i)
        {
            if (code[i - 1].opcode != OpCodes.Ldstr || code[i].labels.Count != 0 ||
                code[i].operand is not MethodInfo { Name: "op_Implicit", IsStatic: true } convert ||
                convert.DeclaringType != typeof(NodePath) || convert.ReturnType != typeof(NodePath) ||
                convert.GetParameters() is not [var source] || source.ParameterType != typeof(string) ||
                code[i + 1].operand is not MethodInfo { Name: "GetNode" } get || get.DeclaringType != typeof(Node)) continue;
            Call(code[i], nameof(ReadyPath));
        }
        return code;
    }

    // _EnterTree -> SubscribeToModel and _ExitTree -> UnsubscribeFromModel
    // bind the same two instance delegates on every reparent. The weak key
    // owns only delegates to itself; no model, CTS, or scene is kept alive.
    private sealed class CardHandlers
    {
        internal readonly Action Affliction, Enchantment;
        internal CardHandlers(NCard card)
        {
            Affliction = AfflictionMethod.CreateDelegate<Action>(card);
            Enchantment = EnchantmentMethod.CreateDelegate<Action>(card);
        }
    }

    private static readonly ConditionalWeakTable<NCard, CardHandlers> Handlers = new();
    private static readonly MethodInfo AfflictionMethod = Method(Card, "OnAfflictionChanged", typeof(void));
    private static readonly MethodInfo EnchantmentMethod = Method(Card, "OnEnchantmentChanged", typeof(void));
    private static CardHandlers GetHandlers(NCard card) => Handlers.GetValue(card, static node => new CardHandlers(node));

    private static IEnumerable<CodeInstruction> CardEvents(IEnumerable<CodeInstruction> instructions)
    {
        if (!_installing || !Unpatched(AfflictionMethod) || !Unpatched(EnchantmentMethod)) return instructions;
        var code = instructions.ToList();
        for (int i = 1; i + 1 < code.Count; ++i)
        {
            if (!ActionBinding(code, i)) continue;
            string field = Equals(code[i].operand, AfflictionMethod) ? nameof(CardHandlers.Affliction) :
                Equals(code[i].operand, EnchantmentMethod) ? nameof(CardHandlers.Enchantment) : null;
            if (field == null) continue;
            Call(code[i], nameof(GetHandlers));
            code[i + 1].opcode = OpCodes.Ldfld;
            code[i + 1].operand = AccessTools.DeclaredField(typeof(CardHandlers), field);
        }
        return code;
    }

    private static bool ActionBinding(List<CodeInstruction> code, int i) =>
        code[i - 1].IsLdarg(0) && code[i].opcode == OpCodes.Ldftn && code[i + 1].opcode == OpCodes.Newobj &&
        code[i + 1].operand is ConstructorInfo ctor && ctor.DeclaringType == typeof(Action);

    private static IEnumerable<CodeInstruction> HolderEvents(IEnumerable<CodeInstruction> instructions, ILGenerator generator)
    {
        if (!_installing) return instructions;
        var flash = Method(Holder, "Flash", typeof(void));
        if (!Unpatched(flash)) return instructions;
        var code = instructions.ToList();
        int first = code.FindIndex(i => i.opcode == OpCodes.Ldftn && Equals(i.operand, flash));
        if (first < 1 || first + 1 >= code.Count || !ActionBinding(code, first)) return code;
        var action = generator.DeclareLocal(typeof(Action));
        for (int i = first + 2; i + 1 < code.Count; ++i)
        {
            if (code[i].labels.Count > 0 || code[i].opcode.FlowControl is FlowControl.Branch or FlowControl.Cond_Branch) break;
            if (!ActionBinding(code, i) || !Equals(code[i].operand, flash)) continue;
            code[i - 1].opcode = OpCodes.Ldloc;
            code[i - 1].operand = action;
            code.RemoveRange(i, 2);
        }
        code.InsertRange(first + 2, [new(OpCodes.Dup), new(OpCodes.Stloc, action)]);
        return code;
    }
}
