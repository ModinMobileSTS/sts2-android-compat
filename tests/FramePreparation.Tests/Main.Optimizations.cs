using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.addons.mega_text;
using MegaCrit.Sts2.Core.Assets;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.Nodes.Rooms;
using MegaCrit.Sts2.Core.Nodes.Vfx;
using STS2Mobile.Patches;

public partial class Main
{
    private static PackedScene Pack(Node node)
    {
        var packed = new PackedScene();
        Require(packed.Pack(node) == Error.Ok, "Synthetic effect must be a valid native scene.");
        node.Free();
        return packed;
    }

    private async Task CheckVfxReuse()
    {
        var room = new NCombatRoom();
        NCombatRoom.Instance = room;
        AddChild(room);
        using var damageScene = Pack(new NDamageNumVfx());
        using var hitScene = Pack(new NHitSparkVfx());
        NDamageNumVfx.Scene = damageScene;
        NHitSparkVfx.Scene = hitScene;
        using var sharedMaterial = new ParticleProcessMaterial { Color = Colors.White };
        var template = new NShivThrowVfx();
        template.AddParticle(new GpuParticles2D { Name = "Tinted", Emitting = false, ProcessMaterial = sharedMaterial });
        using var shivScene = Pack(template);
        NShivThrowVfx.Scene = shivScene;

        NDamageNumVfx.TestLateRelease = true;
        var first = NDamageNumVfx.Create(Vector2.One, 7);
        room.AddChild(first);
        NDamageNumVfx.TestLateRelease = false;
        var oldLate = first.Late;
        first.Finish.SetResult(true);
        await Frame(); await Frame();
        Require(GodotObject.IsInstanceValid(first) && !first.IsInsideTree(), "A completed effect must become an idle rental.");
        var second = NDamageNumVfx.Create(new Vector2(40, 50), 123);
        Require(ReferenceEquals(first, second) && second.Scale == Vector2.One && second.Modulate == Colors.White,
            "Reused effects must restore visual state before the original factory runs.");
        room.AddChild(second);
        Require(second.Position == new Vector2(40, 50) && second.Text == "123", "Reused effects must still execute the original factory.");
        oldLate.SetResult(true);
        await Frame(); await Frame();
        Require(second.IsInsideTree() && !second.IsQueuedForDeletion(), "A previous playback continuation must not release the next rental.");
        second.Finish.SetResult(true);
        await Frame(); await Frame();

        var burst = new List<NDamageNumVfx>();
        for (int i = 0; i < 24; i++)
        {
            var effect = NDamageNumVfx.Create(Vector2.Zero, i);
            room.AddChild(effect);
            burst.Add(effect);
        }
        Require(burst.All(effect => effect.IsInsideTree()) && burst.Distinct().Count() == 24, "Pool overflow must not drop or alias simultaneous effects.");
        foreach (var effect in burst) effect.Finish.SetResult(true);
        await Frame(); await Frame(); await Frame();
        Require(burst.Count(GodotObject.IsInstanceValid) == 16, "Only the bounded idle set may remain after a burst.");

        var red = NShivThrowVfx.Create(Vector2.Zero, Colors.Red);
        var blue = NShivThrowVfx.Create(Vector2.One, Colors.Blue);
        room.AddChild(red); room.AddChild(blue);
        var redMaterial = (ParticleProcessMaterial)red.GetNode<GpuParticles2D>("Tinted").ProcessMaterial;
        var blueMaterial = (ParticleProcessMaterial)blue.GetNode<GpuParticles2D>("Tinted").ProcessMaterial;
        Require(redMaterial.Color == Colors.Red && blueMaterial.Color == Colors.Blue && sharedMaterial.Color == Colors.White,
            "Simultaneous particles must not tint one another or the scene template.");
        var materials = new Dictionary<ulong, ParticleProcessMaterial> { [red.GetInstanceId()] = redMaterial, [blue.GetInstanceId()] = blueMaterial };
        red.Finish.SetResult(true); blue.Finish.SetResult(true);
        await Frame(); await Frame();
        var green = NShivThrowVfx.Create(Vector2.One * 9, Colors.Green);
        var greenMaterial = (ParticleProcessMaterial)green.GetNode<GpuParticles2D>("Tinted").ProcessMaterial;
        Require(materials.TryGetValue(green.GetInstanceId(), out var prior) && ReferenceEquals(prior, greenMaterial)
            && greenMaterial.Color == Colors.Green, "Each rental must reuse its own material while accepting the new tint.");
        room.AddChild(green);
        green.Finish.SetResult(true);
        await Frame(); await Frame();

        var target = new Node2D { Position = new Vector2(80, 20) };
        room.AddChild(target);
        var hit = NHitSparkVfx.Create(target);
        room.AddChild(hit);
        hit.Finish.SetResult(true);
        await Frame(); await Frame();
        target.Position = new Vector2(100, 40);
        var nextHit = NHitSparkVfx.Create(target);
        room.AddChild(nextHit);
        Require(ReferenceEquals(hit, nextHit) && nextHit.GlobalPosition == target.GlobalPosition, "Hit reuse must rebind its target and replay Ready.");
        // External removal is a cancellation, not a reusable natural completion.
        room.RemoveChild(nextHit);
        nextHit.Finish.SetResult(true);
        await Frame(); await Frame();
        Require(!GodotObject.IsInstanceValid(nextHit), "Detached playback must still be allowed to finish its original cleanup.");

        room.QueueFree();
        await Frame(); await Frame(); await Frame();
        Require(burst.All(effect => !GodotObject.IsInstanceValid(effect)) && !GodotObject.IsInstanceValid(green), "Room exit must release detached idle effects.");

        // Unknown mod lifecycle hooks opt out rather than pooling unreset mod state.
        var foreign = new Harmony("frame-tests.external-vfx-owner");
        var ready = AccessTools.Method(typeof(NHitSparkVfx), "_Ready");
        foreign.Patch(ready, prefix: new HarmonyMethod(typeof(Main), nameof(ForeignReady)));
        try
        {
            var otherRoom = new NCombatRoom();
            NCombatRoom.Instance = otherRoom;
            AddChild(otherRoom);
            var effect = NHitSparkVfx.Create(otherRoom);
            otherRoom.AddChild(effect);
            effect.Finish.SetResult(true);
            await Frame(); await Frame();
            Require(!GodotObject.IsInstanceValid(effect), "A mod-patched lifecycle must retain original allocation and destruction.");
            otherRoom.QueueFree();
            await Frame();
        }
        finally { foreign.Unpatch(ready, HarmonyPatchType.All, foreign.Id); }
        NCombatRoom.Instance = null;
        GD.Print("PASS: VFX lease isolation, bounded retention without dropped effects, reset/tint ownership, cancellation, mod opt-out and room teardown.");
    }

    private static void ForeignReady() { }

    private async Task CheckRuntimeBudgets()
    {
        const string root = "user://runtime-budget";
        DirAccess.MakeDirRecursiveAbsolute(ProjectSettings.GlobalizePath(root + "/vfx"));
        var paths = new List<string>();
        var batches = new[] { new List<string>(), new List<string>() };
        var cached = new List<Resource>();
        try
        {
            for (int i = 0; i < 32; i++)
            {
                string path = $"{root}/item-{i}.tres";
                paths.Add(path);
                using (var file = FileAccess.Open(path, FileAccess.ModeFlags.Write)) file.StoreString("[gd_resource type=\"Gradient\" format=3]\n[resource]\n");
                cached.Add(ResourceLoader.Load(path));
            }
            // Two independent sessions must consume one frame budget together;
            // otherwise a caller that starts a second preload can double the
            // main-thread work while the first session is still draining.
            for (int batch = 0; batch < batches.Length; batch++)
            {
                for (int i = 0; i < 32; i++)
                {
                    string path = $"{root}/batch-{batch}-{i}.tres";
                    batches[batch].Add(path);
                    using (var file = FileAccess.Open(path, FileAccess.ModeFlags.Write)) file.StoreString("[gd_resource type=\"Gradient\" format=3]\n[resource]\n");
                    cached.Add(ResourceLoader.Load(path));
                }
            }
            string vfx = root + "/vfx/native.tscn";
            paths.Add(vfx);
            using (var file = FileAccess.Open(vfx, FileAccess.ModeFlags.Write)) file.StoreString("[gd_scene format=3]\n[node name=\"Effect\" type=\"Node2D\"]\n");
            string broken = root + "/broken.tres";
            paths.Add(broken);
            using (var file = FileAccess.Open(broken, FileAccess.ModeFlags.Write)) file.StoreString("[gd_resource broken");
            var session = new AssetLoadingSession(paths);
            for (int i = 0; i < 30; i++) session.Process();
            Require(!session.Completion.IsCompleted && session.Pending > 0 && session.Loaded.Count <= 8,
                "Repeated processing in one frame must defer work without falsely completing the session.");
            for (int frame = 0; frame < 300 && !session.Completion.IsCompleted; frame++)
            {
                await Frame();
                int before = session.Loaded.Count;
                session.Process();
                Require(session.Loaded.Count - before <= 9, "One frame may finalize at most eight regular resources plus the serial VFX result.");
            }
            Require(session.Completion.IsCompleted && session.Pending == 0, "Budgeted queues must drain without starvation.");
            Require(session.Loaded.Count == 33 && session.Loaded[vfx] is PackedScene && session.Errors.SequenceEqual(new[] { broken }),
                "Deferral must preserve successful resources, serial VFX and observable loading errors.");
            foreach (var resource in session.Loaded.Values) resource.Dispose();

            var duplicateVfx = new AssetLoadingSession(Enumerable.Repeat(vfx, 20));
            for (int frame = 0; frame < 300 && !duplicateVfx.Completion.IsCompleted; frame++)
            {
                await Frame();
                int before = duplicateVfx.Pending;
                for (int i = 0; i < 30; i++) duplicateVfx.Process();
                Require(before - duplicateVfx.Pending <= 8, "Cached VFX must pay per dequeue, not per loop invocation.");
            }
            Require(duplicateVfx.Completion.IsCompleted && duplicateVfx.Loaded[vfx] is PackedScene && duplicateVfx.Errors.Count == 0,
                "Serial VFX polling and duplicate cache hits must eventually drain.");
            duplicateVfx.Loaded[vfx].Dispose();

            var firstBatch = new AssetLoadingSession(batches[0]);
            var secondBatch = new AssetLoadingSession(batches[1]);
            for (int i = 0; i < 30; i++)
            {
                firstBatch.Process();
                secondBatch.Process();
            }
            Require(firstBatch.Pending > 0 && secondBatch.Pending > 0,
                "A second resource session must not be allowed to complete inline with the first frame.");
            for (int frame = 0; frame < 300 && (!firstBatch.Completion.IsCompleted || !secondBatch.Completion.IsCompleted); frame++)
            {
                await Frame();
                int before = firstBatch.Loaded.Count + secondBatch.Loaded.Count;
                firstBatch.Process();
                secondBatch.Process();
                Require(firstBatch.Loaded.Count + secondBatch.Loaded.Count - before <= 8,
                    "Independent resource sessions must share the per-frame finalization quota.");
            }
            Require(firstBatch.Completion.IsCompleted && secondBatch.Completion.IsCompleted
                && firstBatch.Loaded.Count == 32 && secondBatch.Loaded.Count == 32,
                "Shared resource budgets must eventually drain every independent session.");
            foreach (var resource in firstBatch.Loaded.Values) resource.Dispose();
            foreach (var resource in secondBatch.Loaded.Values) resource.Dispose();
            GD.Print("PASS: repeated same-frame budget, shared-session batching, eventual complete resources, VFX serialization and native failure path.");
        }
        finally
        {
            foreach (var resource in cached) resource.Dispose();
            foreach (string path in paths) DirAccess.RemoveAbsolute(ProjectSettings.GlobalizePath(path));
            foreach (var batch in batches)
                foreach (string path in batch) DirAccess.RemoveAbsolute(ProjectSettings.GlobalizePath(path));
            DirAccess.RemoveAbsolute(ProjectSettings.GlobalizePath(root + "/vfx"));
            DirAccess.RemoveAbsolute(ProjectSettings.GlobalizePath(root));
        }
    }

    private static class EntryAssets
    {
        private sealed class Session(Task loading)
        {
            public Task WaitForCompletion() => loading;
        }
        public static async Task LoadRunAssets() { await new Session(Task.CompletedTask).WaitForCompletion(); GC.Collect(); }
        public static async Task LoadActAssets() { await new Session(Task.CompletedTask).WaitForCompletion(); GC.Collect(); }
        public static async Task LoadRoomAssets(Task loading) { await new Session(loading).WaitForCompletion(); GC.Collect(); }
    }

    private static async Task CheckRuntimeResidency(Harmony harmony)
    {
        var budget = new WarmupSlice(1000, 20_000);
        Require(budget.Take(1000) && !budget.NeedsFrame(2999) && budget.NeedsFrame(3000),
            "A single expensive load must force the next one into a new frame.");
        budget.Restart(4000);
        for (int i = 0; i < 8; i++)
            Require(!budget.NeedsFrame(4000) && budget.Take(4000), "Short loads should fit the shared batch.");
        Require(budget.NeedsFrame(4001), "Never admit a ninth item in the same slice.");
        budget.Restart(20_001);
        Require(!budget.Take(20_001), "A late resume must not extend the total black-screen allowance.");
        RunEntryCollection.Install(harmony, typeof(EntryAssets));
        var tree = (SceneTree)Engine.GetMainLoop();
        var synchronousRoom = EntryAssets.LoadRoomAssets(Task.CompletedTask);
        Require(!synchronousRoom.IsCompleted, "A synchronously completed preload must still yield before room construction.");
        await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
        Require(synchronousRoom.IsCompletedSuccessfully, "A synchronous preload boundary must complete on the next Godot frame.");
        await EntryAssets.LoadActAssets();
        await EntryAssets.LoadRunAssets();
        int start = GC.CollectionCount(GC.MaxGeneration);
        GC.Collect(0);
        await EntryAssets.LoadActAssets();
        var entry = new RunEntryCollection.RoomEntry(1);
        Require(!entry.Due(long.MaxValue), "Scene growth alone cannot stand in for a successful room load.");
        await EntryAssets.LoadRoomAssets(Task.CompletedTask);
        Require(!entry.Due(GC.GetTotalMemory(false)) && entry.Due(long.MaxValue),
            "A light load should admit GC only if subsequent scene initialization raises pressure.");
        await EntryAssets.LoadRoomAssets(Task.CompletedTask);
        Require(!entry.Due(long.MaxValue), "A stale scene cannot use a later room's collection budget.");
        await EntryAssets.LoadRoomAssets(Task.CompletedTask);
        Require(GC.CollectionCount(GC.MaxGeneration) == start, "Light run/act/room loads repeated a full collection.");
        entry = new RunEntryCollection.RoomEntry(2);
        await EntryAssets.LoadRoomAssets(Task.CompletedTask);
        Require(GC.CollectionCount(GC.MaxGeneration) == start + 1, "A long run must eventually release old rooms.");
        Require(!entry.Due(long.MaxValue), "An asset GC must suppress a second collection after construction.");
        await EntryAssets.LoadRoomAssets(Task.CompletedTask);
        await EntryAssets.LoadActAssets();
        Require(GC.CollectionCount(GC.MaxGeneration) == start + 2, "A later act must collect outgoing room assets.");

        var pending = new TaskCompletionSource();
        var room = EntryAssets.LoadRoomAssets(pending.Task);
        pending.SetResult();
        Require(!room.IsCompleted, "Room setup must not run inline with the loader's full GC.");
        await ((SceneTree)Engine.GetMainLoop()).ToSignal(Engine.GetMainLoop(), SceneTree.SignalName.ProcessFrame);
        Require(room.IsCompletedSuccessfully, "The next frame must allow room setup.");

        // Godot drains Task.Yield continuations after rendering, unlike
        // the loader completing inline in a node's Process notification.
        await Task.Yield();
        var drawn = Engine.GetFramesDrawn();
        pending = new TaskCompletionSource();
        room = EntryAssets.LoadRoomAssets(pending.Task);
        pending.SetResult();
        await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
        Require(Engine.GetFramesDrawn() == drawn && !room.IsCompleted,
            "A post-draw GC must not start room setup before the next draw.");
        await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
        Require(Engine.GetFramesDrawn() != drawn && room.IsCompletedSuccessfully,
            "Room setup must resume after the intervening draw.");

        pending = new TaskCompletionSource();
        start = GC.CollectionCount(GC.MaxGeneration);
        entry = new RunEntryCollection.RoomEntry(3);
        room = EntryAssets.LoadRoomAssets(pending.Task);
        var error = new InvalidOperationException("asset failed");
        pending.SetException(error);
        try { await room; throw new Exception("Room setup must propagate preload failures."); }
        catch (InvalidOperationException ex) when (ex == error) { }

        var syncError = new InvalidOperationException("synchronous asset failed");
        var failedSync = EntryAssets.LoadRoomAssets(Task.FromException(syncError));
        Require(failedSync.IsFaulted, "A synchronously failed preload must not be converted into a frame wait.");
        try { await failedSync; throw new Exception("Synchronous room failures must propagate."); }
        catch (InvalidOperationException ex) when (ex == syncError) { }
        var canceledSource = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        canceledSource.SetCanceled();
        var canceledSync = EntryAssets.LoadRoomAssets(canceledSource.Task);
        Require(canceledSync.IsCanceled, "A synchronously canceled preload must retain cancellation semantics.");
        try { await canceledSync; throw new Exception("Synchronous room cancellation must propagate."); }
        catch (TaskCanceledException) { }
        Require(GC.CollectionCount(GC.MaxGeneration) == start, "Failed or cancelled sessions must not collect.");
        Require(!entry.Due(long.MaxValue), "Failed or cancelled loads cannot admit GC at scene completion.");
        await EntryAssets.LoadRoomAssets(Task.CompletedTask);
        Require(GC.CollectionCount(GC.MaxGeneration) == start, "A failed load advanced the room counter.");
        GC.Collect(); // an unrelated collector also resets the budget
        Require(!entry.Due(long.MaxValue), "A natural major during scene initialization must consume the opportunity.");
        start = GC.CollectionCount(GC.MaxGeneration);
        await EntryAssets.LoadRoomAssets(Task.CompletedTask);
        Require(GC.CollectionCount(GC.MaxGeneration) == start, "Redundant GC immediately after a natural major.");
        var live = new byte[30 * 1024 * 1024];
        await EntryAssets.LoadRoomAssets(Task.CompletedTask);
        Require(GC.CollectionCount(GC.MaxGeneration) > start, "Heap growth should collect before room four.");
        GC.KeepAlive(live);

        using var image = Image.CreateEmpty(512, 512, false, Image.Format.Rgba8);
        image.Fill(Colors.OrangeRed);
        image.SetPixel(511, 511, Colors.Blue);
        using var font = new FontFile { MultichannelSignedDistanceField = true, MsdfSize = 48 };
        font.TakeOverPath("res://fonts/zhs/NotoSansMonoCJKsc-Regular.otf");
        var size = new Vector2I(48, 0);
        font.SetTextureImage(0, size, 0, image);
        var before = image.GetData();
        // A raster import retains the source instead of baked distance fields.
        using var raster = new FontFile();
        raster.TakeOverPath("res://fonts/zhs/SourceHanSerifSC-Bold.otf");
        var bytes = new byte[3 * 1024 * 1024 + 83];
        new System.Random(123).NextBytes(bytes);
        raster.Data = bytes;
        await StartupMemory.TrimAsync();
        Require(bytes.SequenceEqual(raster.Data), "Source data must survive multiple chunks and an unaligned end.");
        var after = font.GetTextureImage(0, size, 0);
        Require(after == image && before.SequenceEqual(after.GetData()), "CPU atlas content must survive paging intact.");
        after.SetPixel(128, 128, Colors.White);
        Require(image.GetPixel(128, 128) == Colors.White, "New glyph writes must still use the same image.");
        using var small = Image.CreateEmpty(128, 128, false, Image.Format.Rgba8);
        using var buffer = small.Call(Image.MethodName.GetData);
        Require(StartupMemory.TrimChunk(in buffer, 0) == 0, "Small dynamic glyph buffers must stay out of the pageout path.");
        GD.Print("PASS: adjacent and independent collections, early and late GC draw boundaries, loader failure, font data and MSDF updates.");
    }

    private async Task CheckFontScaling()
    {
        var root = new Control();
        AddChild(root);
        using var theme = new Theme();
        theme.SetFontSize("font_size", "Label", 20);
        var inherited = new Label { Text = "123", Theme = theme };
        var explicitSize = new Label { Text = "456" };
        explicitSize.AddThemeFontSizeOverride("font_size", 26);
        root.AddChild(inherited); root.AddChild(explicitSize);
        AndroidFontSizeScaler.ApplyRecursive(root, 1f);
        Require(!inherited.HasThemeFontSizeOverride("font_size"), "Default scale must preserve theme inheritance.");
        AndroidFontSizeScaler.ApplyRecursive(root, 1.5f);
        Require(inherited.GetThemeFontSize("font_size") == 30 && explicitSize.GetThemeFontSize("font_size") == 39,
            "Scaling must use inherited and explicit base sizes, not already-scaled values.");
        await Frame();
        int changed = 0;
        inherited.ThemeChanged += () => changed++;
        AndroidFontSizeScaler.ApplyRecursive(root, 1.5f);
        await Frame();
        Require(changed == 0, "An unchanged scale must not invalidate the theme again.");
        root.RemoveChild(explicitSize); root.AddChild(explicitSize);
        AndroidFontSizeScaler.Apply(explicitSize, 1.5f);
        Require(explicitSize.GetThemeFontSize("font_size") == 39, "Reparenting must not compound the font multiplier.");
        AndroidFontSizeScaler.ApplyRecursive(root, 1f);
        Require(!inherited.HasThemeFontSizeOverride("font_size") && inherited.GetThemeFontSize("font_size") == 20,
            "Returning to 100% must remove the scaler's override and restore theme inheritance.");
        Require(explicitSize.HasThemeFontSizeOverride("font_size") && explicitSize.GetThemeFontSize("font_size") == 26,
            "Returning to 100% must retain the caller's explicit override.");
        theme.SetFontSize("font_size", "Label", 24);
        await Frame();
        Require(inherited.GetThemeFontSize("font_size") == 24, "Restored labels must inherit theme changes.");
        AndroidFontSizeScaler.ApplyRecursive(root, 1.5f);
        Require(inherited.GetThemeFontSize("font_size") == 36, "A new scaling cycle must use the current theme, not stale base metadata.");
        AndroidFontSizeScaler.ApplyRecursive(root, 2f);
        AndroidFontSizeScaler.ApplyRecursive(root, 1.5f);
        Require(inherited.GetThemeFontSize("font_size") == 36 && explicitSize.GetThemeFontSize("font_size") == 39,
            "Changing a non-default multiplier must not use the scaler's own override as a new baseline.");

        var duplicate = (Label)inherited.Duplicate();
        root.AddChild(duplicate);
        AndroidFontSizeScaler.Apply(duplicate, 1f);
        Require(!duplicate.HasThemeFontSizeOverride("font_size") && duplicate.GetThemeFontSize("font_size") == 24
            && inherited.GetThemeFontSize("font_size") == 36, "Duplicate nodes must restore independent theme inheritance.");

        explicitSize.AddThemeFontSizeOverride("font_size", 28);
        AndroidFontSizeScaler.Apply(explicitSize, 1.5f);
        Require(explicitSize.GetThemeFontSize("font_size") == 42, "A caller replacing an active override must establish a new baseline.");
        AndroidFontSizeScaler.ApplyRecursive(root, 1f);
        Require(explicitSize.HasThemeFontSizeOverride("font_size") && explicitSize.GetThemeFontSize("font_size") == 28,
            "Restoration must preserve the caller's replacement, not reclaim the old baseline.");
        explicitSize.RemoveThemeFontSizeOverride("font_size");
        explicitSize.Theme = theme;
        AndroidFontSizeScaler.Apply(explicitSize, 1.5f);
        Require(explicitSize.GetThemeFontSize("font_size") == 36, "Removing an explicit override must permit inheritance on the next cycle.");
        AndroidFontSizeScaler.Apply(explicitSize, 1f);
        Require(!explicitSize.HasThemeFontSizeOverride("font_size"), "Former explicit overrides must not be resurrected.");

        var auto = new MegaLabel();
        var rich = new MegaRichTextLabel();
        auto.AddThemeFontOverride("font", ThemeDB.FallbackFont);
        rich.AddThemeFontOverride("normal_font", ThemeDB.FallbackFont);
        root.AddChild(auto); root.AddChild(rich);
        AndroidFontSizeScaler.ApplyRecursive(root, 2f);
        Require(auto.GetThemeFontSize("font_size") == 40 && rich.GetThemeFontSize("normal_font_size") == 40,
            "Auto-size labels must still apply resized bounds through their original adjust contract.");
        AndroidFontSizeScaler.ApplyRecursive(root, 1f);
        Require(auto.GetThemeFontSize("font_size") == 20 && rich.GetThemeFontSize("normal_font_size") == 20,
            "Auto-size labels must also restore their original bounds.");
        auto.MinFontSize = rich.MinFontSize = 12;
        auto.MaxFontSize = rich.MaxFontSize = 24;
        AndroidFontSizeScaler.ApplyRecursive(root, 1.5f);
        Require(auto.MinFontSize == 18 && rich.MinFontSize == 18
            && auto.GetThemeFontSize("font_size") == 36 && rich.GetThemeFontSize("normal_font_size") == 36,
            "A new autosize cycle must use current bounds after restoration released its previous baseline.");
        AndroidFontSizeScaler.ApplyRecursive(root, 1f);
        Require(auto.MinFontSize == 12 && rich.MinFontSize == 12 && auto.MaxFontSize == 24 && rich.MaxFontSize == 24,
            "Autosize must restore the updated unscaled bounds.");
        root.QueueFree();
        await Frame();
        GD.Print("PASS: font theme inheritance, non-compounding scale, idempotence, reparent and autosize restoration.");
    }
}
