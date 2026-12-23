using System;
using System.Reflection;
using System.Runtime.InteropServices;

namespace STS2Mobile.Patches;

/// <summary>Bind just the imported game's multiplayer wrappers. Never initialize desktop Steam,
/// controller, stats, workshop or remote storage on the Android account.</summary>
internal static class BionicSteamApi
{
    private const string Library = "libsts2_steam.so";
    private static IntPtr _handle;
    private static Action _dispatch;
    private static Action _shutdown;
    private static Action _clear;

    [StructLayout(LayoutKind.Sequential)]
    private struct Interfaces
    {
        public IntPtr Client, User, Friends, Matchmaking, Sockets;
    }

    [DllImport(Library, EntryPoint = "sts2_steam_status")]
    internal static extern int ClientStatus();
    [DllImport(Library, EntryPoint = "sts2_steam_stop")]
    internal static extern void StopClient();
    [DllImport(Library, EntryPoint = "sts2_steam_interfaces")]
    private static extern int GetInterfaces(out Interfaces interfaces);
    [DllImport(Library, EntryPoint = "sts2_steam_network_status")]
    internal static extern int NetworkStatus();
    [DllImport(Library, EntryPoint = "sts2_steam_abandon_join")]
    internal static extern void AbandonJoin();
    [DllImport(Library, EntryPoint = "sts2_steam_publish_presence")]
    private static extern int PublishGamePresenceNative();
    [DllImport(Library, EntryPoint = "sts2_steam_clear_presence")]
    private static extern void ClearGamePresenceNative();

    internal static bool PublishGamePresence() => PublishGamePresenceNative() != 0;
    internal static void ClearGamePresence() => ClearGamePresenceNative();

    internal static void Bind()
    {
        if (GetInterfaces(out var pointers) != 1)
            throw new InvalidOperationException("Steam game pipe is not available");
        var assembly = Assembly.Load("Steamworks.NET");
        if (assembly.ManifestModule.ModuleVersionId != new Guid("dc8f62f2-e79c-41cd-acdd-33bda6a9d7e2"))
            throw new NotSupportedException("Unknown Steamworks.NET ABI");
        Type SteamType(string name) => assembly.GetType("Steamworks." + name, throwOnError: true);
        void RequireSize(string name, int expected)
        {
            int actual = Marshal.SizeOf(SteamType(name));
            if (actual != expected) throw new NotSupportedException($"Steam ABI: {name} size {actual}, expected {expected}");
        }
        RequireSize("CallbackMsg_t", 24);
        RequireSize("SteamAPICallCompleted_t", 16);
        RequireSize("LobbyCreated_t", 16);
        RequireSize("LobbyEnter_t", 24);
        RequireSize("FriendGameInfo_t", 24);
        RequireSize("SteamNetConnectionStatusChangedCallback_t", 712);
        RequireSize("SteamNetworkingIdentity", 136);
        RequireSize("SteamNetworkingMessage_t", 216);

        // CSteamAPIContext.Init would also request all desktop-only services. Publish the
        // four verified user interfaces, then the context sentinel, before enabling callbacks.
        const BindingFlags flags = BindingFlags.Static | BindingFlags.NonPublic | BindingFlags.Public;
        var context = SteamType("CSteamAPIContext");
        var dispatcher = SteamType("CallbackDispatcher");
        if ((bool)dispatcher.GetProperty("IsInitialized", flags).GetValue(null))
            throw new InvalidOperationException("Steam callback dispatcher already owned");
        _handle = NativeLibrary.Load(Library, typeof(BionicSteamApi).Assembly, null);
        NativeLibrary.SetDllImportResolver(assembly, (name, _, _) => name == "steam_api64" ? _handle : IntPtr.Zero);
        _clear = context.GetMethod("Clear", flags).CreateDelegate<Action>();
        context.GetField("m_pSteamUser", flags).SetValue(null, pointers.User);
        context.GetField("m_pSteamFriends", flags).SetValue(null, pointers.Friends);
        context.GetField("m_pSteamMatchmaking", flags).SetValue(null, pointers.Matchmaking);
        context.GetField("m_pSteamNetworkingSockets", flags).SetValue(null, pointers.Sockets);
        context.GetField("m_pSteamClient", flags).SetValue(null, pointers.Client);
        dispatcher.GetMethod("Initialize", flags).Invoke(null, null);
        _shutdown = dispatcher.GetMethod("Shutdown", flags).CreateDelegate<Action>();
        _dispatch = SteamType("SteamAPI").GetMethod("RunCallbacks", flags).CreateDelegate<Action>();
    }

    internal static void RunCallbacks() => _dispatch();

    internal static void Shutdown()
    {
        _dispatch = null;
        _shutdown?.Invoke();
        _shutdown = null;
        _clear?.Invoke();
        _clear = null;
    }
}
