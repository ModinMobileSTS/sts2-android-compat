using HarmonyLib;
#if STS2_TARGET_1130 || STS2_TARGET_1110
using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Threading.Tasks;
using Godot;
using MegaCrit.Sts2.Core.Assets;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Encounters;
using MegaCrit.Sts2.Core.Nodes.Combat;
using MegaCrit.Sts2.Core.Nodes.GodotExtensions;
using MegaCrit.Sts2.Core.Nodes.Screens.Bestiary;
using MegaCrit.Sts2.Core.Nodes.Screens.ScreenContext;
#endif

namespace STS2Mobile.Patches;

internal static class BestiaryPatches
{
    internal static void Install(Harmony harmony)
    {
#if STS2_TARGET_1130 || STS2_TARGET_1110
        if (_ready || PerformanceGameBuild.Series(typeof(NBestiary).Assembly) < 111) return;
        try
        {
            var type = typeof(NBestiary);
            var build = AccessTools.DeclaredMethod(type, "CreateEntries", Type.EmptyTypes);
            var act = AccessTools.DeclaredMethod(type, "AddAct", [typeof(ActModel)]);
            var events = AccessTools.DeclaredMethod(type, "AddEvents", Type.EmptyTypes);
            var add = AccessTools.DeclaredMethod(type, "AddEntries", [typeof(List<BestiaryEntry>)]);
            var select = AccessTools.DeclaredMethod(type, "SelectMonster", [typeof(NBestiaryEntry)]);
            var disable = AccessTools.DeclaredMethod(type, "DisableMoveButtonHotkeys", Type.EmptyTypes);
            var close = AccessTools.DeclaredMethod(type, "OnSubmenuClosed", Type.EmptyTypes);
            var stats = AccessTools.DeclaredMethod(type, "DisplayCharacterData", Type.EmptyTypes);
            var focus = AccessTools.DeclaredPropertyGetter(type, "InitialFocusedControl");
            var arrow = AccessTools.DeclaredMethod(type, "InitializeSelectorArrow", [typeof(NBestiaryEntry)]);
            var path = AccessTools.DeclaredPropertyGetter(typeof(MonsterModel), "VisualsPath");
            _owner = harmony.Id;
            _dependencies = [build, act, events, add, select, disable, close, stats, focus, arrow, path,
                AccessTools.DeclaredMethod(type, "OnSubmenuOpened"), AccessTools.DeclaredMethod(type, "OnMonsterClicked"),
                AccessTools.DeclaredMethod(type, "RefreshStatisticsText"), AccessTools.DeclaredMethod(type, "CreateBestiaryMoveButton"),
                AccessTools.DeclaredMethod(typeof(NCreature), "Create"), AccessTools.DeclaredMethod(typeof(BestiaryEntry), "CanReuseLayout"),
                AccessTools.DeclaredMethod(typeof(NBestiaryEntry), "Create"), AccessTools.DeclaredMethod(typeof(NBestiaryEntry), "_Ready"),
                AccessTools.DeclaredMethod(typeof(BestiaryEntry), "IsDiscovered"), AccessTools.DeclaredMethod(typeof(BestiaryEntry), "CreateLayoutNode"),
                AccessTools.DeclaredMethod(typeof(NBestiaryLayoutDefault), "Setup"), AccessTools.DeclaredMethod(typeof(NBestiaryLayoutKaiserCrab), "Setup"),
                AccessTools.DeclaredMethod(typeof(NBestiaryLayoutDecimillipede), "Setup"), AccessTools.DeclaredMethod(typeof(MonsterModel), "CreateVisuals")];
            if (Modified() || build.ReturnType != typeof(void) || close.ReturnType != typeof(void) ||
                stats.ReturnType != typeof(void) || focus.ReturnType != typeof(Control) ||
                AccessTools.DeclaredField(type, "_discoveredEncounterIds")?.FieldType != typeof(HashSet<ModelId>) ||
                AccessTools.DeclaredField(type, "_arrowOffset")?.GetValue(null) is not Vector2 offset) return;

            _arrowOffset = offset;
            _list = AccessTools.FieldRefAccess<NBestiary, VBoxContainer>("_bestiaryList");
            _sidebar = AccessTools.FieldRefAccess<NBestiary, NScrollableContainer>("_sidebar");
            _selected = AccessTools.FieldRefAccess<NBestiary, NBestiaryEntry>("_selectedEntry");
            _layout = AccessTools.FieldRefAccess<NBestiary, NBestiaryLayout>("_currentLayout");
            _moves = AccessTools.FieldRefAccess<NBestiary, Control>("_moveList");
            _statsMode = AccessTools.FieldRefAccess<NBestiary, bool>("_isStatsMode");
            _arrow = AccessTools.FieldRefAccess<NBestiary, Control>("_selectionArrow");
            _arrowTween = AccessTools.FieldRefAccess<NBestiary, Tween>("_arrowTween");
            _failed = AccessTools.FieldRefAccess<AssetCache, HashSet<string>>("_failedAssets");
            _visualsPath = path.CreateDelegate<Func<MonsterModel, string>>();
            _initializeArrow = arrow.CreateDelegate<Func<NBestiary, NBestiaryEntry, Task>>();
            _disableMoves = disable.CreateDelegate<Action<NBestiary>>();
            _act = act.CreateDelegate<Action<NBestiary, ActModel>>();
            _events = events.CreateDelegate<Action<NBestiary>>();

            harmony.Patch(add, transpiler: Hook(nameof(SplitGroup)));
            harmony.Patch(select, transpiler: Hook(nameof(SplitSelection)));
            _add = add.CreateDelegate<Action<NBestiary, List<BestiaryEntry>>>();
            _select = select.CreateDelegate<Action<NBestiary, NBestiaryEntry>>();
            harmony.Patch(close, postfix: Hook(nameof(Closed)));
            harmony.Patch(focus, prefix: Hook(nameof(InitialFocus)));
            harmony.Patch(stats, prefix: Hook(nameof(HasSelection)));
            harmony.Patch(build, transpiler: Hook(nameof(SplitList)));
            _ready = true;
        }
        catch (Exception error)
        {
            PatchHelper.Log($"Bestiary scheduling unavailable: {error.Message}");
        }
#endif
    }

#if STS2_TARGET_1130 || STS2_TARGET_1110
    private static bool _ready;
    private static string _owner;
    private static MethodInfo[] _dependencies;
    private static AccessTools.FieldRef<NBestiary, VBoxContainer> _list;
    private static AccessTools.FieldRef<NBestiary, NScrollableContainer> _sidebar;
    private static AccessTools.FieldRef<NBestiary, NBestiaryEntry> _selected;
    private static AccessTools.FieldRef<NBestiary, NBestiaryLayout> _layout;
    private static AccessTools.FieldRef<NBestiary, Control> _moves;
    private static AccessTools.FieldRef<NBestiary, bool> _statsMode;
    private static AccessTools.FieldRef<NBestiary, Control> _arrow;
    private static AccessTools.FieldRef<NBestiary, Tween> _arrowTween;
    private static AccessTools.FieldRef<AssetCache, HashSet<string>> _failed;
    private static Vector2 _arrowOffset;
    private static Func<MonsterModel, string> _visualsPath;
    private static Func<NBestiary, NBestiaryEntry, Task> _initializeArrow;
    private static Action<NBestiary> _disableMoves, _events;
    private static Action<NBestiary, ActModel> _act;
    private static Action<NBestiary, List<BestiaryEntry>> _add;
    private static Action<NBestiary, NBestiaryEntry> _select;
    private static Page _page;

    private static HarmonyMethod Hook(string name) => new(typeof(BestiaryPatches), name);
    private static CodeInstruction Call(string name) => CodeInstruction.Call(typeof(BestiaryPatches), name);

    private static bool Modified()
    {
        foreach (var method in _dependencies)
        {
            if (method == null) return true;
            if (Harmony.GetPatchInfo(method) is { } info)
                foreach (var owner in info.Owners) if (owner != _owner) return true;
        }
        return false;
    }

    // The game still builds both discovery sets, filters acts, adds the dividers and
    // special encounters and sorts each group with its own localized comparison.
    private static IEnumerable<CodeInstruction> SplitList(IEnumerable<CodeInstruction> instructions, ILGenerator generator)
    {
        var code = instructions.ToList();
        int at = code.FindIndex(i => i.opcode == OpCodes.Stfld && i.operand is FieldInfo { Name: "_discoveredEncounterIds" });
        if (at < 0 || at + 1 >= code.Count) throw new InvalidOperationException("Unknown bestiary discovery layout.");
        var stock = generator.DefineLabel();
        code[at + 1].labels.Add(stock);
        code.InsertRange(at + 1, [new(OpCodes.Ldarg_0), Call(nameof(Begin)), new(OpCodes.Brfalse, stock), new(OpCodes.Ret)]);
        return code;
    }

    private static IEnumerable<CodeInstruction> SplitGroup(IEnumerable<CodeInstruction> instructions, ILGenerator generator)
    {
        var code = instructions.ToList();
        var sort = typeof(List<BestiaryEntry>).GetMethod("Sort", [typeof(Comparison<BestiaryEntry>)]);
        int at = code.FindIndex(i => i.Calls(sort));
        if (at < 0 || at + 1 >= code.Count) throw new InvalidOperationException("Unknown bestiary sort layout.");
        var stock = generator.DefineLabel();
        code[at + 1].labels.Add(stock);
        code.InsertRange(at + 1, [new(OpCodes.Ldarg_0), new(OpCodes.Ldarg_1), Call(nameof(Capture)),
            new(OpCodes.Brfalse, stock), new(OpCodes.Ret)]);
        return code;
    }

    private static bool Capture(NBestiary screen, List<BestiaryEntry> entries)
    {
        if (_page is not { Collecting: true } page || page.Screen != screen) return false;
        page.Group = entries;
        return true;
    }

    private static bool Begin(NBestiary screen)
    {
        if (!_ready || screen.GetType() != typeof(NBestiary) || OS.GetThreadCallerId() != OS.GetMainThreadId() ||
            screen != NBestiary.Instance || !screen.IsInsideTree() || !_list(screen).IsNodeReady() || Modified() ||
            ModelDb.Acts is not IReadOnlyList<ActModel> acts) return false;
        foreach (var act in acts) if (act.GetType().Assembly != typeof(ActModel).Assembly) return false;
        _page?.Detach();
        var page = _page = new Page(screen, acts);
        screen.TreeExiting += page.Detach;
        _sidebar(screen).InstantlyScrollToTop();
        page.Append(first: true);
        if (page.First == null) page.HidePreviousSelection();
        if (!page.Complete) TaskHelper.RunSafely(page.FillAsync());
        return true;
    }

    private static bool InitialFocus(NBestiary __instance, ref Control __result)
    {
        if (_page?.Screen != __instance) return true;
        __result = _page.First;
        return false;
    }

    private static bool HasSelection(NBestiary __instance) => _page?.Screen != __instance || _selected(__instance) != null;

    private static void Closed(NBestiary __instance)
    {
        if (_page?.Screen != __instance) return;
        _page.Detach();
        // Pop may cache this same submenu and push it again before deferred frees run.
        // Retire the old move bindings and layout after the game's Cleanup/target restore.
        _moves(__instance).FreeChildren();
        _layout(__instance)?.QueueFreeSafely();
        _layout(__instance) = null;
    }

    private sealed class Page(NBestiary screen, IReadOnlyList<ActModel> acts)
    {
        internal readonly NBestiary Screen = screen;
        private readonly List<BestiaryEntry> _row = new(1);
        private int _groupIndex, _index;
        internal List<BestiaryEntry> Group;
        internal bool Collecting;
        internal NBestiaryEntry First, Resuming;
        private NBestiaryEntry _pending;
        private readonly List<string> _requests = new(6);
        private readonly List<Resource> _pins = new(6);
        private List<Control> _hidden;

        private bool Live => _page == this && NBestiary.Instance == Screen && Screen.IsValid() && Screen.IsInsideTree();
        internal bool Complete => _groupIndex > acts.Count && Group == null;

        // A nearly empty save can have no unlocked row in the initial slice.
        // Do not show the cached submenu's last selection while waiting for one.
        internal void HidePreviousSelection()
        {
            _hidden = new(4);
            Hide(_arrow(Screen));
            Hide(Screen.GetNode<Control>("%MonsterName"));
            Hide(Screen.GetNode<Control>("%StatisticsFull"));
            Hide(Screen.GetNode<Control>("%DialogueLine"));

            void Hide(Control control)
            {
                if (!control.Visible) return;
                _hidden.Add(control);
                control.Visible = false;
            }
        }

        private void RestoreControls()
        {
            if (_hidden == null) return;
            foreach (var control in _hidden) if (control.IsValid()) control.Visible = true;
            _hidden = null;
        }

        internal void Detach()
        {
            if (_page != this) return;
            Screen.TreeExiting -= Detach;
            RestoreControls();
            _page = null;
            _pending = null;
            _pins.Clear();
        }

        internal void Append(bool first)
        {
            // The method probe already covers the synchronous first slice.
            using var trace = first ? default : FrameTrace.Measure("bestiary.create_entries");
            ulong deadline = Time.GetTicksUsec() + 2000;
            int added = 0;
            do
            {
                if (Group == null)
                {
                    Collecting = true;
                    try
                    {
                        if (_groupIndex == acts.Count) _events(Screen);
                        else _act(Screen, acts[_groupIndex]);
                    }
                    finally { Collecting = false; }
                    _groupIndex++;
                    _index = 0;
                    if (Group?.Count == 0) Group = null;
                }
                else
                {
                    // Re-enter only the game's row factory/binding loop. Sort on a
                    // singleton is a no-op; no rows or signal handlers are cloned.
                    _row.Add(Group[_index++]);
                    _add(Screen, _row);
                    _row.Clear();
                    if (_index == Group.Count) Group = null;
                    added++;
                    if (!Live) return;
                    if (First == null && _list(Screen).GetChild(-1) is NBestiaryEntry { IsDiscovered: true, IsEnabled: true } row)
                    {
                        First = row;
                        RestoreControls();
                        if (_selected(Screen) == null) _select(Screen, row);
                    }
                }
            } while (!Complete && Live && (first ? added < 14 : Time.GetTicksUsec() < deadline));
        }

        internal async Task FillAsync()
        {
            while (!Complete)
            {
                await RunEntryCollection.WaitForDraw();
                if (!Live) return;
                bool waiting = First == null;
                Append(first: false);
                if (!waiting || First == null) continue;
                // First screen entirely locked: wait for VBox layout, and never
                // steal focus from a user who moved elsewhere while it filled.
                await RunEntryCollection.WaitForDraw();
                if (!Live) return;
                if (Screen.IsVisibleInTree() && Screen.GetViewport().GuiGetFocusOwner() == null &&
                    ActiveScreenContext.Instance.GetCurrentScreen()?.DefaultFocusedControl == First)
                    First.TryGrabFocus();
            }
        }

        internal void Request(NBestiaryEntry entry)
        {
            bool start = _pending == null;
            _pending = entry;
            if (start) TaskHelper.RunSafely(LoadAsync());
        }

        private void Queue(string path)
        {
            var cache = PreloadManager.Cache;
            if (cache.ContainsKey(path) || _failed(cache).Contains(path) || _requests.Contains(path)) return;
            if (ResourceLoader.LoadThreadedRequest(path) == Error.Ok) _requests.Add(path);
        }

        private async Task LoadAsync()
        {
            try
            {
                while (Live && _pending != null)
                {
                    var row = _pending;
                    var entry = row.Entry;
                    if (entry.monsterModel != null) Queue(_visualsPath(entry.monsterModel));
                    else foreach (var segment in entry.encounterModel.AllPossibleMonsters) Queue(_visualsPath(segment));
                    if (!entry.CanReuseLayout(_layout(Screen)))
                        Queue(entry.encounterModel switch
                        {
                            KaiserCrabBoss => "res://scenes/screens/bestiary/bestiary_layout_kaiser_crab.tscn",
                            DecimillipedeElite => "res://scenes/screens/bestiary/bestiary_layout_decimillipede.tscn",
                            _ => "res://scenes/screens/bestiary/bestiary_layout_default.tscn"
                        });
                    Queue("res://scenes/combat/creature.tscn");
                    Queue("res://scenes/screens/bestiary/bestiary_move_button.tscn");

                    // Drain every accepted request, including superseded selections.
                    // Only pin until the stock cache's Reuse lookup, preserving missed
                    // asset accounting and the game's synchronous failure fallback.
                    while (_requests.Count != 0)
                    {
                        await RunEntryCollection.WaitForDraw();
                        using var trace = FrameTrace.Measure("bestiary.select_monster");
                        for (int i = _requests.Count - 1; i >= 0; --i)
                        {
                            var path = _requests[i];
                            if (ResourceLoader.LoadThreadedGetStatus(path) == ResourceLoader.ThreadLoadStatus.InProgress) continue;
                            var resource = ResourceLoader.LoadThreadedGet(path);
                            _requests.RemoveAt(i);
                            if (resource != null && _pending != null) _pins.Add(resource);
                        }
                    }
                    if (_pending == row) await RunEntryCollection.WaitForDraw();
                    if (Live && _pending == row && row.IsValid() && row.IsInsideTree() && _selected(Screen) == row)
                    {
                        Resuming = row;
                        if (_layout(Screen) is { } old) old.Visible = true;
                        // Re-enter the traced method; the same-owner probe times setup.
                        _select(Screen, row);
                        Resuming = null;
                        if (Live && _statsMode(Screen)) _disableMoves(Screen);
                    }
                    _pins.Clear();
                    if (_pending == row) _pending = null;
                }
            }
            finally
            {
                _pins.Clear();
                _pending = Resuming = null;
            }
        }
    }

    // Two entry points to one stock method. First pass does selection, text,
    // statistics and the arrow immediately. The continuation runs only the
    // layout/reuse, creature setup and move-button block, with a fresh fade.
    private static IEnumerable<CodeInstruction> SplitSelection(IEnumerable<CodeInstruction> instructions, ILGenerator generator)
    {
        var code = instructions.ToList();
        var type = typeof(NBestiary);
        var refresh = AccessTools.DeclaredMethod(type, "RefreshStatisticsText");
        var create = AccessTools.DeclaredMethod(type, "CreateBestiaryMoveButton");
        var layoutSetup = AccessTools.DeclaredMethod(typeof(NBestiaryLayout), "Setup");
        var statsMode = AccessTools.DeclaredField(type, "_isStatsMode");
        int start = code.FindIndex(i => i.Calls(refresh)) + 1;
        int setup = code.FindIndex(i => i.Calls(layoutSetup));
        int moves = code.FindIndex(i => i.Calls(create));
        int end = code.FindLastIndex(i => i.LoadsField(statsMode)) - 1;
        int arrow = code.FindIndex(i => i.Calls(_initializeArrow.Method));
        if (start == 0 || start >= setup || setup >= moves || moves >= end || end >= arrow ||
            !code[setup - 1].LoadsField(AccessTools.DeclaredField(type, "_tween")) || !code[end].IsLdarg(0) ||
            code.Skip(start).Take(end - start + 1).Any(i => i.blocks.Count != 0))
            throw new InvalidOperationException("Unknown bestiary selection layout.");

        var layout = generator.DefineLabel();
        var stats = generator.DefineLabel();
        code[arrow].opcode = OpCodes.Call;
        code[arrow].operand = AccessTools.DeclaredMethod(typeof(BestiaryPatches), nameof(FollowRow));
        var finish = new CodeInstruction(OpCodes.Ldarg_0).MoveLabelsFrom(code[end]);
        code[end].labels.Add(stats);
        code.InsertRange(end, [finish, new(OpCodes.Ldarg_1), Call(nameof(Resuming)), new(OpCodes.Brfalse, stats), new(OpCodes.Ret)]);
        code.InsertRange(setup, [new(OpCodes.Ldarg_0), Call(nameof(Fade))]);
        code[start].labels.Add(layout);
        code.InsertRange(start, [new(OpCodes.Ldarg_0), new(OpCodes.Ldarg_1), Call(nameof(Delay)), new(OpCodes.Brtrue, stats)]);
        code.InsertRange(0, [new(OpCodes.Ldarg_0), new(OpCodes.Ldarg_1), Call(nameof(Resuming)), new(OpCodes.Brtrue, layout)]);
        return code;
    }

    private static bool Delay(NBestiary screen, NBestiaryEntry row)
    {
        if (_page?.Screen != screen) return false;
        if (row.GetType() != typeof(NBestiaryEntry) || row.Entry.encounterModel.GetType().Assembly != typeof(NBestiary).Assembly ||
            (row.Entry.monsterModel is { } monster ? monster.GetType().Assembly != typeof(NBestiary).Assembly :
                row.Entry.encounterModel is not DecimillipedeElite))
        {
            if (_layout(screen) is { } previous) previous.Visible = true;
            return false;
        }
        if (_layout(screen) is { } old) old.Visible = false;
        _disableMoves(screen);
        _page.Request(row);
        return true;
    }

    private static bool Resuming(NBestiary screen, NBestiaryEntry row) => _page?.Screen == screen && _page.Resuming == row;

    private static Tween Fade(Tween original, NBestiary screen) => _page?.Screen == screen &&
        _page.Resuming?.Entry.monsterModel != null ? screen.CreateTween().SetParallel() : original;

    private static Task FollowRow(NBestiary screen, NBestiaryEntry row) => _page?.Screen == screen
        ? PositionArrow(_page, row) : _initializeArrow(screen, row);

    private static async Task PositionArrow(Page page, NBestiaryEntry row)
    {
        var screen = page.Screen;
        var tree = screen.GetTree();
        await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
        if (_page != page || !screen.IsValid() || !row.IsValid() || _selected(screen) != row) return;
        var arrow = _arrow(screen);
        arrow.Position = row.Position + _arrowOffset;
        _arrowTween(screen)?.Kill();
        _arrowTween(screen) = screen.CreateTween();
        _arrowTween(screen).TweenProperty(arrow, "modulate:a", 1f, 0.2);
    }
#endif
}
