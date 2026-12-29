using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;
using STS2Mobile;
using STS2Mobile.Patches;

internal static partial class Program
{
    private const string Core = "MegaCrit.Sts2.Core.";
    private const BindingFlags Declared = BindingFlags.DeclaredOnly | BindingFlags.Instance |
        BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;

    private static int Main(string[] args)
    {
        if (args.Length is < 1 or > 2 || (args.Length == 2 && args[1] != "--mono") || !File.Exists(args[0]))
            throw new ArgumentException("usage: FirstRunJitProfile.Tests path/to/sts2.dll [--mono]");

        Assembly game = Assembly.LoadFrom(Path.GetFullPath(args[0]));
        Type Stock(string path) => game.GetType(Core + path, throwOnError: true);
        MethodInfo Method(string path, string name) => Stock(path).GetMethod(name, Declared) ??
            throw new MissingMethodException(path, name);
        var profile = new FirstRunJitProfile(game);
        var dependencies = new ModelWarmupDependencies(Stock("Models.PowerModel"), Stock("Commands.OrbCmd"));
        foreach ((string owner, string power) in new[] { ("Cards.EchoForm", "EchoFormPower"), ("Potions.FocusPotion", "FocusPower"),
            ("Relics.DataDisk", "FocusPower"), ("Monsters.ShrinkerBeetle", "ShrinkPower") })
        {
            Type model = Stock("Models." + owner);
            var links = dependencies.For(model);
            if (links.Powers?.Contains(Stock("Models.Powers." + power)) != true || links.UsesOrbs ||
                !ReferenceEquals(links.Powers, dependencies.For(model).Powers))
                throw new InvalidOperationException("Missing or uncacheable power dependency: " + owner);
        }
        foreach (string owner in new[] { "Cards.Zap", "Cards.Capacitor", "Relics.CrackedCore" })
            if (!dependencies.For(Stock("Models." + owner)).UsesOrbs) throw new InvalidOperationException("Missing orb source: " + owner);
        if (profile.MethodsForOwner(typeof(Program)).Any() || dependencies.For(typeof(Program)) != default)
            throw new InvalidOperationException("Indexed non-game methods");

        foreach (Type owner in game.GetTypes().Where(t => !t.IsNested && t.Namespace is Core + "Models.Cards" or
            Core + "Models.Potions" or Core + "Models.Monsters" or Core + "Models.Relics"))
        {
            if (FirstRunJitProfile.MetadataBodies(owner).Any(m => m.DeclaringType != owner && m.DeclaringType.DeclaringType != owner))
                throw new InvalidOperationException("Metadata from a different owner");
            _ = dependencies.For(owner);
        }
        var entries = new HashSet<MethodBase>();
        var bodies = new HashSet<MethodBase>();
        // This exhaustive contract check is test-only. The game enumerates
        // methods on the selected core and the owners of this room, not all content.
        foreach (Type owner in game.GetTypes())
        foreach (var (entry, target) in profile.MethodsForOwner(owner))
        {
            if (entry.DeclaringType != owner && !(entry.IsGenericMethod && entry.GetGenericArguments() is [Type arg] && arg == owner) &&
                !(entry.DeclaringType.IsConstructedGenericType && entry.DeclaringType.GetGenericArguments() is [Type poolArg] && poolArg == owner))
                throw new InvalidOperationException($"Unrelated host {entry.DeclaringType} was expanded for {owner}");
            if (!FirstRunJitProfile.IsSafeMethod(target, game) || target.ContainsGenericParameters || target.Name == ".cctor" ||
                target.ReflectedType != target.DeclaringType || target.Module != game.ManifestModule ||
                (target.GetMethodImplementationFlags() & MethodImplAttributes.Synchronized) != 0 ||
                target.IsDefined(typeof(UnmanagedCallersOnlyAttribute), false))
                throw new InvalidOperationException($"Unsafe discovery: {target.DeclaringType}.{target.Name}");
            if (entry == target)
            {
                if (target.Name == nameof(IAsyncStateMachine.MoveNext) ||
                    typeof(IAsyncStateMachine).IsAssignableFrom(target.DeclaringType))
                    throw new InvalidOperationException($"Orphan state machine: {target.DeclaringType}");
                entries.Add(entry);
                continue;
            }

            Type state = entry.GetCustomAttribute<AsyncStateMachineAttribute>(false)?.StateMachineType ??
                entry.GetCustomAttribute<IteratorStateMachineAttribute>(false)?.StateMachineType;
            if (state?.IsGenericTypeDefinition == true) state = state.MakeGenericType(entry.GetGenericArguments());
            if (!entries.Contains(entry) || state != target.DeclaringType || target.Name != nameof(IAsyncStateMachine.MoveNext))
                throw new InvalidOperationException($"Wrong async parent: {entry} -> {target.DeclaringType}");
            bodies.Add(entry);
        }

        void Require(MethodBase entry, bool asyncBody = false)
        {
            if (!entries.Contains(entry) || (asyncBody && !bodies.Contains(entry)))
                throw new InvalidOperationException($"Missing {(asyncBody ? "async body" : "entry")}: {entry.DeclaringType}.{entry}");
        }
        void Reject(MethodBase method)
        {
            ArgumentNullException.ThrowIfNull(method);
            if (FirstRunJitProfile.IsSafeMethod(method, game) || entries.Contains(method) || bodies.Contains(method))
                throw new InvalidOperationException($"Allowed unsafe method: {method.DeclaringType}.{method}");
        }

        Require(Method("Combat.CombatState", "CloneCard"));
        Require(Method("GameActions.ActionExecutor", "ExecuteActions"));
        Require(Method("Hooks.Hook", "BeforeAttack"));
        Require(Method("Entities.Creatures.Creature", "DamageBlockInternal"));
        Require(Method("Saves.AncientStats", "IncrementWin"));
        Require(Method("Runs.CardCreationOptions", "ForRoom"));
        Require(Method("Multiplayer.Replay.CombatReplay", "Serialize"));
        Require(Method("Nodes.Vfx.PlayerHurtVignetteHelper", "Play"));
        Require(Method("Models.Cards.Bash", "OnPlay"), true);
        Require(Method("Models.Cards.Acrobatics", "OnPlay"), true);
        Require(Method("Models.Potions.AttackPotion", "OnUse"), true);
        if (!entries.Any(m => m.Name.Contains("g__", StringComparison.Ordinal)) ||
            !entries.Any(m => m.DeclaringType.Name.StartsWith("<>c__DisplayClass", StringComparison.Ordinal)) ||
            !bodies.Any(m => m.GetCustomAttribute<IteratorStateMachineAttribute>() != null))
            throw new InvalidOperationException("Missing local functions, captured lambdas or iterator bodies");

        // Both single- and multi-target overloads must carry their own closed
        // MoveNext. None of these type arguments may be obtained from a model instance.
        void RequireCommand(string owner, string name, params string[] arguments)
        {
            var definitions = Stock(owner).GetMethods(Declared).Where(m => m.Name == name && m.IsGenericMethodDefinition).ToArray();
            if (definitions.Length == 0) throw new MissingMethodException(owner, name);
            foreach (var definition in definitions)
            {
                Reject(definition);
                foreach (string argument in arguments)
                    Require(definition.MakeGenericMethod(Stock(argument)), true);
            }
        }
        RequireCommand("Commands.PowerCmd", "Apply", "Models.Powers.VulnerablePower", "Models.Powers.WeakPower", "Models.Powers.StrengthPower");
        RequireCommand("Commands.OrbCmd", "Channel", "Models.Orbs.DarkOrb", "Models.Orbs.LightningOrb");

        foreach (string path in new[]
        {
            "Entities.Multiplayer.NetFullCombatState+CreatureState", "Entities.Multiplayer.NetFullCombatState+CombatPileState",
            "Entities.Multiplayer.NetFullCombatState+CardState", "Entities.Multiplayer.NetFullCombatState+PlayerState",
            "Multiplayer.Replay.CombatReplayEvent", "Multiplayer.Replay.ReplayChecksumData",
        })
        {
            Type packet = Stock(path);
            foreach (string name in new[] { "Write", "WriteList" })
                Require(Method("Multiplayer.Serialization.PacketWriter", name).MakeGenericMethod(packet));
            foreach (string name in new[] { "Read", "ReadList" })
                Require(Method("Multiplayer.Serialization.PacketReader", name).MakeGenericMethod(packet));
        }

        Require(Method("Models.Powers.WeakPower", "ModifyDamageMultiplicative"));
        Require(Method("Models.Orbs.DarkOrb", "Evoke"), true);
        Require(Method("Nodes.Vfx.NHitSparkVfx", "FlashAndFree"), true);
        foreach (string owner in new[] { "Nodes.CommonUi.NGlobalUi", "Nodes.Vfx.NHitSparkVfx", "RichTextTags.RichTextGold" })
            Require(Method(owner, "InvokeGodotClassMethod"));
        foreach (string owner in new[] { "Nodes.Cards.NCard", "Nodes.Combat.NPlayerHand", "Nodes.Rooms.NCombatRoom",
            "Nodes.Combat.NCreature", "Nodes.Screens.Map.NMapScreen", "Nodes.Vfx.NDamageNumVfx", "Nodes.NActBanner",
            "Nodes.Screens.StatsScreen.NStatEntry", "Nodes.Screens.Settings.NSettingsGradientMask", "Nodes.Screens.MainMenu.NMainMenu" })
            Require(Method(owner, "InvokeGodotClassMethod"));
        Require(Method("Nodes.Cards.NCard", "Reload"));
        Require(Method("Models.Powers.ShrinkPower", "AfterSideTurnEnd"), true);
        Require(Method("Multiplayer.Serialization.PacketWriter", "get_BitPosition"));
        Type card = Stock("Nodes.Cards.NCard");
        Require(card.GetConstructors(Declared).First(c => !c.IsStatic));
        Reject(card.TypeInitializer);
        foreach (string prefix in new[] { "add_", "remove_", "set_" })
            if (!entries.Any(m => m.IsSpecialName && m.Name.StartsWith(prefix, StringComparison.Ordinal)))
                throw new InvalidOperationException("Missing accessors: " + prefix);
        if (!entries.Any(m => m.DeclaringType.IsConstructedGenericType && m.DeclaringType.Name == "NodePool`1" &&
            m.DeclaringType.GetGenericArguments()[0] == card && m.Name == "Get"))
            throw new InvalidOperationException("Closed card pool not planned");
        Reject(Method("AutoSlay.MemoryProfiler", "Reset"));
        Reject(Method("Modding.AssemblyInfo", "Init"));
        Reject(Method("Multiplayer.Serialization.IPacketSerializable", "Serialize"));
        Reject(Method("GameActions.Multiplayer.PlayerChoiceDelegate", "Invoke"));
        Reject(Stock("Multiplayer.Serialization.ContentSorter`1").GetMethods(Declared).First(m => m.Name == "Sort"));
        Reject(typeof(Program).GetMethod(nameof(Main), Declared));
        if (game.GetType(Core + "Debug.CrashSignalHandlers") is Type signals)
            foreach (var method in signals.GetMethods(Declared))
                if ((method.Attributes & MethodAttributes.PinvokeImpl) != 0) Reject(method);

        // Both the inherited method and the generic definition come from sts2.
        // A mod-owned reflected type or a mod type argument still disqualifies them.
        Type replay = Stock("Multiplayer.Replay.CombatReplay");
        Type external = AssemblyBuilder.DefineDynamicAssembly(new AssemblyName("ExternalMod"), AssemblyBuilderAccess.Run)
            .DefineDynamicModule("ExternalMod").DefineType("ExternalReplay", TypeAttributes.Public, replay).CreateType();
        MethodInfo inherited = external.GetMethod("Serialize");
        if (inherited?.ReflectedType != external || inherited.DeclaringType != replay ||
            FirstRunJitProfile.IsSafeMethod(inherited, game))
            throw new InvalidOperationException("Allowed a mod-owned reflected method");
        Reject(Method("Multiplayer.Serialization.PacketWriter", "Write").MakeGenericMethod(external));

        ExerciseMods(game, dependencies, external.Assembly, args.Length == 2);
        ExerciseCallEdges(game);
        int draws = 0;
        Task Draw() { draws++; return Task.CompletedTask; }
        if (CombatJitPlan.WaitCoveredAsync(() => true, () => draws < 1, Draw, 600).GetAwaiter().GetResult() != 1 ||
            CombatJitPlan.WaitCoveredAsync(() => draws < 3, () => true, Draw, 600).GetAwaiter().GetResult() != 2 ||
            CombatJitPlan.WaitCoveredAsync(() => true, () => true, Draw, 0).GetAwaiter().GetResult() != 0 || draws != 3)
            throw new InvalidOperationException("Wait survived reveal, publication or an exhausted deadline");
        var bash = Method("Models.Cards.Bash", "OnPlay");
        var bashBody = bash.GetCustomAttribute<AsyncStateMachineAttribute>().StateMachineType.GetMethod("MoveNext", Declared);
        var asyncCalls = new JitCallEdges(game).From(new(bash, bashBody)).Where(e => e.Target.Name == "GetStateMachineBox").ToArray();
        var hand = new CombatJitPlan(game, new());
        hand.QueueOwners(new() { Stock("Models.Cards.EchoForm") }, room: true);
        if (!hand.QueueDraw(bash.DeclaringType) || hand.QueueDraw(bash.DeclaringType) ||
            !hand.TryTake(out var drawn) || drawn.Handle != bash.MethodHandle)
            throw new InvalidOperationException("Draw did not promote the live card ahead of broad room work");
        var prepared = new HashSet<RuntimeMethodHandle> { drawn.Handle };
        while (hand.TryTake(out var job))
            if (!prepared.Add(job.Handle)) throw new InvalidOperationException("Duplicated hand/room call edge");
        if (!prepared.Contains(bashBody.MethodHandle) || !asyncCalls.Any(e => prepared.Contains(e.Target.MethodHandle)) ||
            hand.QueueDraw(bash.DeclaringType)) throw new InvalidOperationException("Missing continuation or repeated hand job");
        var veto = new CombatJitPlan(game, asyncCalls.Select(e => (e.Entry.Module, e.Entry.MetadataToken)).ToHashSet());
        veto.QueueDraw(bash.DeclaringType);
        while (veto.TryTake(out var job))
            if (asyncCalls.Any(e => e.Target.MethodHandle == job.Handle)) throw new InvalidOperationException("Ignored patched CoreLib builder");
        var plan = new CombatJitPlan(game, new());
        plan.Discover();
        var compat = typeof(Program).GetMethod(nameof(ForegroundOnly), Declared);
        plan.EnqueueCompat(compat);
        if (!plan.TryTake(out var firstCompat) || firstCompat.Handle != compat.MethodHandle)
            throw new InvalidOperationException("Compat JIT queue was placed behind core work");
        var startup = new HashSet<RuntimeMethodHandle>();
        while (plan.TryTake(out var job))
        {
            if (!startup.Add(job.Handle)) throw new InvalidOperationException("Startup duplicate");
            if (plan.StartupAttempts == CombatJitPlan.CoreStartupBudget)
            {
                foreach (string name in new[] { "NCardHighlight", "NCardHolderHitbox", "NSpriteAnimator", "NCardFlyVfx", "NCardTrail", "NEnemyTurnBanner" })
                    Hot(entries.Single(m => m.DeclaringType.Name == name && m.Name == "InvokeGodotClassMethod"));
                Hot(Method("Nodes.Cards.NCard", "HasGodotClassMethod"));
                Hot(Method("Models.CardModel", "get_HoverTips"));
                Hot(Method("HoverTips.IHoverTip", "RemoveDupes"));
                Hot(Method("Nodes.HoverTips.NHoverTipSet", "SetAlignmentForCardHolder"));
                Hot(Method("Nodes.Cards.Holders.NCardHolder", "CreateHoverTips"));
                Hot(Method("Nodes.Screens.CardSelection.NCardRewardSelectionScreen", "DisableCardsForShortTimeAfterOpening")
                    .GetCustomAttribute<AsyncStateMachineAttribute>().StateMachineType.GetMethod("MoveNext", Declared));
            }
        }
        if (plan.StartupAttempts != Math.Min(plan.StartupBudget, plan.Count) ||
            entries.Any(m => m.DeclaringType.Namespace?.StartsWith(Core + "Models.", StringComparison.Ordinal) == true && startup.Contains(m.MethodHandle)))
            throw new InvalidOperationException("Startup admitted cold content or lost budget");
        void Hot(MethodBase method)
        {
            if (!startup.Contains(method.MethodHandle)) throw new InvalidOperationException($"Not scheduled: {method.DeclaringType}.{method}");
        }
        foreach (string node in new[] { "Combat.NCombatUi", "Combat.NMouseCardPlay", "Cards.Holders.NHandCardHolder", "Cards.NCardGrid",
            "Screens.CardLibrary.NCardLibraryGrid", "Events.NAncientEventLayout", "CommonUi.NGlobalUi", "CommonUi.NTopBar",
            "Screens.Map.NMapPoint", "Vfx.NThoughtBubbleVfx", "Ftue.NCannotPlayCardFtue", "Screens.CardSelection.NDeckTransformSelectScreen",
            "Screens.CardSelection.NDeckCardSelectScreen", "Screens.CardSelection.NCardGridSelectionScreen", "Cards.Holders.NPreviewCardHolder",
            "Screens.CardSelection.NCardRewardSelectionScreen", "Screens.Shops.NMerchantInventory", "Rooms.NRestSiteRoom", "Rooms.NTreasureRoom",
            "Relics.NRelicInventoryHolder", "Vfx.NRelicFlashVfx", "Vfx.Forms.NEchoFormVfx" })
            Hot(Method("Nodes." + node, "InvokeGodotClassMethod"));
        foreach (var method in entries.Where(m => m.DeclaringType.Namespace == Core + "Nodes.Screens.GameOverScreen" &&
            !m.DeclaringType.IsNested && !FirstRunJitProfile.IsDispatcher(m))) Hot(method);
        Hot(Method("Nodes.Vfx.NThoughtBubbleVfx", "_Ready"));
        Hot(Method("Nodes.Vfx.NThoughtBubbleVfx", "AnimateThoughtBubble").GetCustomAttribute<AsyncStateMachineAttribute>().StateMachineType.GetMethod("MoveNext", Declared));
        Hot(Method("GameActions.ActionExecutor", "ExecuteActions"));
        foreach (var entry in new[] { Method("Rewards.CardReward", "OnSelect"), Method("Commands.CardSelectCmd", "FromDeckGeneric") })
        {
            Hot(entry);
            Hot(entry.GetCustomAttribute<AsyncStateMachineAttribute>().StateMachineType.GetMethod("MoveNext", Declared));
        }
        Hot(Method("Nodes.Vfx.NHitSparkVfx", "FlashAndFree"));
        var wrapper = Method("Models.CardModel", "OnPlayWrapper");
        var wrapperBody = wrapper.GetCustomAttribute<AsyncStateMachineAttribute>().StateMachineType.GetMethod("MoveNext", Declared);
        Hot(wrapperBody);
        foreach (var edge in new JitCallEdges(game).From(new(wrapper, wrapperBody)).Where(e => e.Target.Name == "GetStateMachineBox"))
            Hot(edge.Target);
        Hot(Method("Hooks.Hook", "BeforeAttack"));
        Hot(Method("Entities.Creatures.Creature", "DamageBlockInternal"));
        Hot(Method("Combat.CombatState", "CloneCard"));
        Hot(Method("Saves.Managers.RunHistorySaveManager", "SaveHistory"));
        Hot(Method("Saves.JsonSerializationUtility", "ToJson").MakeGenericMethod(Stock("Runs.RunHistory")));
        foreach (string area in new[] { "Combat", "Commands", "Hooks", "Runs.History", "Runs", "Map", "Saves", "Entities", "Rooms", "GameActions", "Rewards", "CardSelection", "Models" })
            if (!entries.Any(m => m.DeclaringType.Namespace.StartsWith(Core + area, StringComparison.Ordinal) && startup.Contains(m.MethodHandle)))
                throw new InvalidOperationException("Core startup starved: " + area);
        Console.WriteLine($"profile ok: entries={entries.Count} async={bodies.Count} startup={plan.StartupAttempts}/{plan.Count} {plan.Coverage}");

        // Learned priorities cannot override Harmony exclusions, including MoveNext.
        var patched = new HashSet<(Module, int)> {
            (game.ManifestModule, Method("Models.Cards.Bash", "OnPlay").MetadataToken),
            (game.ManifestModule, Method("Nodes.Cards.NCard", "InvokeGodotClassMethod").MetadataToken),
            (game.ManifestModule, Method("Nodes.Vfx.NHitSparkVfx", "InvokeGodotClassMethod").MetadataToken) };
        string directory = Directory.CreateTempSubdirectory("sts2-prejit-").FullName;
        try
        {
            string path = Path.Combine(directory, "jit.json");
            int slow = Method("Nodes.Cards.NCard", "Reload").MetadataToken;
            int fast = Method("Multiplayer.Serialization.PacketWriter", "get_BitPosition").MetadataToken;
            var patchedBody = Method("Models.Cards.Bash", "OnPlay").GetCustomAttribute<AsyncStateMachineAttribute>().StateMachineType.GetMethod("MoveNext", Declared);
            var cold = Method("Models.Cards.EchoForm", "OnPlay");
            var firstRun = new LearnedJitProfile(path, "current");
            if (firstRun.Load() != "missing" || !firstRun.Save(new[] { (30L << 32) | (uint)patched.First().Item2,
                (35L << 32) | (uint)patchedBody.MetadataToken, (25L << 32) | (uint)cold.MetadataToken,
                (2L << 32) | (uint)fast, (20L << 32) | (uint)slow, (1L << 32) | (uint)slow }))
                throw new InvalidOperationException("Cold launch did not persist misses");
            var stale = new LearnedJitProfile(path, "stale");
            stale.Load();
            if (stale.Cost(slow) != 0) throw new InvalidOperationException("Cross-context token leak");
            var learned = new LearnedJitProfile(path, "current");
            if (learned.Load() != "loaded" || learned.Cost(slow) != 20) throw new InvalidOperationException("Lost learning after restart");
            var filtered = new CombatJitPlan(game, patched);
            filtered.Discover(learned);
            if (!filtered.TryTake(out var learnedModel) || learnedModel.Handle != cold.MethodHandle ||
                !filtered.TryTake(out var first) || first.Token != slow ||
                !filtered.TryTake(out var second) || second.Token != fast || filtered.Patched == 0)
                throw new InvalidOperationException($"Incorrect learned priority/veto: {filtered.Count} planned, {filtered.Patched} vetoed");
            var id = game.ManifestModule.ModuleVersionId;
            int hint = bashBody.DeclaringType.MetadataToken;
            var prior = new LearnedJitProfile(path, "before", id);
            prior.Save(new[] { (60L << 32) | (uint)hint, (40L << 32) | (uint)slow });
            var same = new LearnedJitProfile(path, "before", id);
            same.Load();
            var fromHint = new CombatJitPlan(game, new());
            fromHint.Discover(same);
            if (!fromHint.TryTake(out var firstHint) || firstHint.Handle != bashBody.MethodHandle)
                throw new InvalidOperationException("Async helper miss did not promote its exact state machine");
            if (!ManagedRuntime.IsMono)
            {
                var replayPlan = new CombatJitPlan(game, new());
                replayPlan.Discover(same);
                replayPlan.EnqueueCompat(compat);
                var replaySet = new HashSet<RuntimeMethodHandle>();
                while (replayPlan.TryTake(out var replayJob))
                    if (!replaySet.Add(replayJob.Handle)) throw new InvalidOperationException("Replay charged a duplicate");
                if (!replaySet.IsSupersetOf(startup) || !replaySet.Contains(bashBody.MethodHandle) ||
                    !asyncCalls.Any(e => replaySet.Contains(e.Target.MethodHandle)) ||
                    replayPlan.TotalBudget - replayPlan.StartupBudget != plan.TotalBudget - plan.StartupBudget)
                    throw new InvalidOperationException("Learned async work displaced first-turn or room work");
            }
            var protectedPlan = new CombatJitPlan(game, patched);
            protectedPlan.Discover(same);
            while (protectedPlan.TryTake(out var job))
                if (job.Handle == bashBody.MethodHandle || asyncCalls.Any(e => job.Handle == e.Target.MethodHandle))
                    throw new InvalidOperationException("State hint bypassed the Harmony veto");
            var changed = new LearnedJitProfile(path, "after", id);
            changed.Load();
            var ranked = new CombatJitPlan(game, new());
            ranked.Discover(changed);
            if (!ranked.TryTake(out var core) || core.Token != slow || changed.Count != 0)
                throw new InvalidOperationException("Same-game ranking lost or retained stale samples");
            while (ranked.TryTake(out var job))
                if (job.Handle == bashBody.MethodHandle) throw new InvalidOperationException("Stale mod context admitted cold content");
            var otherGame = new LearnedJitProfile(path, "before", Guid.Empty);
            otherGame.Load();
            if (otherGame.Count != 0) throw new InvalidOperationException("Ranked tokens from another DLL");
            if (args.Length == 2 || !ManagedRuntime.IsMono) ExerciseCompiler(game, patched, path);
        }
        finally { Directory.Delete(directory, true); }
        return 0;
    }

    private static void Join(CombatJitPlan.Workers workers)
    {
        if (workers.First?.Join(TimeSpan.FromSeconds(60)) == false || workers.Second?.Join(TimeSpan.FromSeconds(60)) == false)
            throw new TimeoutException("JIT workers did not finish");
    }

    private static int _initializations, _initThread;
    private sealed class Probe
    {
        static Probe() { _initializations++; _initThread = Environment.CurrentManagedThreadId; }
        public Probe() { }
        [MethodImpl(MethodImplOptions.NoInlining)]
        public static int Read() => FieldOwner.Value + Aggressive.Read();
    }
    private static class FieldOwner
    {
        public static readonly int Value = ++_initializations;
    }
    private static class Aggressive
    {
        static Aggressive() => _initializations++;
        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public static int Read() => _initializations;
    }
    private sealed class FailedProbe
    {
        static FailedProbe() => throw new InvalidOperationException("Initialization rejected");
        [MethodImpl(MethodImplOptions.NoInlining)]
        public static int Read() => 42;
    }
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int InvokeProbe() => Probe.Read();
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int InvokeFailed() => FailedProbe.Read();
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static int ForegroundOnly() => _initializations;
    private static async Task AsyncProbe() => await Task.Yield();

    private static void ExerciseCompiler(Assembly game, HashSet<(Module, int)> patched, string path)
    {
        if (!CombatJitPlan.Supported()) throw new InvalidOperationException("Missing JIT backend");
        var method = typeof(Probe).GetMethod("Read").MethodHandle;
        var profile = new LearnedJitProfile(path, "sample");
        if (ManagedRuntime.IsMono) profile.Begin(method);
        bool ok = false;
        var thread = new Thread(() =>
        {
            ok = CombatJitPlan.Compile(method) && CombatJitPlan.Compile(method) &&
                CombatJitPlan.Compile(typeof(Probe).GetConstructors()[0].MethodHandle) &&
                CombatJitPlan.Compile(typeof(FailedProbe).GetMethod("Read").MethodHandle) &&
                !FirstRunJitProfile.HasManagedBody(typeof(Probe).TypeInitializer) &&
                (!ManagedRuntime.IsMono || !CombatJitPlan.Compile(typeof(Probe).TypeInitializer.MethodHandle));
        });
        thread.Start();
        thread.Join();
        if (!ok || _initializations != 0) throw new InvalidOperationException("Background JIT ran an initializer");
        if (InvokeProbe() != 5 || _initializations != 3 || _initThread != Environment.CurrentManagedThreadId || InvokeProbe() != 5)
            throw new InvalidOperationException("Lazy initialization did not run once on first use");
        try { InvokeFailed(); throw new InvalidOperationException("Suppressed failing initializer"); }
        catch (TypeInitializationException e) when (e.InnerException is InvalidOperationException) { }
        if (ManagedRuntime.IsMono) CheckMonoSamples(profile, path);
        var plan = ManagedRuntime.IsMono ? new CombatJitPlan(game, patched)
            : new CombatJitPlan(game, patched, null, CombatJitPlan.CoreStartupBudget, CombatJitPlan.CoreTotalBudget);
        RunWorkers(game, plan, patched);
        ExerciseWorkerFailures(game);
    }

    private static void CheckMonoSamples(LearnedJitProfile profile, string path)
    {
        var foreground = typeof(Program).GetMethod(nameof(ForegroundOnly), Declared);
        _ = foreground.MethodHandle.GetFunctionPointer();
        var asyncState = typeof(Program).GetMethod(nameof(AsyncProbe), Declared)
            .GetCustomAttribute<AsyncStateMachineAttribute>().StateMachineType;
        _ = typeof(AsyncTaskMethodBuilder).GetMethod("Start").MakeGenericMethod(asyncState).MethodHandle.GetFunctionPointer();
        // The persistence helper is part of this same test assembly. Its first
        // invocation can itself produce samples, unlike the separate game DLL.
        int count = profile.Drain();
        if (profile.Drain() != 0) throw new InvalidOperationException("JIT samples replayed after draining");
        profile.Save(count);
        int cold = profile.Cost(foreground.MetadataToken), warm = profile.Cost(typeof(Probe).GetMethod("Read").MetadataToken);
        if (asyncState.IsValueType && profile.Cost(asyncState.MetadataToken) <= 0)
            throw new InvalidOperationException("Missing foreground CoreLib specialization hint");
        if (cold == 0 || warm != 0)
            throw new InvalidOperationException($"JIT sampling did not isolate main-thread misses: {count} samples cold={cold} warm={warm}");

        var replay = new LearnedJitProfile(path, "sample");
        if (replay.Load() != "loaded" || replay.Cost(foreground.MetadataToken) != cold)
            throw new InvalidOperationException("Native miss failed to round trip");
    }

    private static void RunWorkers(Assembly game, CombatJitPlan plan, HashSet<(Module, int)> patched)
    {
        plan.Discover();
        var workers = plan.StartBackground();
        int requested = 0;
        foreach (var type in game.GetTypes().Where(t => t.Namespace == Core + "Models.Cards" && t.TypeInitializer == null))
        {
            var play = type.GetMethod("OnPlay", Declared);
            if (play == null || patched.Contains((play.Module, play.MetadataToken)) || !FirstRunJitProfile.IsSafeMethod(play, game)) continue;
            if (play.MethodHandle.GetFunctionPointer() == IntPtr.Zero) throw new InvalidOperationException("Null foreground entry");
            requested++;
        }
        Join(workers);
        int startup = plan.BackgroundAttempted;
        if (requested == 0 || plan.Busy || startup != plan.StartupBudget || plan.BackgroundCompiled != startup)
            throw new InvalidOperationException($"Concurrent JIT failed: attempted={startup}, compiled={plan.BackgroundCompiled}");
        var room = new HashSet<Type> { game.GetType(Core + "Models.Cards.Bash", true),
            game.GetType(Core + "Models.Powers.ShrinkPower", true), game.GetType(Core + "Models.Orbs.LightningOrb", true) };
        var start = Stopwatch.GetTimestamp();
        var resumed = plan.EnqueueOwners(room, true);
        double roomMs = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        Join(resumed);
        int targeted = plan.BackgroundAttempted - startup;
        if (targeted <= 0 || targeted > CombatJitPlan.RoomBudget || plan.ScannedOwners != room.Count)
            throw new InvalidOperationException("Room selection failed after startup exhausted");
        for (int i = 0; i < 6; i++)
            if (plan.EnqueueOwners(room, true).Count != 0) throw new InvalidOperationException("Room owner rescanned");
        var pool = game.GetTypes().Where(t => t.Namespace == Core + "Models.Cards" && !t.IsNested).Take(124).ToHashSet();
        start = Stopwatch.GetTimestamp();
        var poolWorkers = plan.EnqueueOwners(pool, false);
        double poolMs = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        Join(poolWorkers);
        int broad = plan.BackgroundAttempted - startup - targeted;
        if (broad != CombatJitPlan.PoolBudget || plan.BackgroundCompiled != plan.BackgroundAttempted)
            throw new InvalidOperationException($"Pool budget or compile failed: {broad}, compiled={plan.BackgroundCompiled}");
        var cap = new CombatJitPlan(game, patched, startupBudget: 128, totalBudget: 512);
        cap.Discover();
        var first = cap.StartBackground();
        var during = cap.EnqueueOwners(pool, false);
        var last = cap.EnqueueOwners(room, true);
        Join(first); Join(during); Join(last);
        if (cap.BackgroundAttempted != cap.TotalBudget || cap.BackgroundCompiled != cap.TotalBudget || cap.ScannedOwners != 0 ||
            cap.TryTake(out _) || cap.EnqueueOwners(pool, false).Count != 0 || cap.StartBackground().Count != 0)
            throw new InvalidOperationException("Concurrent ceiling leaked pending work or owner state");
        Console.WriteLine($"{(ManagedRuntime.IsMono ? "Mono" : "CoreCLR")} JIT ok: foreground={requested}, startup={startup}, room={targeted}, pool={broad}, cap={cap.BackgroundAttempted}/{cap.TotalBudget}, room_submit_ms={roomMs:F3}, pool_submit_ms={poolMs:F3}");
    }
}
