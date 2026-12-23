using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Reflection.Emit;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Tasks;
using Godot;
using Environment = System.Environment;
using HarmonyLib;
using MegaCrit.Sts2.Core.Entities.Multiplayer;
using MegaCrit.Sts2.Core.Helpers;
using MegaCrit.Sts2.Core.Multiplayer;
using MegaCrit.Sts2.Core.Multiplayer.Game;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Nodes.Screens.MainMenu;
using MegaCrit.Sts2.Core.Platform;
using MegaCrit.Sts2.Core.Platform.Steam;
using static STS2Mobile.Patches.LanMultiplayerPatches;

namespace STS2Mobile.Patches;

/// <summary>Use the game's own Steam transport without advertising desktop Steam to the rest of the game.</summary>
internal static class BionicSteamMultiplayer
{
    private static readonly CancellationTokenSource Stopped = new();
    private static SceneTree _tree;
    private static bool _bound, _ready, _commandLineJoinChecked;
    private static long _deadline, _joinDeadline;
    private static string _error;
    private static INetGameService _service;
    private static JoinFlow _join;
    private static SteamJoinCallbackHandler _joinCallbackHandler;
    private static Task _joining;

    internal static bool HasSteamIdentity => _bound && !Stopped.IsCancellationRequested;

    internal static void Apply(Harmony harmony)
    {
        try
        {
            InstallMenuHooks(harmony);
            if (IsSts2GameLobbyModLoaded() || CommandLineHelper.HasArg("fastmp"))
            {
                Fail(T("请停用大厅 MOD 和快速联机参数，再重启游戏。", "Disable lobby mods and fastmp, then restart the game."));
                return;
            }
            _deadline = Environment.TickCount64 + 90000;
            _tree = NGame.Instance.GetTree();
            NGame.Instance.TreeExiting += Shutdown;
            _tree.ProcessFrame += Pump;
            PatchHelper.Log("Bionic Steam: waiting for the authorized game pipe; LAN patches disabled.");
        }
        catch (Exception ex)
        {
            PatchHelper.Log($"Bionic Steam menu binding failed: {ex}");
            Fail(T("游戏联机接口不匹配。请检查游戏版本与兼容包。", "Multiplayer interface mismatch. Check the game and compatibility pack."));
        }
    }

    private static HarmonyMethod Hook(string name) => new(PatchHelper.Method(typeof(BionicSteamMultiplayer), name));

    // Install all gates first. Missing call sites or partial installs must never open a LAN room.
    internal static void InstallMenuHooks(Harmony harmony)
    {
        harmony.Patch(AccessTools.DeclaredMethod(typeof(NMainMenu), "OpenMultiplayerSubmenu", Type.EmptyTypes), prefix: Hook(nameof(CanEnter)));
        foreach (var type in new[] { typeof(NMultiplayerHostSubmenu), typeof(NMultiplayerSubmenu) })
            harmony.Patch(AccessTools.DeclaredMethod(type, "StartHostAsync"), prefix: Hook(nameof(GuardTask)));
        harmony.Patch(AccessTools.DeclaredMethod(typeof(NJoinFriendScreen), "JoinGameAsync"), prefix: Hook(nameof(GuardTask)));
        harmony.Patch(AccessTools.DeclaredMethod(typeof(NJoinFriendScreen), "OnSubmenuOpened"), prefix: Hook(nameof(CanEnter)));
        harmony.Patch(AccessTools.DeclaredMethod(typeof(NJoinFriendScreen), "RefreshButtonClicked"), prefix: Hook(nameof(CanEnter)));
        harmony.Patch(AccessTools.DeclaredMethod(typeof(NMultiplayerSubmenu), "StartLoad"), prefix: Hook(nameof(CanEnter)));
        harmony.Patch(AccessTools.DeclaredMethod(typeof(PlatformUtil), "SupportsInviteDialog"), prefix: Hook(nameof(NoOverlay)));
        harmony.Patch(AccessTools.DeclaredMethod(typeof(NetHostGameService), "StartSteamHost"), postfix: Hook(nameof(HostStarted)));
        harmony.Patch(AccessTools.DeclaredMethod(typeof(JoinFlow), "Begin"), postfix: Hook(nameof(JoinStarted)));

        Route(typeof(NMultiplayerHostSubmenu), "StartHostAsync");
        Route(typeof(NMultiplayerSubmenu), "StartHostAsync");
        Route(typeof(NMultiplayerSubmenu), "StartLoad");
        Route(typeof(NMultiplayerSubmenu), "TryAbandonMultiplayerRun");
        Route(typeof(NJoinFriendScreen), "OnSubmenuOpened");
        Route(typeof(NJoinFriendScreen), "ShowFriends");
        Route(typeof(NJoinFriendScreen), "RefreshButtonClickedAsync");
        Route(typeof(NJoinFriendButton), "_Ready");
        Route(typeof(PlatformUtil), "SetRichPresence");
        Route(typeof(PlatformUtil), "SetRichPresenceValue");
        Route(typeof(PlatformUtil), "ClearRichPresence");

        void Route(Type type, string name)
        {
            var method = AccessTools.DeclaredMethod(type, name) ?? throw new MissingMethodException(type.FullName, name);
            var machine = method.GetCustomAttribute<AsyncStateMachineAttribute>()?.StateMachineType;
            harmony.Patch(machine == null ? method : AccessTools.DeclaredMethod(machine, "MoveNext"), transpiler: Hook(nameof(RoutePlatform)));
        }
    }

    // Do not set SteamInitializer.Initialized: that also switches saves, workshop, input,
    // achievements, stats, single-player IDs and shutdown to unsupported desktop APIs.
    private static IEnumerable<CodeInstruction> RoutePlatform(IEnumerable<CodeInstruction> instructions, MethodBase __originalMethod)
    {
        var initialized = AccessTools.PropertyGetter(typeof(SteamInitializer), "Initialized");
        var primary = AccessTools.PropertyGetter(typeof(PlatformUtil), "PrimaryPlatform");
        int matches = 0;
        foreach (var instruction in instructions)
        {
            if (instruction.Calls(initialized))
            {
                // Only inside the guarded multiplayer menu. Never branch to ENet on disconnect.
                instruction.opcode = OpCodes.Ldc_I4_1;
                instruction.operand = null;
                matches++;
            }
            else if (instruction.Calls(primary))
            {
                instruction.operand = PatchHelper.Method(typeof(BionicSteamMultiplayer), nameof(Platform));
                matches++;
            }
            yield return instruction;
        }
        if (matches != 1) throw new NotSupportedException($"Unexpected platform selection in {__originalMethod.DeclaringType}.{__originalMethod.Name}");
    }

    private static PlatformType Platform() => HasSteamIdentity ? PlatformType.Steam : PlatformType.None;
    private static bool NoOverlay(ref bool __result)
    {
        __result = false;
        return false;
    }

    private static bool GuardTask(ref Task __result)
    {
        if (CanEnter()) return true;
        __result = Task.CompletedTask;
        return false;
    }

    private static bool CanEnter()
    {
        if (_ready && _joining == null && _service?.IsConnected != true && BionicSteamApi.ClientStatus() == 2 && BionicSteamApi.NetworkStatus() == 1)
            return true;
        ShowInfoPopup("Steam", _error ?? (!_bound
            ? T("Steam 正在登录并检查游戏许可，请稍后重试。", "Steam is signing in and checking ownership. Try again shortly.")
            : !_ready ? T("Steam 正在获取联机证书，请稍后重试。", "Waiting for a Steam networking certificate. Try again shortly.")
            : T("正在处理上一次连接，请稍后重试。", "A previous connection is still active. Try again shortly.")));
        return false;
    }

    private static void HostStarted(NetHostGameService __instance, ref Task<NetErrorInfo?> __result)
    {
        _service = __instance;
        __result = ConfirmListen(__result);
    }

    private static async Task<NetErrorInfo?> ConfirmListen(Task<NetErrorInfo?> opening)
    {
        // Old versions do not have SteamInitializer.DisconnectToken. End their loading
        // overlay as well on a broken callback pipe or a failed listen socket.
        try
        {
            var error = await opening.WaitAsync(Stopped.Token);
            if (error.HasValue || BionicSteamApi.NetworkStatus() >= 0) return error;
        }
        catch (OperationCanceledException) when (Stopped.IsCancellationRequested) { }
        catch (IOException ex) { PatchHelper.Log($"Steam lobby I/O failure: {ex.Message}"); }
        return new NetErrorInfo(NetError.InternalError, false);
    }

    private static void JoinStarted(JoinFlow __instance, Task __result)
    {
        _join = __instance;
        _joining = __result;
        _joinDeadline = Environment.TickCount64 + 60000;
        _service = __instance.NetService;
    }

    private static void Pump()
    {
        try
        {
            int client = BionicSteamApi.ClientStatus();
            long now = Environment.TickCount64;
            if (client != 2)
            {
                if (client < 0 || _bound || now >= _deadline)
                    Fail(T("Steam 登录、许可检查失败或会话已断开。请检查 Steam 中心后重启游戏。", "Steam sign-in, ownership or connection failed. Check Steam Center and restart.") + $" ({client})");
                return;
            }
            if (!_bound)
            {
                BionicSteamApi.Bind();
                _bound = true;
                _joinCallbackHandler = new SteamJoinCallbackHandler();
                if (!BionicSteamApi.PublishGamePresence())
                    PatchHelper.Log("Bionic Steam: game presence publish was rejected.");
                _deadline = now + 45000;
                PatchHelper.Log("Bionic Steam: game pipe bound; lobby invite callbacks and game presence enabled.");
            }
            if (_joining != null)
            {
                if (!_joining.IsCompleted && !_join.CancelToken.IsCancellationRequested && now >= _joinDeadline)
                {
                    _join.CancelToken.Cancel();
                    ShowInfoPopup("Steam", T("连接好友房间超时。", "Timed out joining the friend's lobby."));
                }
                if (_join.CancelToken.IsCancellationRequested) BionicSteamApi.AbandonJoin();
                if (_joining.IsCompleted)
                {
                    _join = null;
                    _joining = null;
                }
            }
            BionicSteamApi.RunCallbacks();
            int network = BionicSteamApi.NetworkStatus();
            if (network < 0 || (network == 0 && now >= _deadline && !_ready))
            {
                Fail(T("Steam 联机证书、房间回调或 P2P 接口不可用。请查看日志并重启游戏。", "Steam authentication, lobby callbacks or P2P unavailable. Check the logs and restart.") + $" (SNS {network})");
                return;
            }
            if (network == 1 && !_ready)
            {
                _ready = true;
                if (!_commandLineJoinChecked)
                {
                    _commandLineJoinChecked = true;
                    _joinCallbackHandler?.CheckForCommandLineJoin();
                }
                PatchHelper.Log("Bionic Steam: SNS authenticated; Steam friend lobbies available.");
            }
            else if (network == 0 && _ready)
            {
                _ready = false;
                _deadline = now + 45000;
            }
            if (_joining == null && network != 2 && _service?.IsConnected == false) _service = null;
        }
        catch (Exception ex)
        {
            PatchHelper.Log($"Bionic Steam callback failure: {ex}");
            Fail(T("Steam 联机接口初始化或回调失败，请检查日志。", "Steam interface initialization or callbacks failed. Check the logs."));
        }
    }

    private static void Fail(string message)
    {
        _error = message;
        PatchHelper.Log("Bionic Steam: " + message);
        Stop();
        ShowInfoPopup("Steam", message);
    }

    private static void Stop()
    {
        if (Stopped.IsCancellationRequested) return;
        _ready = false;
        if (_tree != null) _tree.ProcessFrame -= Pump;
        try
        {
            Stopped.Cancel();
            if (_joining?.IsCompleted == false) _join.CancelToken.Cancel();
            _service?.Disconnect(NetError.InternalError, true);
        }
        finally
        {
            _joining = null;
            _join = null;
            _service = null;
            try
            {
                _joinCallbackHandler?.Dispose();
            }
            catch (Exception ex)
            {
                PatchHelper.Log($"Bionic Steam invite callback disposal failed: {ex.Message}");
            }
            _joinCallbackHandler = null;
            _commandLineJoinChecked = false;
            if (_bound)
            {
                try { BionicSteamApi.ClearGamePresence(); }
                catch (Exception ex) { PatchHelper.Log($"Bionic Steam presence clear failed: {ex.Message}"); }
            }
            // A throwing disconnect handler must not keep the Steam account online.
            try { BionicSteamApi.StopClient(); }
            catch (DllNotFoundException) { /* No native session to stop. */ }
        }
    }

    private static void Shutdown()
    {
        Stop();
        _tree = null;
        BionicSteamApi.Shutdown();
    }
}
