using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace STS2Mobile.Patches;

// Filled from the loader on the game thread, then shared read-only. Never
// enumerate the types of a mod, including its extra DLLs.
internal sealed class JitModScope
{
    private readonly HashSet<Assembly> _assemblies = new();

    internal void Add(Assembly assembly)
    {
        if (assembly == null || assembly.IsDynamic || assembly.IsCollectible ||
            assembly == typeof(JitModScope).Assembly) return;
        string name = assembly.GetName().Name;
        if (!string.Equals(name, "sts2", StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(name, "STS2Mobile", StringComparison.OrdinalIgnoreCase)) _assemblies.Add(assembly);
    }

    internal bool Contains(Assembly assembly) => _assemblies.Contains(assembly);

    internal Dictionary<Guid, Module> ObserverModules()
    {
        var modules = new Dictionary<Guid, Module>(_assemblies.Count);
        foreach (var assembly in _assemblies)
        {
            var module = assembly.ManifestModule;
            var id = module.ModuleVersionId;
            // Harmony's serialized key does not identify a load context.
            if (!modules.TryAdd(id, module)) modules[id] = null;
        }
        return modules;
    }
}

internal sealed class FirstRunJitProfile
{
    private const string Core = "MegaCrit.Sts2.Core.";
    private const BindingFlags Declared = BindingFlags.DeclaredOnly | BindingFlags.Instance |
        BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic;

    internal static bool IsGame(Assembly assembly) => assembly != null && !assembly.IsDynamic &&
        string.Equals(assembly.GetName().Name, "sts2", StringComparison.Ordinal);

    private static bool IsGameplayType(Type type, Module module)
    {
        if (type == null || type.Module != module || type.ContainsGenericParameters ||
            type.Namespace is not string ns || !ns.StartsWith(Core, StringComparison.OrdinalIgnoreCase))
            return false;

        for (Type owner = type; owner != null; owner = owner.DeclaringType)
            if (owner.Name.Contains("AutoSlay", StringComparison.OrdinalIgnoreCase)) return false;

        // The shipped TopBar namespace spells the prefix "MegaCrit.sts2".
        ReadOnlySpan<char> path = ns.AsSpan(Core.Length);
        int dot = path.IndexOf('.');
        ReadOnlySpan<char> root = dot < 0 ? path : path[..dot];
        if (root is not ("Combat" or "Commands" or "Hooks" or "GameActions" or "Entities" or "Models" or
            "Saves" or "Multiplayer" or "Replay" or "Runs" or "Nodes" or "RichTextTags" or "Rooms" or
            "MonsterMoves" or "Rewards" or "CardSelection" or "Factories" or "ValueProps" or "Map" or
            "Events" or "HoverTips" or "Animation" or "Helpers" or "Odds" or "Random" or "Unlocks"))
            return false;
        while (dot >= 0)
        {
            path = path[(dot + 1)..];
            dot = path.IndexOf('.');
            ReadOnlySpan<char> segment = dot < 0 ? path : path[..dot];
            if (segment is "Debug" or "Test" or "Tests" or "Mock" or "Mocks" or "AutoSlay" or "Mod" or "Mods" or "Modding")
                return false;
        }
        return true;
    }

    internal static bool IsDispatcher(MethodBase method) => method?.Name is
        "InvokeGodotClassMethod" or "InvokeGodotClassStaticMethod" or "HasGodotClassMethod" or
        "SetGodotClassPropertyValue" or "GetGodotClassPropertyValue" or
        "RaiseGodotClassSignalCallbacks" or "HasGodotClassSignal";

    private static bool IsStockArgument(Type type, Module module) =>
        type != null && !type.IsAbstract && !type.IsGenericType && !type.HasElementType && !type.IsByRefLike &&
        !type.Name.StartsWith('<') && IsGameplayType(type, module);


    // A cold declaring type is valid; its initializer is never a warmup candidate.
    internal static bool HasManagedBody(MethodBase method)
    {
        // Mono may return a wrapper instead of the requested IL body for
        // synchronized methods and unmanaged entry points.
        const MethodImplAttributes unsupported = MethodImplAttributes.CodeTypeMask | MethodImplAttributes.Unmanaged |
            MethodImplAttributes.InternalCall | MethodImplAttributes.ForwardRef | MethodImplAttributes.Synchronized;
        return !method.IsAbstract && method.Name != ".cctor" &&
            (method.Attributes & MethodAttributes.PinvokeImpl) == 0 &&
            (method.GetMethodImplementationFlags() & unsupported) == 0 &&
            !method.IsDefined(typeof(UnmanagedCallersOnlyAttribute), false) && method.GetMethodBody() != null;
    }

    internal static bool IsSafeMethod(MethodBase method, Assembly assembly) =>
        IsGame(assembly) && IsSafeMethod(method, assembly.ManifestModule);

    internal static bool IsSafeMethod(MethodBase method, Module module)
    {
        if (method == null || method.Module != module || method.ReflectedType != method.DeclaringType ||
            method.ContainsGenericParameters || !IsGameplayType(method.DeclaringType, module)) return false;
        if (method.DeclaringType.IsConstructedGenericType)
            foreach (Type argument in method.DeclaringType.GetGenericArguments())
                if (!IsStockArgument(argument, module)) return false;
        if (method.IsGenericMethod)
            foreach (Type argument in method.GetGenericArguments())
                if (!IsStockArgument(argument, module)) return false;
        return HasManagedBody(method);
    }

    internal readonly record struct Candidate(MethodBase Entry, MethodBase Target);
    private readonly record struct GenericCall(MethodInfo Method, Type State);
    private readonly Module _module;
    private readonly JitModScope _mods;
    private readonly Dictionary<Type, List<GenericCall>> _families = new();
    private readonly Dictionary<Type, MethodInfo[]> _hosts = new();
    private readonly Type _pool, _poolable;

    // One catalogue per plan. Cache both the ordinary host methods and the
    // exact open definitions: selecting a card must never enumerate Hook again.
    internal FirstRunJitProfile(Assembly assembly, JitModScope mods = null)
    {
        if (!IsGame(assembly)) throw new ArgumentException("Expected the stock game assembly", nameof(assembly));
        _module = assembly.ManifestModule;
        _mods = mods;
        _pool = assembly.GetType(Core + "Nodes.Pooling.NodePool`1");
        _poolable = assembly.GetType(Core + "Nodes.Pooling.IPoolable");
        foreach (string path in new[] { "Commands.PowerCmd", "Commands.OrbCmd", "Entities.Creatures.Creature",
            "Hooks.Hook", "Multiplayer.Serialization.PacketWriter", "Multiplayer.Serialization.PacketReader",
            "Nodes.Pooling.NodePool", "Saves.JsonSerializationUtility" })
        {
            if (assembly.GetType(Core + path) is not { } host) continue;
            var methods = host.GetMethods(Declared);
            _hosts.Add(host, methods);
            foreach (MethodInfo method in methods)
            {
                if (!method.IsGenericMethodDefinition || method.GetGenericArguments() is not [Type parameter] ||
                    !HasManagedBody(method)) continue;
                var call = new GenericCall(method, AsyncState(method));
                Type family = ClosureFamily(method);
                if (path == "Nodes.Pooling.NodePool" && method.Name is "Get" or "Free") family = _poolable;
                if (path == "Hooks.Hook" && parameter.GetGenericParameterConstraints() is [Type constraint] &&
                    constraint.Module == _module && constraint.FullName != Core + "Models.AbstractModel") family = constraint;
                if (path == "Saves.JsonSerializationUtility" && method.Name is "ToJson" or "GetTypeInfo")
                {
                    Register(assembly.GetType(Core + "Runs.RunHistory"), call);
                    Register(assembly.GetType(Core + "Saves.SerializableRun"), call);
                }
                Register(family, call);
            }
        }
    }

    private void Register(Type family, GenericCall call)
    {
        if (family == null) return;
        if (!_families.TryGetValue(family, out var calls)) _families.Add(family, calls = new());
        calls.Add(call);
    }

    private static Type ClosureFamily(MethodInfo definition)
    {
        string expected = (definition.DeclaringType.FullName, definition.Name) switch
        {
            (Core + "Commands.PowerCmd", "Apply") or
            (Core + "Entities.Creatures.Creature", "HasPower" or "GetPower" or "GetPowerAmount") => Core + "Models.PowerModel",
            (Core + "Commands.OrbCmd", "Channel") => Core + "Models.OrbModel",
            (Core + "Multiplayer.Serialization.PacketWriter", "Write" or "WriteList") or
            (Core + "Multiplayer.Serialization.PacketReader", "Read" or "ReadList") =>
                Core + "Multiplayer.Serialization.IPacketSerializable",
            _ => null,
        };
        if (expected == null || definition.GetGenericArguments() is not [Type parameter] ||
            parameter.GetGenericParameterConstraints() is not [Type family] ||
            family.Module != definition.Module || family.FullName != expected) return null;
        return family;
    }


    // Restrict UI by stock node name, not a guessed namespace (e.g. NGlobalUi
    // lives in CommonUi). Non-UI families include descendants such as Runs.History.
    internal static bool IsCoreType(Type type)
    {
        if (type == null || type.Namespace is not string ns || !ns.StartsWith(Core, StringComparison.OrdinalIgnoreCase)) return false;
        var path = ns.AsSpan(Core.Length);
        int dot = path.IndexOf('.');
        var root = dot < 0 ? path : path[..dot];
        if (root is "Combat" or "Commands" or "Hooks" or "Runs" or "Map" or "Saves" or "Entities" or
            "Rooms" or "GameActions" or "Rewards" or "CardSelection") return true;
        if (path is "Models") return type.IsAbstract && !type.IsSealed;
        if (path is "HoverTips") return type.Name is "IHoverTip" or "HoverTip" or "HoverTipFactory";
        if (path is "Multiplayer.Serialization") return type.Name is "PacketWriter" or "PacketReader";
        if (root is not "Nodes") return false;
        return path.StartsWith("Nodes.Screens.GameOverScreen", StringComparison.Ordinal) || type.Name is
            "NHitSparkVfx" or "NDamageNumVfx" or "NBigSlashVfx" or "NFireBurstVfx" or "NShivThrowVfx" or
            "NPlayerTurnBanner" or "NCombatStartBanner" or "NEnemyTurnBanner" or "NBlockVfx" or
            "NCardHolderHitbox" or "NCardHighlight" or "NSpriteAnimator" or "NBlockSparkVfx" or
            "NCardFlyVfx" or "NCardTrail" or "NEndTurnButton" or "NCardPlayQueue" or "NHealthBar" or
            "NGame" or "NRun" or "NGlobalUi" or "NTopBar" or "NActBanner" or "NMainMenu" or
            "NSingleplayerSubmenu" or "NCharacterSelectScreen" or "NCombatUi" or "NCard" or "NCardGrid" or
            "NCardHolder" or "NHandCardHolder" or "NGridCardHolder" or "NCardPlay" or "NMouseCardPlay" or "NControllerCardPlay" or
            "NCreature" or "NEnergyCounter" or "NIntent" or "NPlayerHand" or "NPower" or "NOrb" or "NOrbManager" or
            "NHoverTipSet" or "NHoverTipCardContainer" or "NConfirmButton" or "NCardRareGlow" or "NCardUncommonGlow" or
            "NMapScreen" or "NMapPoint" or "NMapRoom" or "NCombatRoom" or "NEventRoom" or
            "NAncientEventLayout" or "NMerchantRoom" or "NMerchantInventory" or "NMerchantSlot" or "NRestSiteRoom" or
            "NRestSiteButton" or "NTreasureRoom" or "NTreasureRoomRelicCollection" or "NTreasureRoomRelicHolder" or
            "NRewardButton" or "NRewardsScreen" or "NCardRewardSelectionScreen" or "NCardRewardAlternativeButton" or
            "NDeckCardSelectScreen" or "NCardGridSelectionScreen" or "NPreviewCardHolder" or "NOverlayStack" or
            "NDeckTransformSelectScreen" or "NCardLibrary" or "NCardLibraryGrid" or "NRelicInventoryHolder" or
            "NRelicFlashVfx" or "NThoughtBubbleVfx" or "NSpeechBubbleVfx" or "NMonsterDeathVfx" or "NEchoFormVfx" or
            "NCannotPlayCardFtue" or "NCombatRewardFtue" or "NPowerCardFtue" or "NRelicRewardFtue" or
            "NMerchantFtue" or "NRestSiteFtue" or "NObtainPotionFtue";
    }

    // These owners participate in the first hand, attack or turn regardless of
    // character. Expand their actual call sites, not every method of every card.
    internal static bool FirstTurn(MethodBase entry) => FirstTurnOwner(entry.DeclaringType);

    private static bool FirstTurnOwner(Type owner) => owner.Name is
        "ActionExecutor" or "PlayCardAction" or "CardModel" or "CardPileCmd" or "CardCmd" or
        "AttackCommand" or "DamageCmd" or "CreatureCmd" or "Creature" or "CombatManager" or
        "CombatState" or "NPlayerHand" or "NCardPlay" or "NMouseCardPlay" or "NCard" or
        "NHandCardHolder" or "NCreature" or "NHitSparkVfx" or "NDamageNumVfx" or "Hook" or
        // First draw, block, discard and enemy turn run these through Godot,
        // not necessarily through an IL call on a stock first-turn owner.
        "NCardHolderHitbox" or "NCardHighlight" or "NSpriteAnimator" or "NBlockSparkVfx" or
        "NCardFlyVfx" or "NCardTrail" or "NEnemyTurnBanner" or "NEndTurnButton" or "NCardPlayQueue";

    internal static bool CombatObserverTarget(MethodBase method, Module game)
    {
        Type owner = method.DeclaringType;
        if (!IsGameplayType(owner, game) || method.IsSpecialName) return false;
        ReadOnlySpan<char> name = method.Name;
        if (name is nameof(IAsyncStateMachine.MoveNext) && IsState(owner))
        {
            // A patch can observe the generated body rather than its factory.
            // A name is only a selection hint; never use it to resolve a token.
            name = owner.Name;
            int end = name.IndexOf('>');
            if (end <= 1 || name[0] != '<') return false;
            name = name[1..end];
            owner = owner.DeclaringType;
        }
        if (owner == null || owner.IsNested) return false;
        if (owner.FullName == Core + "Hooks.Hook")
            return name is "BeforeCombatStart" or "AfterCreatureAddedToCombat" or "BeforeHandDraw" or
                "AfterCardDrawn" or "AfterCardChangedPiles" or "AfterCardDiscarded" or "BeforeCardPlayed" or
                "AfterCardPlayed" or "BeforeAttack" or "AfterAttack" or "AfterDamageGiven" or "AfterDamageReceived" or
                "BeforeBlockGained" or "AfterBlockGained" or "AfterBlockCleared" or "AfterCurrentHpChanged" or
                "AfterSideTurnStart" or "AfterSideTurnEnd" or "AfterEnergyReset" or "AfterEnergySpent";
        return FirstTurnOwner(owner) || owner.Name is "NCombatUi" or "NCombatRoom" or "NHealthBar" or "NCardHolder";
    }

    // Only stock selectors and the few asynchronous producers that actually
    // push them. In particular, never invoke reward generation to prepare UI.
    internal static bool OpensSelection(MethodBase entry) => (entry.DeclaringType.Name, entry.Name) switch
    {
        ("CardReward", "OnSelect") or ("Reward", "SelectUnsynchronized") or ("NRewardButton", "GetReward") or
        ("CardRewardAlternative", "Generate") or
        ("NCardRewardSelectionScreen", "OptionSelected" or "AfterOverlayOpened" or "DisableCardsForShortTimeAfterOpening") or
        ("CardSelectCmd", "FromDeckForRemoval" or "FromDeckGeneric") or ("MerchantEntry", "OnTryPurchaseUnsynchronized") or
        ("MerchantCardRemovalEntry", "DoCardRemoval" or "OnTryPurchaseInternal") or
        ("NCardGridSelectionScreen", "CardsSelected") or ("NOverlayStack", "Push") => true,
        _ => false
    };

    // Order by the entry, so its MoveNext is never demoted to a cold nested type.
    internal static int Priority(MethodBase entry)
    {
        Type owner = entry.DeclaringType;
        string ns = owner.Namespace;
        if (ns is Core + "Nodes.Screens.GameOverScreen" or Core + "Runs.History" ||
            owner.Name is "RunHistory" or "RunHistoryPlayer" or "RunHistoryUtilities" or "RunHistorySaveManager" or
                "ScoreUtility" or "JsonSerializationUtility" or "NThoughtBubbleVfx" or "NCannotPlayCardFtue" or "NMonsterDeathVfx") return 1;
        if (FirstTurn(entry) && !entry.IsSpecialName) return 1;
        // A tap pins the card and builds its tips before the next draw. Compile
        // the formatting and placement paths, never evaluate a live card's tips.
        if (owner.Name == "CardModel" && entry.Name == "get_HoverTips" ||
            owner.Name == "NCardHolder" && entry.Name is "CreateHoverTips" or "DoCardHoverEffects" ||
            (!entry.IsSpecialName || entry.IsConstructor) && (ns == Core + "HoverTips" ||
                owner.Name is "NHoverTipSet" or "NHoverTipCardContainer" or "NCardRewardAlternativeButton" or
                    "NConfirmButton" or "NCardRareGlow" or "NCardUncommonGlow")) return 1;
        if (owner.Name is "NDeckCardSelectScreen" or "NCardGridSelectionScreen" or "NCardRewardSelectionScreen" or "NGridCardHolder" or "NCardGrid" &&
            entry.Name is "InitGrid" or "UpdateGridPositions" or "UpdateGridNavigation" or "ConnectSignalsAndInitGrid" or
                "SetCards" or "RefreshOptions" or "ShowScreen" or "SetIsPreviewingUpgrade" or "UpdateCardModel") return 2;
        if (entry.Name is "_Ready" or "Create" or "CreateInternal" or "InvokeGodotClassMethod" or
            "GetGodotClassPropertyValue" or "SetGodotClassPropertyValue" || entry.IsConstructor && ns.StartsWith(Core + "Nodes", StringComparison.OrdinalIgnoreCase)) return 2;
        if (ns == Core + "CardSelection" || entry.Name is "get_Energy" or "get_Cost" or "get_CombatState" or "get_Owner") return 3;
        if (entry.IsSpecialName && !entry.IsConstructor) return 6;
        if (ns is Core + "Combat" or Core + "Commands" or Core + "Hooks" or Core + "Runs" or Core + "Rooms" or
            Core + "Map" or Core + "GameActions" or Core + "CardSelection" or Core + "Rewards" ||
            owner.Name is "Creature" or "Player" or "CardModel" or "NPlayerHand" or "NCard" or "NCombatUi" or "NMouseCardPlay" or "RunSaveManager") return 3;
        if (owner.IsNested || entry.Name.StartsWith('<')) return 5;
        return 4;
    }

    private static Type AsyncState(MethodInfo method) =>
        method.GetCustomAttribute<AsyncStateMachineAttribute>(false)?.StateMachineType ??
        method.GetCustomAttribute<IteratorStateMachineAttribute>(false)?.StateMachineType;

    // CustomAttributeData reads the compiler's Type argument without running
    // constructors (including unrelated, user-defined attributes on a mod).
    private static Type ModState(MethodInfo method)
    {
        foreach (var data in method.CustomAttributes)
            if ((data.AttributeType == typeof(AsyncStateMachineAttribute) ||
                 data.AttributeType == typeof(IteratorStateMachineAttribute) ||
                 data.AttributeType == typeof(AsyncIteratorStateMachineAttribute)) &&
                data.ConstructorArguments.Count == 1 && data.ConstructorArguments[0].Value is Type state) return state;
        return null;
    }

    private static MethodInfo StateBody(MethodInfo entry, Type state)
    {
        if (state == null || state.Module != entry.Module) return null;
        var owner = entry.DeclaringType;
        if (owner.IsConstructedGenericType)
        {
            if (state.DeclaringType != owner.GetGenericTypeDefinition() || !state.IsGenericTypeDefinition ||
                state.GetGenericArguments().Length != owner.GetGenericArguments().Length) return null;
            state = state.MakeGenericType(owner.GetGenericArguments());
        }
        else if (state.DeclaringType != owner) return null;
        else if (entry.IsGenericMethod)
        {
            if (!state.IsGenericTypeDefinition || state.GetGenericArguments().Length != 1) return null;
            state = state.MakeGenericType(entry.GetGenericArguments());
        }
        if (state.ContainsGenericParameters ||
            (!typeof(IAsyncStateMachine).IsAssignableFrom(state) && !typeof(IEnumerator).IsAssignableFrom(state))) return null;
        return state.GetMethod("MoveNext", Declared, null, Type.EmptyTypes, null);
    }

    private static bool IsState(Type type) => typeof(IAsyncStateMachine).IsAssignableFrom(type) || typeof(IEnumerator).IsAssignableFrom(type);

    // Keep the owner's IL separate from the code we may compile on its behalf.
    // In particular PowerCmd.Apply<T>.MoveNext is not an ability used by T.
    internal static IEnumerable<MethodInfo> MetadataBodies(Type owner)
    {
        bool all = false;
        for (Type parent = owner.BaseType; parent != null && parent.Module == owner.Module; parent = parent.BaseType)
            if (parent.FullName is Core + "Models.MonsterModel" or Core + "Models.RelicModel") { all = true; break; }
        foreach (var method in owner.GetMethods(Declared))
        {
            if ((!all && method.Name is not ("OnPlay" or "OnUse")) || method.IsAbstract || method.ContainsGenericParameters) continue;
            yield return StateBody(method, AsyncState(method)) ?? method;
        }
    }

    private IEnumerable<Candidate> DeclaredMethods(Type owner, bool startup, bool mod = false)
    {
        foreach (var ctor in owner.GetConstructors(Declared & ~BindingFlags.Static))
            if (HasManagedBody(ctor)) yield return new(ctor, ctor);
        if (!_hosts.TryGetValue(owner, out var methods)) methods = owner.GetMethods(Declared);
        foreach (var method in methods)
        {
            if (method.ContainsGenericParameters || method.Name == nameof(IAsyncStateMachine.MoveNext)) continue;
            if (startup)
            {
                if (IsDispatcher(method) && method.Name is not ("InvokeGodotClassMethod" or "GetGodotClassPropertyValue" or "SetGodotClassPropertyValue") &&
                    !(FirstTurnOwner(owner) && method.Name is "HasGodotClassMethod" or "RaiseGodotClassSignalCallbacks")) continue;
                if (owner.Name == "MegaCritSerializerContext" && !method.Name.Contains("RunHistory", StringComparison.Ordinal) &&
                    !method.Name.Contains("SerializableRun", StringComparison.Ordinal) && method.Name != "GetTypeInfo") continue;
            }
            if (!HasManagedBody(method)) continue;
            yield return new(method, method);
            if (StateBody(method, mod ? ModState(method) : AsyncState(method)) is { IsStatic: false } body &&
                (mod ? !body.ContainsGenericParameters && HasManagedBody(body) : IsSafeMethod(body, _module)))
                yield return new(method, body);
        }
    }

    // Mono's RuntimeType inherits MemberInfo.IsCollectible (always true).
    // Check the actual assemblies, including a closed model's type arguments.
    private static bool StableType(Type type)
    {
        while (type.HasElementType) type = type.GetElementType();
        if (type.Assembly.IsCollectible || type.Assembly.IsDynamic) return false;
        if (type.IsConstructedGenericType)
            foreach (var argument in type.GetGenericArguments())
                if (!StableType(argument)) return false;
        return true;
    }

    internal static bool UnavailableObserver(Exception error) => error is ArgumentException or InvalidOperationException or
        BadImageFormatException or TypeLoadException or MissingMemberException or NotSupportedException or
        CustomAttributeFormatException or AmbiguousMatchException or System.IO.FileNotFoundException or System.IO.FileLoadException;

    // A Harmony factory can be registered instead of the real callback. Never
    // follow it, a runtime-generated wrapper, an open generic or an orphan state.
    internal IEnumerable<Candidate> ObserverMethods(MethodInfo method, bool callback)
    {
        if (method?.DeclaringType is not { } owner || _mods?.Contains(owner.Assembly) != true ||
            owner != method.ReflectedType || owner.IsGenericType || method.IsGenericMethod || IsState(owner) ||
            method.Name == nameof(IAsyncStateMachine.MoveNext) ||
            (callback && !method.IsStatic) || typeof(MethodBase).IsAssignableFrom(method.ReturnType) ||
            !HasManagedBody(method)) yield break;
        yield return new(method, method);
        if (StateBody(method, ModState(method)) is { IsStatic: false, ContainsGenericParameters: false } body && HasManagedBody(body))
            yield return new(method, body);
    }

    // Event-driven first-use work is often not a Harmony callback. These are
    // owners observed on the game thread at the first play, not tokens from a
    // particular DLL. Resolve only these names in the loaded module.
    internal static IEnumerable<MethodInfo> FirstPlayMethods(Module module)
    {
        string[] owners = module.Assembly.GetName().Name switch
        {
            "RandomForeseer" => [
                "RandomForeseer.InCombat.Simulation.CombatPredictionSimulator",
                "RandomForeseer.InCombat.Mirrors.HookMirrors",
                "RandomForeseer.InCombat.Nodes.NCombatPredictionDamageIndicator",
                "RandomForeseer.InCombat.Projection.CombatPredictionProjector",
                "RandomForeseer.InCombat.Mirrors.Hooks.Damage.ModifyDamageMirrors",
                "RandomForeseer.InCombat.Mirrors.Hooks.TurnEnd.AfterSideTurnEndMirrors",
                "RandomForeseer.InCombat.Mirrors.Hooks.TurnEnd.BeforeSideTurnEndMirrors",
                "RandomForeseer.InCombat.Mirrors.Hooks.Damage.AfterDamageReceivedMirrors",
                "RandomForeseer.InCombat.Mirrors.Hooks.Damage.ModifyHpLostMirrors",
                "RandomForeseer.InCombat.Simulation.CombatPredictionState",
                "RandomForeseer.InCombat.UI.DamagePredictionHealthBarForecast",
                "RandomForeseer.InCombat.UI.CombatPredictionDisplay",
                "RandomForeseer.InCombat.UI.CombatPredictionOverlay"],
            "KikiMAIster" => [
                "KikiMAIster.Patches.BlockAlternatives", "KikiMAIster.Patches.BlockAlternatives+Arrows",
                "KikiMAIster.Patches.BlockAndPowerPatches", "KikiMAIster.Patches.DamagePatches",
                "KikiMAIster.Core.StatsEngine", "KikiMAIster.PlayLog"],
            _ => Array.Empty<string>()
        };
        foreach (string name in owners)
        {
            MethodInfo[] methods;
            try
            {
                var owner = module.GetType(name);
                if (owner?.Module != module || owner.IsGenericType || IsState(owner)) continue;
                methods = owner.GetMethods(Declared);
            }
            catch (Exception error) when (UnavailableObserver(error)) { continue; }
            foreach (var method in methods)
                if (!method.IsSpecialName) yield return method;
        }
    }

    private bool IsModModel(Type owner)
    {
        if (_mods?.Contains(owner.Assembly) != true || owner.IsAbstract || owner.ContainsGenericParameters ||
            IsState(owner) || (owner.IsConstructedGenericType && !StableType(owner))) return false;
        for (var parent = owner.BaseType; parent != null; parent = parent.BaseType)
            if (parent.Module == _module && parent.Namespace == Core + "Models" && parent.Name is
                "CharacterModel" or "CardModel" or "RelicModel" or "PotionModel" or "OrbModel" or "PowerModel" or
                "AfflictionModel" or "EnchantmentModel" or "MonsterModel" or "EncounterModel") return true;
        return false;
    }

    internal IEnumerable<Candidate> MethodsForOwner(Type owner, bool startup = false)
    {
        if (owner != null && owner.Module != _module)
        {
            if (!startup && IsModModel(owner))
                foreach (var item in DeclaredMethods(owner, startup: false, mod: true)) yield return item;
            yield break; // No stock generic hosts or IL dependency expansion.
        }
        if (!IsGameplayType(owner, _module) || owner.IsEnum || owner.IsGenericType || IsState(owner)) yield break;
        foreach (var item in DeclaredMethods(owner, startup)) yield return item;
        if (!IsStockArgument(owner, _module)) yield break;
        if (_pool != null && _poolable?.IsAssignableFrom(owner) == true)
        {
            Type closed = null;
            try { closed = _pool.MakeGenericType(owner); }
            catch (ArgumentException) { } // Pool constraints differ between game builds.
            if (closed != null)
                foreach (var item in DeclaredMethods(closed, startup)) yield return item;
        }
        foreach (var (family, calls) in _families)
        {
            if (!family.IsAssignableFrom(owner)) continue;
            foreach (var call in calls)
            {
                MethodInfo closed;
                try { closed = call.Method.MakeGenericMethod(owner); }
                catch (ArgumentException) { continue; } // e.g. a packet without a public default constructor
                yield return new(closed, closed);
                if (StateBody(closed, call.State) is { } body && IsSafeMethod(body, _module)) yield return new(closed, body);
            }
        }
    }

    internal IEnumerable<Candidate> StartupMethods()
    {
        Type[] types;
        try { types = _module.Assembly.GetTypes(); }
        catch (ReflectionTypeLoadException error) { types = error.Types; }
        foreach (Type owner in types)
        {
            if (owner == null || owner.IsNested || owner.IsEnum || !IsCoreType(owner)) continue;
            foreach (var item in MethodsForOwner(owner, startup: true)) yield return item;
        }
    }

    internal IEnumerable<Candidate> LearnedMethods(IEnumerable<int> learnedTokens)
    {
        // Cold content may be admitted only by an actual miss. Preserve the
        // parent veto even if a profile recorded only an async continuation.
        var parents = new Dictionary<Type, MethodInfo>();
        foreach (int token in learnedTokens)
        {
            MethodBase method;
            try
            {
                // A CoreLib builder miss carries the game's state-machine TypeDef,
                // never a foreign MethodDef or a process-specific handle.
                if ((token >> 24) == 2)
                {
                    Type type = _module.ResolveType(token);
                    if (!type.IsValueType || !typeof(IAsyncStateMachine).IsAssignableFrom(type)) continue;
                    method = type.GetMethod("MoveNext", Declared, null, Type.EmptyTypes, null);
                }
                else method = _module.ResolveMethod(token);
            }
            catch (ArgumentException) { continue; }
            catch (BadImageFormatException) { continue; }
            catch (NotSupportedException) { continue; }
            catch (TypeLoadException) { continue; }
            if (!IsSafeMethod(method, _module)) continue;
            Type state = method.DeclaringType;
            if (!IsState(state))
            {
                yield return new(method, method);
                if (method is MethodInfo entry && StateBody(entry, AsyncState(entry)) is { } body && IsSafeMethod(body, _module))
                    yield return new(entry, body);
                continue;
            }
            if (method.Name != "MoveNext" || state.DeclaringType is not { } host) continue;
            if (!parents.ContainsKey(host))
            {
                parents.Add(host, null);
                foreach (var entry in host.GetMethods(Declared))
                    if (!entry.ContainsGenericParameters && AsyncState(entry) is { } target && target.DeclaringType == host)
                        parents[target] = entry;
            }
            if (parents.TryGetValue(state, out var parent) && IsSafeMethod(parent, _module))
            {
                yield return new(parent, method);
                yield return new(parent, parent);
            }
        }
    }
}
