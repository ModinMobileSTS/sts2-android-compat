using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Debug;
using MegaCrit.Sts2.Core.Exceptions;
using MegaCrit.Sts2.Core.Logging;
using MegaCrit.Sts2.Core.Multiplayer.Game;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Rooms;
using MegaCrit.Sts2.Core.Runs;
using MegaCrit.Sts2.Core.Saves;
using MegaCrit.Sts2.Core.Saves.Managers;

namespace STS2Mobile.Patches;

// Keep the game's serializers, CurrentRunSaveTask, Saved event and exception
// handlers. Only replace the two local-store calls *after* serialization.
internal static class AsyncSavePatches
{
    private static readonly Queue<Write> Pending = new(); // scene thread only
    private static volatile Task _tail = Task.CompletedTask;
    private static MethodBase[] _dependencies;
    private static string _owner;
    private static Policy _policy;
    private static bool _enabled;
    [ThreadStatic] private static bool _installing;
    [ThreadStatic] private static bool _progressScope;
    [ThreadStatic] private static bool _resolving;

    internal readonly record struct Policy(bool Durable, bool Retry, bool WholeBackup);

    internal static void Apply(Harmony harmony)
    {
        if (_enabled) return;
        try
        {
            var io = typeof(GodotFileIo);
            var paths = io.GetMethod(nameof(GodotFileIo.GetFullPath), [typeof(string)]);
            var progress = typeof(ProgressSaveManager).GetMethod(nameof(ProgressSaveManager.SaveProgress), Type.EmptyTypes);
            var save = typeof(RunSaveManager).GetMethod(nameof(RunSaveManager.SaveRun), [typeof(SerializableRun), typeof(bool)])
                ?? typeof(RunSaveManager).GetMethod(nameof(RunSaveManager.SaveRun), [typeof(AbstractRoom)]);
            var run = MoveNext(save);
            var saveProgress = typeof(SaveManager).GetMethod(nameof(SaveManager.SaveProgressFile), Type.EmptyTypes);
            var tutorial = typeof(ProgressSaveManager).GetMethod(nameof(ProgressSaveManager.MarkFtueAsComplete), [typeof(string)]);
            var quit = typeof(NGame).GetMethod(nameof(NGame.Quit), Type.EmptyTypes);
            var exit = typeof(NGame).GetMethod(nameof(NGame._ExitTree), Type.EmptyTypes);
            _owner = harmony.Id;
            _policy = InspectStore(paths, out _dependencies);
            MethodInfo[] targets = [run, progress, saveProgress, tutorial];
            if (save?.ReturnType != typeof(Task) || paths?.ReturnType != typeof(string) ||
                quit?.ReturnType != typeof(void) || exit?.ReturnType != typeof(void) || exit.DeclaringType != typeof(NGame) ||
                targets.Any(m => m?.ReturnType != typeof(void) || Modified(m)) || Modified(save) || _dependencies.Any(Modified))
                throw new InvalidOperationException("Unrecognized or patched save methods");

            // Quit can be intercepted by ExternalSettingsPatches and immediately
            // restart the process. Drain *before* that prefix, then use synchronous
            // saves throughout quit. _ExitTree covers SceneTree.Quit as well.
            var stop = new HarmonyMethod(typeof(AsyncSavePatches), nameof(Stop)) { priority = Priority.First };
            harmony.Patch(quit, prefix: stop);
            harmony.Patch(exit, prefix: stop);
            harmony.Patch(paths, prefix: new HarmonyMethod(typeof(AsyncSavePatches), nameof(BeforeStoreAccess)));
            _installing = true;
            var patch = new HarmonyMethod(typeof(AsyncSavePatches), nameof(ReplaceStoreCall));
            foreach (var target in targets) harmony.Patch(target, transpiler: patch);
            _enabled = true;
            PatchHelper.Log($"Ordered local autosaves enabled: {_policy}");
        }
        catch (Exception ex)
        {
            // Any partially installed call sites still dispatch to the original store.
            PatchHelper.Log($"Using original save I/O: {ex}");
        }
        finally { _installing = false; }
    }

    private static MethodInfo MoveNext(MethodInfo method) =>
        method?.GetCustomAttribute<AsyncStateMachineAttribute>()?.StateMachineType is Type type
            ? AccessTools.DeclaredMethod(type, nameof(IAsyncStateMachine.MoveNext)) : null;

    private static bool Modified(MethodBase method) => method == null || Harmony.GetPatchInfo(method)?.Owners.Any(id => id != _owner) == true;

    // 103 writes a direct backup. 106+ fsyncs both temporary files; 108+
    // retries the primary write; 113+ protects a good backup from torn JSON.
    private static Policy InspectStore(MethodInfo paths, out MethodBase[] dependencies)
    {
        var io = typeof(GodotFileIo);
        var asyncWrite = io.GetMethod(nameof(GodotFileIo.WriteFileAsync), [typeof(string), typeof(byte[])]);
        var text = io.GetMethod(nameof(GodotFileIo.WriteFile), [typeof(string), typeof(string)]);
        var write = io.GetMethod(nameof(GodotFileIo.WriteFile), [typeof(string), typeof(byte[])]);
        var rename = io.GetMethod(nameof(GodotFileIo.RenameFile), [typeof(string), typeof(string)]);
        var backup = AccessTools.DeclaredMethod(io, "CopyBackup", [typeof(string)]);
        var validate = AccessTools.DeclaredMethod(io, "ValidateGodotFilePath", [typeof(string)]);
        var move = MoveNext(asyncWrite);
        var guarded = new List<MethodBase> { paths, asyncWrite, move, write, text, rename, backup, validate,
            typeof(FileAccessStream).GetConstructor([typeof(string), typeof(Godot.FileAccess.ModeFlags)]),
            AccessTools.DeclaredMethod(typeof(FileAccessStream), nameof(Stream.Write), [typeof(byte[]), typeof(int), typeof(int)]) };
        if (guarded.Any(m => m == null) || asyncWrite.ReturnType != typeof(Task) || backup.ReturnType != typeof(void))
            throw new InvalidOperationException("Unknown local save store");
        var sync = PatchProcessor.GetOriginalInstructions(write);
        var task = PatchProcessor.GetOriginalInstructions(move);
        var copy = PatchProcessor.GetOriginalInstructions(backup);
        var flush = io.GetMethod("FsyncFile", BindingFlags.NonPublic | BindingFlags.Static, null, [typeof(string)], null);
        var retry = io.Assembly.GetType("MegaCrit.Sts2.Core.Saves.FileWriteRetry");
        var whole = io.Assembly.GetType("MegaCrit.Sts2.Core.Saves.SaveContent")?.GetMethod("IsWhole", [typeof(string)]);
        foreach (var code in new[] { sync, task })
        {
            var calls = code.Where(i => i.operand is MethodInfo m && m.DeclaringType == io).Select(i => (MethodInfo)i.operand);
            MethodInfo[] expected = flush == null ? [paths, validate, backup, rename] : [paths, validate, backup, flush, rename];
            if (!calls.Where(m => m.Name != "get_SaveDir").SequenceEqual(expected) || !code.Any(i => i.LoadsConstant(".tmp")))
                throw new InvalidOperationException("Unknown save publication order");
        }
        if (!copy.Any(i => i.LoadsConstant(".backup")) || (flush == null) != backup.IsStatic ||
            (flush != null && (!copy.Any(i => i.LoadsConstant(".backup.tmp")) || !copy.Any(i => i.Calls(flush)) || !copy.Any(i => i.Calls(rename)))) ||
            (whole != null && (whole.ReturnType != typeof(bool) || !copy.Any(i => i.Calls(whole)))))
            throw new InvalidOperationException("Unknown save backup policy");
        if (flush != null) guarded.Add(flush);
        if (whole != null) guarded.Add(whole);
        if (retry != null)
        {
            var run = retry.GetMethod("Run", [typeof(string), typeof(Action), typeof(Action<int>)]);
            var runAsync = retry.GetMethod("RunAsync", [typeof(string), typeof(Func<Task>), typeof(Func<int, Task>)]);
            if (run == null || runAsync == null || !sync.Any(i => i.Calls(run)) || !task.Any(i => i.Calls(runAsync)))
                throw new InvalidOperationException("Unknown save retry policy");
            guarded.Add(run);
            guarded.Add(runAsync);
            guarded.Add(AccessTools.DeclaredMethod(io, "StoreBufferToFile", [typeof(string), typeof(byte[]), typeof(string)]));
        }
        dependencies = guarded.ToArray();
        return new Policy(flush != null, retry != null, whole != null);
    }

    private static IEnumerable<CodeInstruction> ReplaceStoreCall(IEnumerable<CodeInstruction> instructions, MethodBase original)
    {
        // A later MOD rebuilding a caller gets the untouched call, including the
        // compiler's existing await. No new state or continuation is injected.
        if (!_installing) return instructions;
        bool run = original.Name == nameof(IAsyncStateMachine.MoveNext);
        bool progress = original.Name == nameof(ProgressSaveManager.SaveProgress);
        var target = run ? typeof(ISaveStore).GetMethod(nameof(ISaveStore.WriteFileAsync), [typeof(string), typeof(byte[])])
            : progress ? typeof(ISaveStore).GetMethod(nameof(ISaveStore.WriteFile), [typeof(string), typeof(string)])
            : typeof(ProgressSaveManager).GetMethod(nameof(ProgressSaveManager.SaveProgress), Type.EmptyTypes);
        var code = instructions.ToList();
        int index = code.FindIndex(i => i.Calls(target));
        if (index < 1 || index != code.FindLastIndex(i => i.Calls(target)) || index + 1 >= code.Count ||
            (run && (!code[index - 1].Calls(typeof(MemoryStream).GetMethod(nameof(MemoryStream.ToArray))) ||
                     !code[index + 1].Calls(typeof(Task).GetMethod(nameof(Task.GetAwaiter))))))
            throw new InvalidOperationException($"Unknown save call in {original}");
        code[index].opcode = OpCodes.Call;
        code[index].operand = PatchHelper.Method(typeof(AsyncSavePatches), run ? nameof(WriteRun) : progress ? nameof(WriteProgress) : nameof(SaveInRun));
        return code;
    }

    // Only explicit progress saves and the selection/tutorial path opt in. Do
    // not defer initialization, post-run accounting or a MOD's own WriteFile.
    private static void SaveInRun(ProgressSaveManager manager)
    {
        bool previous = _progressScope;
        _progressScope = true;
        try { manager.SaveProgress(); }
        finally { _progressScope = previous; }
    }

    private static Task WriteRun(ISaveStore store, string path, byte[] bytes)
    {
        // MemoryStream.ToArray created this private array immediately before
        // our call. The existing await still controls Saved and quick restart.
        return TryResolve(store, path, out var local) ? Submit(new Write(local, bytes, _policy), false) : store.WriteFileAsync(path, bytes);
    }

    private static void WriteProgress(ISaveStore store, string path, string content)
    {
        if (_progressScope && !string.IsNullOrWhiteSpace(content) && TryResolve(store, path, out var local) &&
            RunManager.Instance is { IsInProgress: true, ShouldSave: true, IsCleaningUp: false,
                NetService.Type: NetGameType.Singleplayer or NetGameType.Host })
            _ = Submit(new Write(local, Encoding.UTF8.GetBytes(content), _policy), true);
        else
            store.WriteFile(path, content);
    }

    private static bool TryResolve(ISaveStore store, string path, out string local)
    {
        local = null;
        if (!_enabled || store?.GetType() != typeof(GodotFileIo) ||
            SynchronizationContext.Current is not GodotSynchronizationContext context || context != Dispatcher.SynchronizationContext ||
            OS.GetThreadCallerId() != OS.GetMainThreadId() || OS.GetName() != "Android") return false;
        foreach (var method in _dependencies)
            if (Modified(method))
            {
                _enabled = false;
                BeforeStoreAccess();
                return false;
            }
        // The store owns account, profile and modded/unmodded resolution. Only
        // our own path lookup may pass an earlier queued write without waiting.
        string full;
        _resolving = true;
        try { full = store.GetFullPath(path); }
        finally { _resolving = false; }
        if (!full.StartsWith("user://", StringComparison.Ordinal)) return false;
        local = ProjectSettings.GlobalizePath(full);
        return Path.IsPathFullyQualified(local);
    }

    internal static async Task Submit(Write write, bool progress)
    {
        write.Progress = progress;
        _tail = write.Schedule(_tail);
        Pending.Enqueue(write);
        // Report only on the captured Godot context. A failed run must fault the
        // original await, whereas SaveProgress is void and logs/captures errors.
        await write.Disk.ConfigureAwait(ConfigureAwaitOptions.ContinueOnCapturedContext | ConfigureAwaitOptions.SuppressThrowing);
        ReportCompleted();
        if (!progress) write.Disk.GetAwaiter().GetResult();
    }

    private static void ReportCompleted()
    {
        while (Pending.TryPeek(out var write) && write.Disk.IsCompleted)
        {
            Pending.Dequeue();
            if (write.Warnings != null)
                foreach (string warning in write.Warnings) Log.Warn(warning);
            if (write.Disk.IsCompletedSuccessfully)
                Log.Info($"Wrote {write.Length} bytes to path={write.Path}");
            else if (write.Progress || !_enabled)
            {
                var error = write.Disk.Exception.GetBaseException();
                if (write.Progress && error is IOException or UnauthorizedAccessException)
                    error = new SaveException($"Failed to write {write.Length} bytes to path={write.Path}: {error.Message}");
                Log.Error($"Failed to save {(write.Progress ? "progress" : "run")}: {error}");
                SentryService.CaptureException(error);
            }
        }
        // The continuation task's state holds the write buffer.
        if (Pending.Count == 0) _tail = Task.CompletedTask;
    }

    // Each original local read, existence/metadata query, sync write, rename,
    // delete and temp cleanup starts with GetFullPath. Never block on an async
    // continuation that needs the scene thread: the tail contains only disk I/O.
    private static void BeforeStoreAccess()
    {
        var disk = _tail;
        if (!_resolving && !disk.IsCompleted) disk.ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing).GetAwaiter().GetResult();
    }

    private static void Stop()
    {
        _enabled = false;
        BeforeStoreAccess();
        ReportCompleted();
    }

    // No game objects, logging, Godot APIs or serialization on this side.
    internal sealed class Write(string path, byte[] data, Policy policy)
    {
        internal string Path => path;
        internal int Length => data.Length;
        internal bool Progress;
        internal Task Disk { get; private set; }
        internal List<string> Warnings { get; private set; }

        internal Task Schedule(Task previous)
        {
            // MOD AsyncLocal change handlers must not run on the writer thread.
            using var flow = ExecutionContext.IsFlowSuppressed() ? default : ExecutionContext.SuppressFlow();
            return Disk = previous.ContinueWith(static (_, state) => ((Write)state).Publish(), this,
                CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default);
        }

        private void Warn(string message) => (Warnings ??= new()).Add(message);
        private static bool FileError(Exception ex) => ex is IOException or UnauthorizedAccessException;

        private void Publish()
        {
            Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path));
            if (File.Exists(path))
            {
                try { Backup(); }
                catch (Exception ex) when (FileError(ex)) { Warn($"Failed to back up {path}: {ex.Message}"); }
            }
            string temp = path + ".tmp";
            for (int attempt = 1; ; attempt++)
            {
                try { Store(temp, data); break; }
                catch (Exception ex) when (policy.Retry && attempt < 4 && FileError(ex))
                {
                    Warn($"Write failed (attempt {attempt}/4), retrying {temp}: {ex.Message}");
                    Thread.Sleep(50);
                }
            }
            Rename(temp, path);
        }

        private void Backup()
        {
            byte[] previous = File.ReadAllBytes(path);
            if (policy.WholeBackup)
            {
                // Match SaveContent.IsWhole without invoking the game's JSON
                // machinery or ever accepting a repaired/truncated primary.
                if (!Whole(previous)) { Warn($"Not copying {path} to .backup, it is not a whole save"); return; }
            }
            string backup = path + ".backup";
            if (!policy.Durable) { Store(backup, previous); return; }
            string temp = backup + ".tmp";
            Store(temp, previous);
            Rename(temp, backup);
        }

        private static bool Whole(ReadOnlySpan<byte> bytes)
        {
            try
            {
                var reader = new Utf8JsonReader(bytes);
                return reader.Read() && reader.TrySkip() && !reader.Read();
            }
            catch (JsonException) { return false; }
        }

        private void Store(string target, byte[] bytes)
        {
            using var stream = new FileStream(target, FileMode.Create, System.IO.FileAccess.Write, FileShare.Read);
            stream.Write(bytes);
            stream.Flush(); // a buffered write error must never be downgraded to an fsync warning
            if (!policy.Durable) return;
            try { stream.Flush(flushToDisk: true); }
            catch (Exception ex) when (FileError(ex) || ex is NotSupportedException) { Warn($"Failed to fsync {target}: {ex.Message}"); }
        }

        private void Rename(string source, string destination)
        {
            for (int attempt = 1; ; attempt++)
            {
                try { File.Move(source, destination, overwrite: true); return; }
                catch (Exception ex) when (FileError(ex))
                {
                    if (attempt == 4 && policy.Durable) Thread.Sleep(100);
                    if (!File.Exists(source) && File.Exists(destination)) return;
                    if (attempt == 4) throw;
                    Warn($"Rename failed (attempt {attempt}/4), retrying {source}: {ex.Message}");
                    Thread.Sleep(50);
                }
            }
        }
    }
}
