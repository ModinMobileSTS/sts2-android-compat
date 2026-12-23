#if STS2_TARGET_1110 || STS2_TARGET_1130
using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using System.Threading.Tasks;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.addons.mega_text;
using MegaCrit.Sts2.Core.Assets;
using MegaCrit.Sts2.Core.Entities.Cards;
using MegaCrit.Sts2.Core.Localization;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Nodes.Cards;
using MegaCrit.Sts2.Core.Nodes.Pooling;
using MegaCrit.Sts2.Core.Nodes.Rewards;
using MegaCrit.Sts2.Core.Nodes.Screens;
using MegaCrit.Sts2.Core.Nodes.Screens.CardSelection;
using MegaCrit.Sts2.Core.Nodes.Screens.Overlays;
using MegaCrit.Sts2.Core.Rewards;
using MegaCrit.Sts2.Core.Runs;

namespace STS2Mobile.Patches;

// No speculative Create: NCard.Model marks cards as seen, and even an empty
// NGridCardHolder assumes a model and a live CardNode in Ready/ExitTree.
internal static class RewardDisplayWarmup
{
    private const string CardScene = "res://scenes/cards/card.tscn";
    private const int RewardLimit = 6;
    private static readonly FieldInfo Pools = AccessTools.DeclaredField(typeof(NodePool), "_pools");
    private static readonly FieldInfo Source = AccessTools.DeclaredField(typeof(NodePool<NCard>), "_scenePath");
    private static readonly FieldInfo Free = AccessTools.DeclaredField(typeof(NodePool<NCard>), "_freeObjects");
    private static readonly FieldInfo Buttons = AccessTools.DeclaredField(typeof(NRewardsScreen), "_rewardButtons");
    private static readonly FieldInfo Options = AccessTools.DeclaredField(typeof(CardReward), "_cards");
    private static readonly FieldInfo Title = AccessTools.DeclaredField(typeof(NCard), "_titleLabel");
    private static readonly FieldInfo Description = AccessTools.DeclaredField(typeof(NCard), "_descriptionLabel");
    private static int _generation, _nodeCount;
    private static List<(NodePath Path, Type Type)> _lookups;
    private static bool _installed, _attach, _atlas, _glyphs;

    internal static void Install(Harmony harmony)
    {
        int series = PerformanceGameBuild.Series(typeof(NCard).Assembly);
        if (_installed || series < 111) return;
        _installed = true;
        _nodeCount = series == 111 ? 33 : 32;
        bool canAttach = true;
        _atlas = _glyphs = true;
        foreach (var method in Harmony.GetAllPatchedMethods())
        {
            if (method.DeclaringType is not { } t) continue;
            bool lifecycle = t == typeof(NodePool) || t.IsGenericType && t.GetGenericTypeDefinition() == typeof(NodePool<>) ||
                t == typeof(NCard) || t == typeof(NCardHighlight) || t == typeof(Node) || t == typeof(SceneTree) ||
                t == typeof(MegaLabelHelper);
            bool fonts = t == typeof(LocManager) || t == typeof(LocTable) || t == typeof(Font) || t == typeof(Control) ||
                t == typeof(MegaLabel) || t == typeof(MegaRichTextLabel) || t == typeof(FontFile) || t == typeof(FontVariation);
            if ((!lifecycle && !fonts && t != typeof(AtlasManager)) || CardSelectionPolicy.Clean(method, harmony)) continue;
            if (lifecycle || fonts) canAttach = false;
            if (fonts) _glyphs = false;
            if (t == typeof(AtlasManager)) _atlas = false;
        }
        _attach = canAttach && CaptureLookups();

        var list = typeof(NRewardsScreen);
        var shown = AccessTools.DeclaredMethod(list, "AfterOverlayShown", Type.EmptyTypes);
        var hidden = AccessTools.DeclaredMethod(list, "AfterOverlayHidden", Type.EmptyTypes);
        bool Clean(MethodBase m) => CardSelectionPolicy.Clean(m, harmony);
        if (!Clean(shown) || !Clean(hidden) || !Clean(AccessTools.DeclaredMethod(list, "_Ready", Type.EmptyTypes)) ||
            !Clean(AccessTools.DeclaredMethod(typeof(NCardRewardSelectionScreen), "RefreshOptions")) ||
            !Clean(AccessTools.DeclaredMethod(typeof(NCardRewardSelectionScreen), "ShowScreen")) ||
            !Clean(AccessTools.DeclaredMethod(typeof(NOverlayStack), "Peek", Type.EmptyTypes)) ||
            !Clean(AccessTools.DeclaredPropertyGetter(typeof(NRewardButton), "Reward")) ||
            !Clean(AccessTools.DeclaredPropertyGetter(typeof(CardCreationResult), "Card")) ||
            !Clean(AccessTools.DeclaredPropertyGetter(typeof(AbstractModel), "Id")) ||
            !Clean(AccessTools.DeclaredPropertyGetter(typeof(ModelId), "Entry")) ||
            Buttons?.FieldType != typeof(List<Control>) || Options?.FieldType != typeof(List<CardCreationResult>)) return;
        harmony.Patch(hidden, postfix: new HarmonyMethod(typeof(RewardDisplayWarmup), nameof(Stop)));
        RunManager.Instance.RoomExited += Stop;
        harmony.Patch(shown, postfix: new HarmonyMethod(typeof(RewardDisplayWarmup), nameof(Shown)));
    }

    private static void Stop() => ++_generation;

    private static void Shown(NRewardsScreen __instance)
    {
        if (__instance.GetType() == typeof(NRewardsScreen) && CardSelectionPolicy.Solo() &&
            __instance.SceneFilePath == "res://scenes/screens/rewards_screen.tscn")
            _ = PrepareRewardsAsync(new(__instance), ++_generation);
    }

    // Push hides the list before adding the new overlay, so a fast tap cancels
    // even the very first step. Never keep a model or leased node across a draw.
    private static async Task PrepareRewardsAsync(WeakReference<NRewardsScreen> screen, int generation)
    {
        try
        {
            int index = 0;
            bool labels = false;
            while (index < RewardLimit)
            {
                await RunEntryCollection.WaitForDraw();
                if (generation != _generation || !CardSelectionPolicy.Solo()) break;
                ulong deadline = Time.GetTicksUsec() + 1500;
                do
                {
                    if (!PrepareOption(screen, index, labels) || generation != _generation) return;
                    if (labels) ++index;
                    labels = !labels;
                } while (index < RewardLimit && Time.GetTicksUsec() < deadline);
            }
        }
        catch (Exception error) { PatchHelper.Log($"Reward display preparation skipped: {error.Message}"); }
    }

    private static bool PrepareOption(WeakReference<NRewardsScreen> screen, int index, bool labels)
    {
        using var trace = FrameTrace.Measure("cards.prepare", labels ? "reward.text" : "reward.display");
        if (!screen.TryGetTarget(out var list) || !GodotObject.IsInstanceValid(list) || list.IsQueuedForDeletion() ||
            !list.IsVisibleInTree() || !ReferenceEquals(NOverlayStack.Instance?.Peek(), list) ||
            Buttons.GetValue(list) is not List<Control> buttons) return false;
        foreach (var button in buttons)
        {
            if (button?.GetType() != typeof(NRewardButton) || !GodotObject.IsInstanceValid(button) ||
                ((NRewardButton)button).Reward is not CardReward reward || reward.GetType() != typeof(CardReward) ||
                Options.GetValue(reward) is not List<CardCreationResult> options) continue;
            // An empty list is not an invitation to Populate. Prepare only a
            // normal row's worth of blank displays and the shared atlas sprites.
            int count = options.Count == 0 ? 3 : options.Count;
            if (index >= count) continue;
            var model = ExistingOption(options, index);
            if (options.Count != 0 && model == null) continue;
            if (!labels)
            {
                if (_atlas && index == 0) CommonSprites();
                if (_attach) PrepareBlank(FreeCards(), index);
                return true;
            }
            if (model?.Id is { } id && id.GetType() == typeof(ModelId) && id.Entry is { Length: > 0 and <= 80 } key)
            {
                if (_atlas) Portrait(key);
                if (_glyphs && FreeCards() is { Count: > 0 } cards) Glyphs(cards[^1], key);
            }
            return index + 1 < count;
        }
        return false;
    }

    internal static CardModel ExistingOption(List<CardCreationResult> options, int index)
    {
        if ((uint)index >= (uint)options.Count || options[index]?.GetType() != typeof(CardCreationResult)) return null;
        var card = options[index].Card;
        return CardSelectionPolicy.Stock(card) ? card : null;
    }

    internal static async Task PrepareDeckAsync(ulong deadline, Func<bool> active)
    {
        if (!_attach || !CardSelectionPolicy.Solo()) return;
        try
        {
            ulong slice = Time.GetTicksUsec();
            for (int i = 0; i < 10; ++i)
            {
                if (Time.GetTicksUsec() >= deadline || !active() || !CardSelectionPolicy.Solo()) break;
                var cards = FreeCards();
                if (cards == null || i >= cards.Count) break;
                if (cards[^(i + 1)].IsNodeReady()) continue;
                using (FrameTrace.Measure("cards.prepare", "deck"))
                    if (!PrepareBlank(cards, i)) break;
                ulong now = Time.GetTicksUsec();
                if (i < 9 && now < deadline && now - slice >= 1500)
                {
                    await RunEntryCollection.WaitForDraw();
                    slice = Time.GetTicksUsec();
                }
            }
        }
        catch (OperationCanceledException) { throw; }
        catch (Exception error) { PatchHelper.Log($"Deck display preparation skipped: {error.Message}"); }
    }

    private static List<NCard> FreeCards() => Pools?.GetValue(null) is IDictionary pools &&
        pools[typeof(NCard)] is NodePool<NCard> pool && pool.GetType() == typeof(NodePool<NCard>) &&
        Source?.GetValue(pool) is CardScene ? Free?.GetValue(pool) as List<NCard> : null;

    // Remove just the virgin slot for the duration of synchronous tree signals.
    // A nested real Get must never see a parented node. This isn't a rental:
    // there's no entry in _usedObjects, no model, and no Free/OnFreedToPool
    // (which is unsafe before Ready). Restore the LIFO order even on failure.
    internal readonly ref struct FreeSlot
    {
        private readonly List<NCard> _cards;
        private readonly int _index;
        private readonly NCard _card;

        internal FreeSlot(List<NCard> cards, int index)
        {
            _cards = cards;
            _index = index;
            _card = cards[index];
            cards.RemoveAt(index);
        }

        public void Dispose() => _cards.Insert(Math.Min(_index, _cards.Count), _card);
    }

    private static bool PrepareBlank(List<NCard> cards, int offset)
    {
        if (cards == null || offset >= cards.Count) return false;
        int index = cards.Count - 1 - offset;
        var card = cards[index];
        if (card?.GetType() != typeof(NCard) || !GodotObject.IsInstanceValid(card) || card.IsNodeReady() ||
            card.Model != null || card.Body != null || !Detached(card)) return false;
        int nodes = 0;
        if (!StockTree(card, ref nodes) || nodes != _nodeCount) return false;
        foreach (var (path, type) in _lookups)
            if (!type.IsInstanceOfType(card.GetNodeOrNull(path))) return false;
        var game = NGame.Instance;
        if (!GodotObject.IsInstanceValid(game) || !game.IsInsideTree() || game.IsQueuedForDeletion()) return false;
        var tree = game.GetTree();
        if (!KnownObservers(tree, SceneTree.SignalName.NodeAdded) || !KnownObservers(tree, SceneTree.SignalName.NodeRemoved) ||
            !KnownObservers(tree, SceneTree.SignalName.TreeChanged) || !KnownObservers(card, Node.SignalName.Ready) ||
            !KnownObservers(card, Node.SignalName.TreeEntered) || !KnownObservers(card, Node.SignalName.TreeExiting) ||
            !KnownObservers(card, Node.SignalName.TreeExited)) return false;

        using var slot = new FreeSlot(cards, index);
        var host = new Control { Visible = false, ProcessMode = Node.ProcessModeEnum.Disabled, MouseFilter = Control.MouseFilterEnum.Ignore };
        try
        {
            game.AddChild(host, false, Node.InternalMode.Back);
            // EnterTree/Ready see a null model: only initialize controls, fonts
            // and effects. The next original Get resets this like any ready card.
            host.AddChild(card);
            return card.IsNodeReady();
        }
        finally
        {
            if (card.GetParent() == host) host.RemoveChild(card);
            host.Free();
        }
    }

    private static bool Detached(NCard card) => GodotObject.IsInstanceValid(card) && card.GetType() == typeof(NCard) &&
        card.SceneFilePath == CardScene && !card.IsQueuedForDeletion() && card.GetParent() == null;

    private static bool KnownObservers(GodotObject source, StringName signal)
    {
        var connections = source.GetSignalConnectionList(signal);
        using var storage = (Godot.Collections.Array)connections;
        foreach (var connection in connections)
        {
            using var value = connection["callable"];
            var callback = value.AsCallable();
            if (callback.Delegate is not { } handler) return false;
            foreach (var observer in Delegate.EnumerateInvocationList(handler))
                if (observer.Method.DeclaringType?.Assembly != typeof(RewardDisplayWarmup).Assembly) return false;
        }
        return true;
    }

    // A PCK may replace the scene at the stock path. Validate all Ready lookups
    // against the actual instance before spending its one-shot Ready; don't
    // duplicate the game's path list or tolerate a nonliteral lookup.
    private static bool CaptureLookups()
    {
        var ready = AccessTools.DeclaredMethod(typeof(NCard), "_Ready", Type.EmptyTypes);
        if (ready == null) return false;
        var code = PatchProcessor.GetOriginalInstructions(ready);
        var paths = new List<(NodePath, Type)>(_nodeCount - 3);
        for (int i = 2; i < code.Count; ++i)
        {
            if (code[i].operand is not MethodInfo { Name: "GetNode" } get || get.DeclaringType != typeof(Node)) continue;
            if (code[i - 2].opcode != OpCodes.Ldstr || code[i - 1].operand is not MethodInfo { Name: "op_Implicit" } convert ||
                convert.ReturnType != typeof(NodePath)) return false;
            paths.Add((new NodePath((string)code[i - 2].operand), get.ReturnType));
        }
        // Only the root, Shadow and the decorative Fire aren't looked up.
        if (paths.Count != _nodeCount - 3) return false;
        _lookups = paths;
        return true;
    }

    private static bool StockTree(Node node, ref int count)
    {
        if (++count > _nodeCount || count > 1 && node is NCard) return false;
        var type = node.GetType();
        if (type == typeof(MegaRichTextLabel))
        {
            // Do not parse modded BBCode (especially embedded resources) early.
            var text = ((RichTextLabel)node).Text.AsSpan();
            if (!text.StartsWith("[center]") || !text.EndsWith("[/center]") || text.Length < 17 ||
                text[8..^9].Contains('[')) return false;
        }
        else if (type != typeof(NCard) && type != typeof(MegaLabel) && type != typeof(NCardHighlight))
        {
            if (type != typeof(Control) && type != typeof(TextureRect) && type != typeof(CanvasGroup) &&
                type != typeof(NinePatchRect) && type != typeof(AnimatedSprite2D) && type != typeof(GpuParticles2D)) return false;
            using var script = node.GetScript();
            if (script.VariantType != Variant.Type.Nil) return false;
        }
        int children = node.GetChildCount();
        for (int i = 0; i < children; ++i)
            if (!StockTree(node.GetChild(i), ref count)) return false;
        return true;
    }

    // GetSprite only consults already loaded atlas pages. No ResourceLoader,
    // mod-supplied path, CardModel.Pool resolution, or extra texture owner.
    private static readonly string[] PoolsWithRewards = ["ironclad", "silent", "defect", "regent", "necrobinder", "colorless"];
    private static void Portrait(string key)
    {
        foreach (char c in key) if (!char.IsAsciiLetterOrDigit(c) && c != '_') return;
        var slug = key.ToLowerInvariant();
        foreach (string pool in PoolsWithRewards)
            if (AtlasManager.GetSprite("card_atlas", pool + "/" + slug) != null) break;
    }

    private static void CommonSprites()
    {
        AtlasManager.GetSprite("ui_atlas", "card/card_banner");
        AtlasManager.GetSprite("ui_atlas", "card/card_frame_attack_s");
        AtlasManager.GetSprite("ui_atlas", "card/card_frame_skill_s");
        AtlasManager.GetSprite("ui_atlas", "card/card_frame_power_s");
        AtlasManager.GetSprite("ui_atlas", "card/card_portrait_border_attack_s");
        AtlasManager.GetSprite("ui_atlas", "card/card_portrait_border_skill_s");
        AtlasManager.GetSprite("ui_atlas", "card/card_portrait_border_power_s");
    }

    // Warm the localized glyphs on the same font resources as a real pooled
    // display. A private, unparented canvas item never submits visible UI.
    // Raw localization is literal text here: no SmartFormat, BBCode, dynamic
    // variables or model getters, and nothing is cached as the actual title.
    private static void Glyphs(NCard template, string key)
    {
        if (!Detached(template) || !template.IsNodeReady() || Title?.GetValue(template) is not MegaLabel title ||
            title.GetType() != typeof(MegaLabel) || Description?.GetValue(template) is not MegaRichTextLabel description ||
            description.GetType() != typeof(MegaRichTextLabel)) return;
        var table = LocManager.Instance?.GetTable("cards");
        if (table?.GetType() != typeof(LocTable)) return;
        var canvas = RenderingServer.CanvasItemCreate();
        try
        {
            Draw(title, ThemeConstants.Label.Font, title.MaxFontSize, key + ".title", title.GetThemeConstant("outline_size"));
            Draw(description, ThemeConstants.RichTextLabel.NormalFont, description.MaxFontSize, key + ".description", 0);
        }
        finally { RenderingServer.FreeRid(canvas); }

        void Draw(Control label, StringName name, int size, string entry, int outline)
        {
            if (size is < 1 or > 64 || !table.HasEntry(entry)) return;
            string text = table.GetRawText(entry);
            if (text is not { Length: > 0 and <= 160 }) return;
            var font = label.GetThemeFont(name);
            if (font is not (FontFile or FontVariation)) return;
            using var script = font.GetScript();
            if (script.VariantType != Variant.Type.Nil) return;
            font.DrawString(canvas, Vector2.Zero, text, HorizontalAlignment.Left, -1, size);
            if (outline is > 0 and <= 16)
                font.DrawStringOutline(canvas, Vector2.Zero, text, HorizontalAlignment.Left, -1, size, outline);
        }
    }
}
#endif
