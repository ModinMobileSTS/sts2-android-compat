using System;
using System.IO;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading.Tasks;
using HarmonyLib;
using MegaCrit.Sts2.Core.Saves;
using STS2Mobile.Patches;
using static STS2Mobile.Patches.AsyncSavePatches;

internal static class Program
{
    private const BindingFlags Private = BindingFlags.Static | BindingFlags.NonPublic;

    private static void Main()
    {
        string root = Directory.CreateTempSubdirectory().FullName;
        var harmony = new Harmony("sts2.local-save.test");
        try
        {
            Apply(harmony);
            var patch = typeof(AsyncSavePatches);
            Require((bool)patch.GetField("_enabled", Private).GetValue(null), "Original save contract not recognized");
            var policy = (Policy)patch.GetField("_policy", Private).GetValue(null);
            string path = Path.Combine(root, "modded/profile2/saves/current_run.save");
            byte[] first = Encoding.UTF8.GetBytes("{\"扩展字段\":true}");
            byte[] next = "{\"next\":2}"u8.ToArray();
            var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var one = new Write(path, first, policy).Schedule(start.Task);
            var two = new Write(path, next, policy).Schedule(one);
            Require(!two.IsCompleted && !File.Exists(path), "Save reported success before previous I/O finished");
            start.SetResult();
            two.GetAwaiter().GetResult();
            CheckBytes(path, next);
            CheckBytes(path + ".backup", first);
            Require(!File.Exists(path + ".tmp") && !File.Exists(path + ".backup.tmp"), "Unpublished save left after success");

            byte[] torn = "{\"partial\":"u8.ToArray();
            File.WriteAllBytes(path, torn);
            new Write(path, next, policy).Schedule(two).GetAwaiter().GetResult();
            CheckBytes(path + ".backup", typeof(GodotFileIo).Assembly.GetType("MegaCrit.Sts2.Core.Saves.SaveContent") != null ? first : torn);

            if (policy.Durable)
            {
                // A backup failure is nonfatal, but must preserve the old good backup.
                File.WriteAllBytes(path + ".backup", first);
                Directory.CreateDirectory(path + ".backup.tmp");
                var blocked = new Write(path, "{}"u8.ToArray(), policy);
                blocked.Schedule(Task.CompletedTask).GetAwaiter().GetResult();
                CheckBytes(path, "{}"u8.ToArray());
                CheckBytes(path + ".backup", first);
                Require(blocked.Warnings?.Count > 0, "Silent backup failure");
                Directory.Delete(path + ".backup.tmp");
                new Write(path, next, policy).Schedule(Task.CompletedTask).GetAwaiter().GetResult();
            }

            // A file in place of the parent directory fails before any retries
            // (the game's native warning logger requires a running Godot process).
            var previous = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var tail = patch.GetField("_tail", Private);
            tail.SetValue(null, previous.Task);
            var blockedRun = new Write(Path.Combine(path, "impossible.save"), first, policy);
            var receipt = Submit(blockedRun, progress: false);
            Require(!receipt.IsCompleted, "Run was acknowledged before the prior save completed");
            previous.SetResult();
            try { receipt.GetAwaiter().GetResult(); throw new Exception("Failed save was acknowledged"); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            // An unwritable temporary must not replace the good primary. A later
            // write in the same chain must still run after its predecessor failed.
            Directory.CreateDirectory(path + ".tmp");
            var failed = new Write(path, first, policy);
            try { failed.Schedule(blockedRun.Disk).GetAwaiter().GetResult(); throw new Exception("Failed write succeeded"); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            if (policy.Retry) Require(failed.Warnings?.Count == 3, "Missing write retries");
            CheckBytes(path, next);
            Directory.Delete(path + ".tmp");
            var final = new Write(path, first, policy).Schedule(failed.Disk);

            // GetFullPath is the common gate for the actual store's sync read,
            // existence, delete and cleanup operations. No Godot process needed.
            var io = (GodotFileIo)RuntimeHelpers.GetUninitializedObject(typeof(GodotFileIo));
            io.SaveDir = Path.GetDirectoryName(path);
            tail.SetValue(null, final);
            string resolved = io.GetFullPath(Path.GetFileName(path));
            CheckBytes(resolved, first);
            File.Delete(resolved);
            final.GetAwaiter().GetResult();
            Require(!File.Exists(path), "Deferred write resurrected a deleted run");
            CheckBytes(path + ".backup", next);
            Console.WriteLine($"PASS: ordered local autosaves, {typeof(GodotFileIo).Module.ModuleVersionId} {policy}");
        }
        finally
        {
            harmony.UnpatchAll(harmony.Id);
            Directory.Delete(root, recursive: true);
        }
    }

    private static void CheckBytes(string path, byte[] expected) =>
        Require(File.ReadAllBytes(path).AsSpan().SequenceEqual(expected), $"Unexpected contents at {path}");

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }
}
