using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using HarmonyLib;
using MonoMod.Core.Platforms;
using MonoMod.Utils;
using STS2Mobile;
using STS2Mobile.Patches;

internal static class Program
{
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int Score(int value) => value + 4;

    private static int InlineCandidate(int value) => value + 2;

    private static T Legacy<T>(string name) where T : Delegate =>
        typeof(PlatformTriple).GetMethod(name, [typeof(MethodBase)])
            .CreateDelegate<T>(PlatformTriple.Current);

    private static void CheckLegacyApi(Harmony mod)
    {
        var target = AccessTools.DeclaredMethod(typeof(Program), nameof(InlineCandidate));
        var disable = Legacy<Func<MethodBase, bool>>("TryDisableInlining");
        Require(disable(target), "Legacy inlining guard unavailable");
        var caller = EmitCaller(target);
        Require(caller(3) == 5, "Unexpected unmodified callback");
        var body = Legacy<Func<MethodBase, IntPtr>>("GetNativeMethodBody")(target);
        Require(body != IntPtr.Zero && body == PlatformTriple.Current.GetNativeMethodBody(target, default),
            "Legacy entry point did not resolve the default variant");
        mod.Patch(target, postfix: new HarmonyMethod(typeof(Program), nameof(Multiply)));
        Require(caller(3) == 15, "A caller compiled before the patch bypassed the detour");
        mod.Unpatch(target, HarmonyPatchType.All, mod.Id);
        Require(caller(3) == 5, "Late detour survived unpatch");
    }

    private class Card
    {
        [MethodImpl(MethodImplOptions.NoInlining)]
        public virtual int Play(int value) => value * 2;
    }

    private static async Task<int> ResolveTurn(Task<int> pending)
    {
        var value = await pending;
        return value + 23;
    }

    private static void Boost(ref int value) => value += 7;
    private static void Multiply(ref int __result) => __result *= 3;

    private static IEnumerable<CodeInstruction> ModifyTurn(IEnumerable<CodeInstruction> instructions)
    {
        foreach (var code in instructions)
        {
            if (code.LoadsConstant(23)) code.operand = (sbyte)37;
            yield return code;
        }
    }

    private static Func<int, int> EmitCaller(MethodInfo target)
    {
        var method = new DynamicMethod("ModCallback", typeof(int), [typeof(int)], typeof(Program));
        var il = method.GetILGenerator();
        il.Emit(OpCodes.Ldarg_0);
        il.Emit(OpCodes.Call, target);
        il.Emit(OpCodes.Ret);
        return method.CreateDelegate<Func<int, int>>();
    }

    private static void Collect()
    {
        GC.Collect(GC.MaxGeneration, GCCollectionMode.Forced, blocking: true, compacting: true);
        GC.WaitForPendingFinalizers();
    }

    private static void Require(bool ok, string message)
    {
        if (!ok) throw new InvalidOperationException(message);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int ColdCard(int x) => x + 1;
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int BackgroundCard(int x) => x - 1;

    private static void LearnAndReload()
    {
        var directory = Directory.CreateTempSubdirectory("coreclr-jit-");
        try
        {
            var module = typeof(Program).Module;
            string path = Path.Combine(directory.FullName, LearnedJitProfile.FileName);
            var profile = new LearnedJitProfile(path, "same", module.ModuleVersionId);
            var cold = AccessTools.DeclaredMethod(typeof(Program), nameof(ColdCard));
            var bg = AccessTools.DeclaredMethod(typeof(Program), nameof(BackgroundCard));
            using (var events = new CoreClrJitLearning(HarmonyAndroidCompat.CurrentRuntime(), module, profile.Capacity))
            {
                var worker = new Thread(() => RuntimeHelpers.PrepareMethod(bg.MethodHandle));
                worker.Start();
                worker.Join();
                Legacy<Action<MethodBase>>("Compile")(cold);
                var count = profile.Drain(events);
                Require(profile.Save(count), "No foreground JIT event captured");
                Require(profile.Cost(bg.MetadataToken) == 0, "Background JIT learned as foreground work");
            }
            var next = new LearnedJitProfile(path, "same", module.ModuleVersionId);
            Require(next.Load() == "loaded" && next.Cost(cold.MetadataToken) > 0 && next.Cost(bg.MetadataToken) == 0,
                "CoreCLR method miss not preserved across launch");
        }
        finally { directory.Delete(true); }
    }

    private static async Task Main(string[] args)
    {
        Console.WriteLine($"{RuntimeInformation.FrameworkDescription} {RuntimeInformation.ProcessArchitecture}; " +
            $"{typeof(Harmony).Assembly.FullName}; {typeof(PlatformTriple).Assembly.FullName}; {typeof(PlatformDetection).Assembly.FullName}");
        if (args is ["--android-detection"])
        {
            // Isolated process: exercise the production OS override without ever
            // constructing an Android native backend in a Linux process.
            HarmonyAndroidCompat.ConfigureAndroidPlatform();
            Require(PlatformDetection.OS == OSKind.Android, "Android specialization lost");
            var expected = RuntimeInformation.ProcessArchitecture == Architecture.Arm64
                ? ArchitectureKind.Arm64 : ArchitectureKind.x86_64;
            Require(PlatformDetection.Architecture == expected, "Process architecture lost");
            Require(!ManagedRuntime.IsMono && PlatformDetection.Runtime == RuntimeKind.CoreCLR &&
                PlatformDetection.RuntimeVersion == Environment.Version, "Android override replaced the CoreCLR runtime");
            return;
        }

        Require(PlatformTriple.Current.Runtime.Target == RuntimeKind.CoreCLR, "Non-CoreCLR detour backend");
        Console.WriteLine($"Detour backend: {PlatformTriple.Current.Runtime.GetType().FullName}");
        HarmonyMethodReferenceImporterShim.Initialize();
        var game = new Harmony("synthetic.compat");
        var mod = new Harmony("synthetic.mod");
        CheckLegacyApi(mod);
        if (Environment.Version.Major >= 11) ModImageTests.Run(mod);
        var score = AccessTools.DeclaredMethod(typeof(Program), nameof(Score));
        var play = AccessTools.DeclaredMethod(typeof(Card), nameof(Card.Play));
        var move = AccessTools.AsyncMoveNext(AccessTools.DeclaredMethod(typeof(Program), nameof(ResolveTurn)));
        var card = new Card();
        var callback = EmitCaller(score);
        Require(callback(2) == 6 && card.Play(2) == 4 && await ResolveTurn(Task.FromResult(2)) == 25, "Invalid baseline");

        game.Patch(score, prefix: new HarmonyMethod(typeof(Program), nameof(Boost)));
        mod.Patch(score, postfix: new HarmonyMethod(typeof(Program), nameof(Multiply)));
        mod.Patch(play, postfix: new HarmonyMethod(typeof(Program), nameof(Multiply)));
        mod.Patch(move, transpiler: new HarmonyMethod(typeof(Program), nameof(ModifyTurn)));
        LearnAndReload();
        RuntimeHelpers.PrepareMethod(score.MethodHandle);
        RuntimeHelpers.PrepareMethod(move.MethodHandle);
        var lateCallback = EmitCaller(score);
        for (int round = 0; round < 4; round++)
        {
            var pending = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
            var turn = ResolveTurn(pending.Task);
            Require(!turn.IsCompleted, "Patched async method did not suspend");
            Collect();
            pending.SetResult(round);
            Require(await turn == round + 37, "Transpiled continuation lost across GC");
            for (int i = 0; i < 100_000; i++)
            {
                var expected = (i + 11) * 3;
                if (Score(i) != expected || callback(i) != expected || lateCallback(i) != expected || card.Play(i) != i * 6)
                    throw new InvalidOperationException($"Lost hot detour at round {round}, call {i}");
            }
        }
        foreach (var target in new[] { score, play, move })
            mod.Unpatch(target, HarmonyPatchType.All, mod.Id);
        Collect();
        Require(callback(2) == 13 && card.Play(2) == 4 && await ResolveTurn(Task.FromResult(2)) == 25,
            "Removing one owner damaged another detour or left a stale wrapper");
        game.Unpatch(score, HarmonyPatchType.All, game.Id);
        Require(Score(2) == 6 && lateCallback(2) == 6, "Original method was not restored");
        Console.WriteLine("PASS: CoreCLR hot, virtual, dynamic and async detours, compacting GC and per-owner removal.");
    }
}
