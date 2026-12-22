using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Nodes.Cards;
using MegaCrit.Sts2.Core.Nodes.Pooling;

namespace STS2Mobile.Patches;

// This hook is deliberately limited to the NCard pool. The generic
// NodePool<T> implementation is not detoured: Mono may share its code between
// closed instantiations, making a generic Harmony patch unsafe.
internal static class PoolSignalPatches
{
    private const string NativeSignalConnectionsMethod = "_sts2_visit_pool_signals";

    // These remain default until NGame._Ready, avoiding Godot Variant/StringName
    // initialization while the managed bootstrap is still being loaded.
    private static StringName _nativeSignalConnectionsMethod;
    private static Variant _visitor;
    private static List<NCard> _freeCards;
    private static HashSet<NCard> _usedCards;
    private static Harmony _harmony;
    private static int _readyState;
    private static int _poolResolveState;
    private static bool _installed;

    internal static void Apply(Harmony harmony)
    {
        if (_installed)
            return;

        Assembly sts2 = typeof(NCard).Assembly;
        if (!PerformanceGameBuild.IsCompatible(sts2))
        {
            PatchHelper.Log("Pool signal optimization skipped: unsupported sts2 assembly identity.");
            return;
        }

        MethodInfo ready = AccessTools.Method(typeof(NGame), "_Ready");
        if (ready == null)
        {
            PatchHelper.Log("Pool signal optimization skipped: NGame._Ready is missing.");
            return;
        }

        _harmony = harmony;
        harmony.Patch(ready, postfix: new HarmonyMethod(typeof(PoolSignalPatches), nameof(GameReadyPostfix)));
        _installed = true;
        PatchHelper.Log("Pool signal optimization armed; waiting for NGame._Ready native-helper probe.");
    }

    private static void GameReadyPostfix(NGame __instance)
    {
        if (Interlocked.CompareExchange(ref _readyState, 1, 0) != 0)
            return;

        if (!__instance.HasMethod(NativeSignalConnectionsMethod))
        {
            PatchHelper.Log("Pool signal optimization disabled: native signal helper is unavailable.");
            return;
        }

        MethodInfo free = ResolveNonGenericFree();
        if (free == null)
        {
            PatchHelper.Log("Pool signal optimization disabled: exact NodePool.Free(IPoolable) is missing.");
            return;
        }

        // An installed patch on the concrete or shared pool is significant too:
        // the fast path would bypass the interface dispatch and its cleanup.
        if (Harmony.GetPatchInfo(free)?.Owners.Count > 0 || Harmony.GetAllPatchedMethods().Any(method =>
            method.DeclaringType is { IsGenericType: true } type && type.GetGenericTypeDefinition() == typeof(NodePool<>)))
        {
            PatchHelper.Log("Pool signal optimization disabled: existing pool patches.");
            return;
        }

        _nativeSignalConnectionsMethod = new StringName(NativeSignalConnectionsMethod);
        // Before 0.111 the stock cleanup ignores callables with neither a
        // target nor a method, even if they carry a managed delegate.
        _visitor = Variant.From(PoolSignalVisitor.Create(PerformanceGameBuild.Series(typeof(NCard).Assembly) >= 111));
        try
        {
            _harmony.Patch(free, prefix: new HarmonyMethod(typeof(PoolSignalPatches), nameof(FreePrefix)));
            PatchHelper.Log("Pool signal optimization enabled at NodePool.Free(IPoolable).");
        }
        catch (Exception error)
        {
            PatchHelper.Log($"Could not install the optional pool hook: {error}");
        }
    }

    private static MethodInfo ResolveNonGenericFree()
    {
        return typeof(NodePool).GetMethods(BindingFlags.Public | BindingFlags.Static)
            .SingleOrDefault(method => method.Name == nameof(NodePool.Free)
                && !method.IsGenericMethodDefinition
                && method.GetParameters() is { Length: 1 } parameters
                && parameters[0].ParameterType == typeof(IPoolable));
    }

    private static bool FreePrefix(IPoolable __0)
    {
        // Exact runtime identity excludes subclasses and all unrelated pools.
        if (__0 == null || __0.GetType() != typeof(NCard) || OS.GetThreadCallerId() != OS.GetMainThreadId())
            return true;

        if (_usedCards == null && !ResolveCardPool())
            return true;

        NCard card = (NCard)__0;
        // Let vanilla retain all invalid/unused-card diagnostics and behavior.
        // No user-visible state is touched before this check.
        if (!_usedCards.Contains(card) || !GodotObject.IsInstanceValid(card))
            return true;

        // From this point the implementation is a complete replacement. There
        // is intentionally no fallback after any disconnect or pool mutation.
        using var result = card.Call(_nativeSignalConnectionsMethod, card, _visitor);
        if (!result.AsBool())
            throw new InvalidOperationException("Native NCard signal traversal did not finish.");
        _usedCards.Remove(card);
        _freeCards.Add(card);
        card.OnFreedToPool();
        return false;
    }

    private static bool ResolveCardPool()
    {
        if (Interlocked.CompareExchange(ref _poolResolveState, 1, 0) != 0)
            return _usedCards != null && _freeCards != null;

        try
        {
            FieldInfo poolsField = AccessTools.Field(typeof(NodePool), "_pools");
            if (poolsField == null || poolsField.GetValue(null) is not IDictionary pools
                || !pools.Contains(typeof(NCard)))
                return false;

            object pool = pools[typeof(NCard)];
            Type expectedPoolType = typeof(NodePool<NCard>);
            if (pool == null || pool.GetType() != expectedPoolType)
                return false;

            FieldInfo usedField = AccessTools.Field(expectedPoolType, "_usedObjects");
            FieldInfo freeField = AccessTools.Field(expectedPoolType, "_freeObjects");
            if (usedField?.GetValue(pool) is not HashSet<NCard> usedCards
                || freeField?.GetValue(pool) is not List<NCard> freeCards)
                return false;

            _usedCards = usedCards;
            _freeCards = freeCards;
            return true;
        }
        catch (Exception error) when (error is MemberAccessException or TargetException or ArgumentException)
        {
            PatchHelper.Log($"Pool signal optimization disabled while resolving NCard pool: {error.Message}");
            return false;
        }
    }
}
