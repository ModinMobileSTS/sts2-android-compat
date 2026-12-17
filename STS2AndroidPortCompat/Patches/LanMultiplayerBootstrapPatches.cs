using System;
using HarmonyLib;
using MegaCrit.Sts2.Core.Nodes.Screens.MainMenu;
using MegaCrit.Sts2.Core.Helpers;

namespace STS2Mobile.Patches;

public static class LanMultiplayerBootstrapPatches
{
    private static Harmony _harmony;
    private static bool _applied;

    public static void Apply(Harmony harmony)
    {
        _harmony = harmony;
        PatchHelper.Patch(harmony, typeof(NMainMenu), "_Ready", postfix: PatchHelper.Method(typeof(LanMultiplayerBootstrapPatches), nameof(MainMenuReadyPostfix)));
        PatchHelper.Log("Multiplayer compatibility patches deferred until main menu is ready.");
    }

    public static void MainMenuReadyPostfix()
    {
        if (_applied)
            return;
        _applied = true;
        if (CommandLineHelper.HasArg("sts2-bionic-steam"))
        {
            BionicSteamMultiplayer.Apply(_harmony);
            return;
        }
        try
        {
            PatchHelper.Log("Applying deferred LAN multiplayer compatibility patches.");
            LanMultiplayerPatches.Apply(_harmony);
        }
        catch (Exception exception)
        {
            PatchHelper.Log($"Deferred LAN multiplayer patch application failed: {exception}");
        }
    }
}
