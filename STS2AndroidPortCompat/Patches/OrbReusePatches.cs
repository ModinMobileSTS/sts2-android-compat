using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using HarmonyLib;
using MegaCrit.Sts2.Core.Rooms;
#if STS2_TARGET_1130 || STS2_TARGET_1110
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using Godot;
using MegaCrit.Sts2.addons.mega_text;
using MegaCrit.Sts2.Core.Assets;
using MegaCrit.Sts2.Core.Bindings.MegaSpine;
using MegaCrit.Sts2.Core.Combat;
using MegaCrit.Sts2.Core.Context;
using MegaCrit.Sts2.Core.Entities.Players;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.Modding;
using MegaCrit.Sts2.Core.Models;
using MegaCrit.Sts2.Core.Models.Characters;
using MegaCrit.Sts2.Core.Models.Orbs;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Nodes.Combat;
using MegaCrit.Sts2.Core.Nodes.GodotExtensions;
using MegaCrit.Sts2.Core.Nodes.Orbs;
using MegaCrit.Sts2.Core.Nodes.Rooms;
using MegaCrit.Sts2.Core.Nodes.Vfx.Utilities;
using MegaCrit.Sts2.Core.Runs;
#endif

namespace STS2Mobile.Patches;

internal static class OrbReusePatches
{
    internal static void Install(Harmony harmony)
    {
#if STS2_TARGET_1130 || STS2_TARGET_1110
        // Orb value getters run combat hooks. Only the stock presentation and
        // stock rules are known to tolerate eliding an unchanged refresh.
        if (_installed || PerformanceGameBuild.Series(typeof(NGame).Assembly) < 111 || ModManager.IsRunningModded()) return;
        try
        {
            foreach (var method in Harmony.GetAllPatchedMethods())
            {
                var type = method.DeclaringType;
                if (type != typeof(NOrbManager) && type != typeof(NOrb) && type != typeof(NClickableControl) &&
                    type != typeof(NParticlesContainer) && type != typeof(NShaker) && type != typeof(SpineNodeExtensions) &&
                    !typeof(NOrbVfx).IsAssignableFrom(type) && !typeof(OrbModel).IsAssignableFrom(type)) continue;
                if (Harmony.GetPatchInfo(method)?.Owners.Any(id => id != harmony.Id) == true) return;
            }
            _layout = Method<NOrbManager>("TweenLayout").CreateDelegate<Action<NOrbManager>>();
            _navigation = Method<NOrbManager>("UpdateControllerNavigation").CreateDelegate<Action<NOrbManager>>();
            _setModel = Method<NOrb>("set_Model", typeof(OrbModel)).CreateDelegate<Action<NOrb, OrbModel>>();
            _sprite = Field<NOrb, Node2D>("_sprite");
            _vfx = Field<NOrb, NOrbVfx>("_orbVfx");
            _scale = Field<NOrb, Tween>("_curTween");
            _local = Field<NOrb, bool>("_isLocal");
            _container = Field<NOrb, Control>("_visualContainer");
            _outline = Field<NOrb, TextureRect>("_outline");
            _labels = Field<NOrb, Control>("_labelContainer");
            _passive = Field<NOrb, MegaLabel>("_passiveLabel");
            _evoke = Field<NOrb, MegaLabel>("_evokeLabel");
            _hovered = Field<NClickableControl, bool>("_isHovered");
            _pressed = Field<NClickableControl, bool>("_isPressed");
            _focused = Field<NClickableControl, bool>("_isControllerFocused");
            _owner = Field<NOrbVfx, Player>("_owner");
            _model = Field<NOrbVfx, OrbModel>("_orbModel");
            _shake = Field<NOrbVfx, Tween>("_shakeTween");
            _forcedFocus = Field<NOrbVfx, bool>("_forcedFocusPower");
            _shaker = Field<NOrbVfx, NShaker>("_spineShaker");
            _background = Field<NDarkOrbVfx, Node2D>("_darkBg");
            _chromatic = Field<NGlassOrbVfx, GpuParticles2D>("_passiveChromaticAberration");
            _intensity = "instance_shader_parameters/base_intensity";

            harmony.Patch(Method<NCombatRoom>("_Ready"), postfix: Hook(nameof(RoomReady)));
            harmony.Patch(Method<NDarkOrbVfx>("UpdateDarkBgSize", typeof(bool)), transpiler: Hook(nameof(Rewrite)));
            harmony.Patch(Method<NPlasmaOrbVfx>("SpawnProjectile", typeof(int), typeof(Vector2)), postfix: Hook(nameof(Projectile)));
            // Begin the same-owner frame probe before our value reads, even
            // when this update is clean and the original body is skipped.
            var dirty = Hook(nameof(Dirty));
            dirty.priority = Priority.Last;
            harmony.Patch(Method<NOrb>("UpdateVisuals", typeof(bool)), prefix: dirty,
                postfix: Hook(nameof(Painted)), transpiler: Hook(nameof(Rewrite)));
            harmony.Patch(Method<NOrbManager>("AddSlotAnim", typeof(int)), transpiler: Hook(nameof(Rewrite)));
            harmony.Patch(Method<NOrbManager>("EvokeOrbAnim", typeof(OrbModel)), transpiler: Hook(nameof(Rewrite)));
            harmony.Patch(Method<NOrbManager>("ClearOrbs"), transpiler: Hook(nameof(Rewrite)));
            harmony.Patch(Method<NOrbManager>("AddOrbAnim"), prefix: Hook(nameof(Channel)));
            _installed = true;
        }
        catch (Exception error)
        {
            // Every rewritten call still delegates to the game until all hooks exist.
            PatchHelper.Log($"Orb reuse unavailable: {error.Message}");
        }
#endif
    }

    internal static Task WarmAsync(CombatRoom room, ISet<Type> types, ulong deadline, Func<bool> active)
    {
#if STS2_TARGET_1130 || STS2_TARGET_1110
        if (_installed && room != null && NGame.IsMainThread() && Time.GetTicksUsec() < deadline && active() &&
            (types.Contains(typeof(Defect)) || types.Contains(typeof(NOrbManager)) || types.Contains(typeof(LightningOrb)) ||
             types.Contains(typeof(FrostOrb)) || types.Contains(typeof(DarkOrb)) || types.Contains(typeof(GlassOrb)) || types.Contains(typeof(PlasmaOrb))) &&
            NRun.Instance is { } run && run.IsInsideTree() && !run.IsQueuedForDeletion())
            return Prepare(room, run, deadline, active);
#endif
        return Task.CompletedTask;
    }

#if STS2_TARGET_1130 || STS2_TARGET_1110
    private static bool _installed;
    private static Pool _pool;
    private static Action<NOrbManager> _layout, _navigation;
    private static Action<NOrb, OrbModel> _setModel;
    private static AccessTools.FieldRef<NOrb, Node2D> _sprite;
    private static AccessTools.FieldRef<NOrb, NOrbVfx> _vfx;
    private static AccessTools.FieldRef<NOrb, Tween> _scale;
    private static AccessTools.FieldRef<NOrb, bool> _local;
    private static AccessTools.FieldRef<NOrb, Control> _container, _labels;
    private static AccessTools.FieldRef<NOrb, TextureRect> _outline;
    private static AccessTools.FieldRef<NOrb, MegaLabel> _passive, _evoke;
    private static AccessTools.FieldRef<NClickableControl, bool> _hovered, _pressed, _focused;
    private static AccessTools.FieldRef<NOrbVfx, Player> _owner;
    private static AccessTools.FieldRef<NOrbVfx, OrbModel> _model;
    private static AccessTools.FieldRef<NOrbVfx, Tween> _shake;
    private static AccessTools.FieldRef<NOrbVfx, bool> _forcedFocus;
    private static AccessTools.FieldRef<NOrbVfx, NShaker> _shaker;
    private static AccessTools.FieldRef<NDarkOrbVfx, Node2D> _background;
    private static AccessTools.FieldRef<NGlassOrbVfx, GpuParticles2D> _chromatic;
    private static StringName _intensity;

    private static HarmonyMethod Hook(string name) => new(typeof(OrbReusePatches), name);
    private static MethodInfo Method<T>(string name, params Type[] args) =>
        AccessTools.DeclaredMethod(typeof(T), name, args) ?? throw new MissingMethodException(typeof(T).Name, name);
    private static AccessTools.FieldRef<T, V> Field<T, V>(string name) where T : class =>
        AccessTools.DeclaredField(typeof(T), name)?.FieldType == typeof(V) ? AccessTools.FieldRefAccess<T, V>(name) :
            throw new MissingFieldException(typeof(T).Name, name);

    // Keep the stock fade, focus transfer, ordering, layout and callbacks. In
    // particular EvokeOrbAnim runs BEFORE the model sends its EvokeActivated
    // event, so neither the slot nor its visual can be returned on method exit.
    private static IEnumerable<CodeInstruction> Rewrite(IEnumerable<CodeInstruction> instructions, MethodBase __originalMethod)
    {
        var code = instructions.ToList();
        switch (__originalMethod.Name)
        {
            case "EvokeOrbAnim":
            case "ClearOrbs":
                Replace(typeof(GodotTreeExtensions), "QueueFreeSafely", nameof(ReturnSlot), pointer: true);
                if (__originalMethod.Name == "ClearOrbs") break;
                goto case "AddSlotAnim";
            case "AddSlotAnim":
                Replace(typeof(NOrb), "Create", nameof(RentSlot), instance: true);
                Replace(typeof(GodotTreeExtensions), "AddChildSafely", nameof(AttachSlot));
                break;
            case "UpdateVisuals":
                Replace(typeof(OrbModel), "CreateSprite", nameof(RentSprite), instance: true);
                Replace(typeof(SpineNodeExtensions), "RunWhenSpineReady", nameof(StartIdle));
                // Reuse the dirty check's values rather than asking combat hooks
                // again to format the labels (three reads for Glass alone).
                for (int i = code.Count - 1; i >= 0; --i)
                {
                    var call = code[i];
                    if (call.operand is not MethodInfo m || m.DeclaringType != typeof(OrbModel) ||
                        m.Name is not ("get_PassiveVal" or "get_EvokeVal")) continue;
                    code.Insert(i, new CodeInstruction(OpCodes.Ldarg_0).MoveLabelsFrom(call));
                    call.opcode = OpCodes.Call;
                    call.operand = AccessTools.DeclaredMethod(typeof(OrbReusePatches),
                        m.Name == "get_PassiveVal" ? nameof(ReadPassive) : nameof(ReadEvoke));
                }
                break;
            case "UpdateDarkBgSize":
                Replace(typeof(SceneTree), "CreateTween", nameof(BackgroundTween), instance: true);
                break;
        }
        return code;

        void Replace(Type type, string name, string replacement, bool instance = false, bool pointer = false)
        {
            bool Match(CodeInstruction i) => i.operand is MethodInfo m && m.DeclaringType == type && m.Name == name &&
                (pointer ? i.opcode == OpCodes.Ldftn : i.opcode == OpCodes.Call || i.opcode == OpCodes.Callvirt);
            int index = code.FindIndex(Match);
            if (index < 0 || index != code.FindLastIndex(Match)) throw new InvalidOperationException($"Unexpected orb call: {name}");
            var call = code[index];
            if (instance) code.Insert(index, new CodeInstruction(OpCodes.Ldarg_0).MoveLabelsFrom(call));
            call.opcode = pointer ? OpCodes.Ldftn : OpCodes.Call;
            call.operand = AccessTools.DeclaredMethod(typeof(OrbReusePatches), replacement);
        }
    }

    private sealed record Kind(Type Root, string Path, int Particles, int Children);
    private const string Directory = "res://scenes/orbs/orb_visuals/";
    private static readonly Kind Lightning = new(typeof(NLightningOrbVfx), Directory + "lightning_orb.tscn", 6, 6);
    private static readonly Kind Frost = new(typeof(NFrostOrbVfx), Directory + "frost_orb.tscn", 6, 6);
    private static readonly Dictionary<Type, Kind> Kinds = new()
    {
        [typeof(LightningOrb)] = Lightning, [typeof(FrostOrb)] = Frost,
        [typeof(DarkOrb)] = new(typeof(NDarkOrbVfx), Directory + "dark_orb.tscn", 10, 9),
        [typeof(PlasmaOrb)] = new(typeof(NPlasmaOrbVfx), Directory + "plasma_orb.tscn", 6, 4),
        [typeof(GlassOrb)] = new(typeof(NGlassOrbVfx), Directory + "glass_orb.tscn", 4, 4)
    };

    private sealed class Pool
    {
        internal readonly CombatRoom Room;
        internal readonly ConditionalWeakTable<NOrb, Slot> Slots = new();
        internal readonly ConditionalWeakTable<NOrbVfx, Visual> Visuals = new();
        internal readonly Dictionary<NOrbManager, Stack<NOrb>> Hidden = new();
        internal readonly Dictionary<Kind, Stack<Visual>> Idle = new();
        internal Node Host;

        internal Pool(CombatRoom room, Node host)
        {
            Room = room;
            Bind(host);
        }

        internal void Bind(Node host)
        {
            if (Host != null) Host.TreeExiting -= Close;
            Host = host;
            Host.TreeExiting += Close;
        }

        internal void Close()
        {
            if (_pool == this) _pool = null;
            Host.TreeExiting -= Close;
            foreach (var stack in Idle.Values)
                while (stack.TryPop(out var visual))
                    if (GodotObject.IsInstanceValid(visual.Root)) visual.Root.QueueFree();
            // Hidden shells never leave their original manager's subtree.
            Hidden.Clear();
        }

        internal Stack<Visual> Bucket(Kind kind)
        {
            if (!Idle.TryGetValue(kind, out var stack)) Idle.Add(kind, stack = new(2));
            return stack;
        }
    }

    private static async Task Prepare(CombatRoom room, NRun run, ulong deadline, Func<bool> active)
    {
        if (_pool?.Room == room) return;
        _pool?.Close();
        var pool = _pool = new Pool(room, run);
        var slice = new WarmupSlice(Time.GetTicksUsec(), deadline);
        bool keep = false;
        try
        {
            for (int i = 0; i < 4; i++)
            {
                if (slice.NeedsFrame(Time.GetTicksUsec()) && Time.GetTicksUsec() < deadline)
                {
                    await RunEntryCollection.WaitForDraw();
                    slice.Restart(Time.GetTicksUsec());
                }
                if (_pool != pool || !active()) return;
                if (!slice.Take(Time.GetTicksUsec())) break;
                var kind = (i & 1) == 0 ? Lightning : Frost;
                var cache = PreloadManager.Cache;
                if (!cache.ContainsKey(kind.Path)) continue;
                var scene = cache.GetScene(kind.Path);
                if (scene.ResourcePath != kind.Path || Time.GetTicksUsec() >= deadline) continue;
                var root = scene.Instantiate<Node2D>();
                try
                {
                    if (Capture(pool, kind, scene, root) is not { } visual || _pool != pool || !active()) return;
                    pool.Bucket(kind).Push(visual);
                    root = null;
                }
                finally { root?.Free(); }
            }
            keep = active();
        }
        finally { if (!keep && _pool == pool) pool.Close(); }
    }

    private static void RoomReady(NCombatRoom __instance)
    {
        if (_pool is { Host: NRun } pool && RunManager.Instance.DebugOnlyGetState()?.CurrentRoom == pool.Room)
            pool.Bind(__instance);
    }

    private sealed class Slot(NOrbManager manager)
    {
        internal readonly NOrbManager Manager = manager;
        internal Stamp Last;
        internal bool Valid;
        internal bool Painting;
    }

    private static NOrb RentSlot(bool local, NOrbManager manager)
    {
        if (!_installed || !NGame.IsMainThread() || RunManager.Instance.NetService?.Type != MegaCrit.Sts2.Core.Multiplayer.Game.NetGameType.Singleplayer ||
            manager.GetType() != typeof(NOrbManager) ||
            NCombatRoom.Instance is not { } host || !host.IsAncestorOf(manager) || host.IsQueuedForDeletion() ||
            RunManager.Instance.DebugOnlyGetState()?.CurrentRoom is not CombatRoom room || room.GetType() != typeof(CombatRoom))
            return NOrb.Create(local);
        if (_pool?.Room != room)
        {
            _pool?.Close();
            _pool = new Pool(room, host);
        }
        var pool = _pool;
        if (pool.Host != host) pool.Bind(host);
        if (pool.Hidden.TryGetValue(manager, out var hidden))
            while (hidden.TryPop(out var slot))
            {
                if (!GodotObject.IsInstanceValid(slot) || slot.IsQueuedForDeletion()) continue;
                if (_local(slot) == local && slot.GetParent()?.GetParent() == manager) return slot;
                slot.QueueFreeSafely();
            }
        var created = NOrb.Create(local);
        if (created.GetType() == typeof(NOrb) && created.SceneFilePath == "res://scenes/orbs/orb.tscn" &&
            created.GetChildCount() == 6 && manager.SceneFilePath == "res://scenes/orbs/orb_manager.tscn" && StockChildren(created))
            pool.Slots.Add(created, new Slot(manager));
        return created;
    }

    private static bool StockChildren(Node parent)
    {
        int count = parent.GetChildCount();
        for (int i = 0; i < count; i++)
        {
            var child = parent.GetChild(i);
            var type = child.GetType();
            if (type != typeof(MegaLabel) && type != typeof(NSelectionReticle))
            {
                if (type != typeof(Control) && type != typeof(TextureRect) && type != typeof(VBoxContainer) &&
                    type != typeof(CpuParticles2D)) return false;
                using var script = child.GetScript();
                if (script.VariantType != Variant.Type.Nil) return false;
            }
            if (!StockChildren(child)) return false;
        }
        return true;
    }

    private static void AttachSlot(Node parent, Node child)
    {
        if (_pool == null || !NGame.IsMainThread() || child?.GetParent() != parent) { parent.AddChildSafely(child); return; }
        // Re-entering the tree would permanently cancel NSelectionReticle's
        // token, reconnect input and apply the local scale a second time.
        var orb = (NOrb)child;
        // The stock overflow path searches the container in sibling order.
        if (_pool.Hidden.TryGetValue((NOrbManager)parent.GetParent(), out var hidden) && hidden.Count != 0)
            parent.MoveChild(orb, parent.GetChildCount() - hidden.Count - 1);
        orb.Position = Vector2.Zero;
        orb.Show();
    }

    private static bool Interacting(NOrb orb) => _hovered(orb) || _pressed(orb) || _focused(orb) || orb.HasFocus();

    private static bool Channel(NOrbManager __instance, List<NOrb> ____orbs, NCreature ____creatureNode)
    {
        if (_pool == null || !NGame.IsMainThread() || !CombatManager.Instance.IsInProgress) return true;
        var player = ____creatureNode.Entity.Player;
        var queue = player?.PlayerCombatState?.OrbQueue;
        if (queue == null || queue.Capacity != ____orbs.Count || queue.Orbs.Count == 0) return true;
        var model = queue.Orbs[^1];
        if (!Kinds.ContainsKey(model.GetType())) return true;
        foreach (var orb in ____orbs)
        {
            if (orb.Model != null) continue;
            if (!_pool.Slots.TryGetValue(orb, out var slot) || slot.Manager != __instance || Interacting(orb) ||
                !orb.IsNodeReady() || orb.IsQueuedForDeletion() || _sprite(orb) != null ||
                _local(orb) != LocalContext.IsMe(player) || _container(orb).GetChildCount() != 0) return true;
            orb.ReplaceOrb(model);
            _layout(__instance);
            _navigation(__instance);
            return false;
        }
        return true;
    }

    private static void ReturnSlot(Node node)
    {
        if (_pool is not { } pool || node is not NOrb orb || !GodotObject.IsInstanceValid(orb) ||
            !pool.Slots.TryGetValue(orb, out var slot) || orb.IsQueuedForDeletion() || !orb.IsInsideTree() ||
            orb.GetParent()?.GetParent() != slot.Manager || Interacting(orb))
        {
            node.QueueFreeSafely();
            return;
        }
        if (_sprite(orb) is { } sprite)
        {
            if (sprite is not NOrbVfx root || !pool.Visuals.TryGetValue(root, out var visual) ||
                !visual.Started || visual.Projectiles is { IsCompleted: false } || root.IsQueuedForDeletion() ||
                root.GetParent() != _container(orb) || _model(root) != orb.Model)
            {
                orb.QueueFreeSafely();
                return;
            }
            _scale(orb)?.Kill();
            _scale(orb) = null;
            _container(orb).RemoveChild(root); // stock _ExitTree unsubscribes owner and model, kills shake
            _sprite(orb) = null;
            _vfx(orb) = null;
            var bucket = pool.Bucket(visual.Kind);
            if (_pool != pool || bucket.Count >= 2 || !visual.Reset()) root.QueueFreeSafely();
            else bucket.Push(visual);
        }
        if (!pool.Hidden.TryGetValue(slot.Manager, out var hidden)) pool.Hidden.Add(slot.Manager, hidden = new(2));
        if (_pool != pool || hidden.Count >= 2) { orb.QueueFreeSafely(); return; }
        orb.Hide();
        _setModel(orb, null);
        slot.Valid = false;
        slot.Last = default;
        orb.Modulate = Colors.White;
        _outline(orb).Visible = _local(orb);
        _labels(orb).Visible = _local(orb);
        _passive(orb).Visible = _evoke(orb).Visible = false;
        orb.GetParent().MoveChild(orb, -1);
        hidden.Push(orb);
    }

    private readonly record struct Stamp(OrbModel Model, decimal Passive, decimal Evoke, bool Evoking, bool Local);
    private readonly record struct Refresh(Slot Slot, Stamp Stamp);

    private static bool Dirty(NOrb __instance, bool __0, out Refresh __state)
    {
        __state = default;
        if (_pool == null || !NGame.IsMainThread() || !_pool.Slots.TryGetValue(__instance, out var slot)) return true;
        slot.Painting = false;
        var model = __instance.Model;
        if (!__instance.IsNodeReady() || !CombatManager.Instance.IsInProgress ||
            (model != null && !Kinds.ContainsKey(model.GetType())) || _hovered(__instance) || _focused(__instance))
        {
            slot.Valid = false;
            return true;
        }
        var stamp = model is null or PlasmaOrb ? new Stamp(model, 0, 0, __0, _local(__instance)) :
            new Stamp(model, model.PassiveVal, model.EvokeVal, __0, _local(__instance));
        if (slot.Valid && ReferenceEquals(model, slot.Last.Model) && stamp == slot.Last &&
            (model == null || _sprite(__instance) != null)) return false;
        slot.Valid = false;
        slot.Last = stamp;
        slot.Painting = true;
        __state = new(slot, stamp);
        return true;
    }

    private static decimal ReadPassive(OrbModel model, NOrb orb) =>
        _pool != null && _pool.Slots.TryGetValue(orb, out var slot) && slot.Painting && ReferenceEquals(model, slot.Last.Model)
            ? slot.Last.Passive : model.PassiveVal;

    private static decimal ReadEvoke(OrbModel model, NOrb orb) =>
        _pool != null && _pool.Slots.TryGetValue(orb, out var slot) && slot.Painting && ReferenceEquals(model, slot.Last.Model)
            ? slot.Last.Evoke : model.EvokeVal;

    private static void Painted(NOrb __instance, Refresh __state)
    {
        if (__state.Slot is not { Painting: true } slot) return;
        slot.Painting = false;
        if (!ReferenceEquals(__instance.Model, __state.Stamp.Model) || slot.Last != __state.Stamp) return;
        slot.Valid = __instance.Model == null ? _sprite(__instance) == null :
            _vfx(__instance) is { } root && _pool?.Visuals.TryGetValue(root, out _) == true;
    }

    private static Node2D RentSprite(OrbModel model, NOrb orb)
    {
        if (_pool is not { } pool || !NGame.IsMainThread() || !pool.Slots.TryGetValue(orb, out _) || !Kinds.TryGetValue(model.GetType(), out var kind))
            return model.CreateSprite();
        var scene = PreloadManager.Cache.GetScene(kind.Path);
        if (scene.ResourcePath != kind.Path) return model.CreateSprite();
        var stack = pool.Bucket(kind);
        while (stack.TryPop(out var visual))
        {
            if (!GodotObject.IsInstanceValid(visual.Root) || visual.Root.IsQueuedForDeletion()) continue;
            if (scene.GetInstanceId() == visual.Scene && visual.Root.GetParent() == null)
            {
                visual.Resume();
                return visual.Root;
            }
            visual.Root.QueueFreeSafely();
        }
        var root = scene.Instantiate<Node2D>();
        Capture(pool, kind, scene, root);
        return root;
    }

    private static void StartIdle(Node host, MegaSprite sprite, Action<MegaAnimationState> play)
    {
        if (host is NOrb slot && _sprite(slot) is NOrbVfx root && _pool is { } pool && pool.Visuals.TryGetValue(root, out var visual))
        {
            visual.Play = play;
            play = visual.OnReady ??= visual.Start;
        }
        host.RunWhenSpineReady(sprite, play);
    }

    private static Tween BackgroundTween(SceneTree tree, NDarkOrbVfx root)
    {
        var tween = tree.CreateTween(); // stock dark-background tween isn't bound to its target
        if (_pool is { } pool && pool.Visuals.TryGetValue(root, out var visual))
        {
            visual.Background ??= new(1);
            visual.Background.RemoveAll(static item => !item.IsValid());
            visual.Background.Add(tween);
        }
        return tween;
    }

    private static void Projectile(NPlasmaOrbVfx __instance, Task __result)
    {
        if (!__result.IsCompleted && _pool is { } pool && pool.Visuals.TryGetValue(__instance, out var visual))
            visual.Projectiles = visual.Projectiles is { IsCompleted: false } previous ? Task.WhenAll(previous, __result) : __result;
    }

    private static Visual Capture(Pool pool, Kind kind, PackedScene scene, Node2D node)
    {
        if (node is not NOrbVfx root || root.GetType() != kind.Root || root.GetChildCount() != kind.Children ||
            _shaker(root)?.GetType() != typeof(NShaker) || root.GetNodeOrNull<Node2D>("SpineSkeleton") is not { } spine ||
            spine.GetClass() != "SpineSprite") return null;
        var visual = new Visual(kind, scene.GetInstanceId(), root, spine);
        if (!visual.Scan(root) || visual.Count != kind.Particles) return null;
        pool.Visuals.Add(root, visual);
        return visual;
    }

    private sealed class Visual(Kind kind, ulong scene, NOrbVfx root, Node2D spine)
    {
        internal readonly Kind Kind = kind;
        internal readonly ulong Scene = scene;
        internal readonly NOrbVfx Root = root;
        private readonly Transform2D _pose = spine.Transform;
        private readonly GpuParticles2D[] _particles = new GpuParticles2D[kind.Particles];
        private int _emitting;
        internal int Count;
        internal bool Started;
        internal Action<MegaAnimationState> Play, OnReady;
        private bool _parked;
        internal Task Projectiles;
        internal List<Tween> Background;

        internal void Start(MegaAnimationState state)
        {
            Play(state); // original idle_loop, including the deferred Spine-ready path
            Play = null;
            Started = true;
        }

        internal bool Scan(Node parent)
        {
            int children = parent.GetChildCount();
            for (int i = 0; i < children; i++)
            {
                var node = parent.GetChild(i);
                var type = node.GetType();
                if (type != typeof(NParticlesContainer) && type != typeof(NShaker))
                {
                    using var script = node.GetScript();
                    if (script.VariantType != Variant.Type.Nil) return false;
                    if (node is GpuParticles2D particle)
                    {
                        if (Count >= _particles.Length) return false;
                        if (particle.Emitting) _emitting |= 1 << Count;
                        _particles[Count++] = particle;
                    }
                    else if (type != typeof(Sprite2D) && type != typeof(BackBufferCopy) && node != spine &&
                        !(parent == spine && node.GetClass() is "SpineMesh2D" or "SpineSlotNode")) return false;
                }
                if (!Scan(node)) return false;
            }
            return true;
        }

        internal bool Reset()
        {
            if (Root.GetChildCount() != Kind.Children || !GodotObject.IsInstanceValid(spine)) return false;
            _owner(Root) = null;
            _model(Root) = null;
            _shake(Root) = null;
            _forcedFocus(Root) = false;
            _shaker(Root).Strength = 0;
            _shaker(Root).RequestReady();
            Started = false;
            Projectiles = null;
            Root.Transform = Transform2D.Identity;
            Root.Modulate = Colors.White;
            spine.Transform = _pose;
            if (Root is NDarkOrbVfx dark)
            {
                if (Background != null)
                {
                    foreach (var tween in Background) tween.Kill();
                    Background.Clear();
                }
                _background(dark).Scale = Vector2.One;
            }
            if (Root is NGlassOrbVfx glass) _chromatic(glass).Set(_intensity, 0.01f);
            for (int i = 0; i < Count; i++)
            {
                var particle = _particles[i];
                if (!GodotObject.IsInstanceValid(particle) || particle.IsQueuedForDeletion()) return false;
                particle.Emitting = false;
            }
            Root.RequestReady();
            _parked = true;
            return true;
        }

        internal void Resume()
        {
            if (!_parked) return; // warm instances have never played
            _parked = false;
            for (int i = 0; i < Count; i++)
            {
                var particle = _particles[i];
                particle.Restart();
                particle.Emitting = (_emitting & (1 << i)) != 0;
            }
        }
    }
#endif
}
