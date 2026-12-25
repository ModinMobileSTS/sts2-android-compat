using System;
using Godot;
using HarmonyLib;
using MegaCrit.Sts2.Core.Modding;
using STS2Mobile.Patches;
using STS2Mobile.Patches.Render;

namespace STS2Mobile.PcSmoke;

// The game loads mods from inside NGame._Ready, so the render patches' NGame._Ready postfix is installed too late
// to run; the per-frame watchers (and the self-test) are started from the next frames instead.
[ModInitializer(nameof(Init))]
public static class PcSmokeEntry
{
    public static void Init()
    {
        PatchHelper.Log("PC smoke-test mod loaded");
        RenderPerformancePatches.Apply(new Harmony("sts2.android.compat.pcsmoke"));
        var tree = (SceneTree)Engine.GetMainLoop();
        Action onFrame = null;
        onFrame = () =>
        {
            var game = AccessTools.TypeByName("MegaCrit.Sts2.Core.Nodes.NGame");
            if (Traverse.Create(game).Property("Instance").GetValue() is not Node { } node || !node.IsNodeReady()) return;
            tree.ProcessFrame -= onFrame;
            RenderPatches.GameReadyPostfix();
        };
        tree.ProcessFrame += onFrame;
    }
}
