using System;
using System.Reflection;
using Godot;
using HarmonyLib;

// Synthetic STS2/settings shapes; scene lifecycle and ResourceLoader are real Godot.
namespace MegaCrit.Sts2.Core.Nodes
{
    public partial class NGame : Node
    {
        public static NGame Instance { get; private set; }
        public TransitionState Transition { get; } = new();
        public override void _Ready() => Instance = this;
    }

    public class TransitionState { public bool InTransition; }
}

namespace MegaCrit.Sts2.Core.Assets
{
    public class AssetCache
    {
        public Material GetMaterial(string path) => null;
    }
}

namespace MegaCrit.Sts2.Core.Nodes.Cards
{
    public partial class NCard : Control
    {
        private void Reload() { }
    }
}
namespace MegaCrit.Sts2.Core.Nodes.Screens.MainMenu
{
    public partial class NMainMenu : Node
    {
        public override void _Ready() { }
    }
}
namespace MegaCrit.Sts2.Core.Nodes.Screens.Timeline
{
    public partial class NEpochSlot : Node
    {
        public override void _Ready() { }
    }
}
namespace MegaCrit.Sts2.Core.Nodes.Vfx
{
    public partial class NRadialBlurVfx : BackBufferCopy
    {
        private ShaderMaterial _blurShader;
        public ShaderMaterial TweenTarget => _blurShader;
        public override void _Ready() => _blurShader = (ShaderMaterial)GetNode<ColorRect>("Rect").Material;
    }
}
namespace MegaCrit.Sts2.Core.Nodes.Rooms
{
    public partial class NCombatRoom : Control
    {
        public static NCombatRoom Instance;
        public Control CombatVfxContainer { get; private set; }
        public Control BackCombatVfxContainer { get; private set; }
        public override void _Ready()
        {
            CombatVfxContainer = GetNodeOrNull<Control>("CombatVfxContainer");
            BackCombatVfxContainer = GetNodeOrNull<Control>("BackCombatVfxContainer");
        }
    }
}
namespace MegaCrit.Sts2.Core.Helpers
{
    public static class GodotTreeExtensions
    {
        public static void QueueFreeSafely(this Node node)
        {
            if (GodotObject.IsInstanceValid(node)) node.QueueFree();
        }
    }
}
namespace STS2Mobile.Android
{
    public static class AndroidSettingsBridge
    {
        public static bool Enabled = true;
        public static bool? PowerSaving = System.Environment.GetEnvironmentVariable("STS2_FRAME_POWER_SAVING") switch
        {
            "0" => false,
            "1" => true,
            _ => null,
        };
        public static bool GetBool(string key, bool fallback) => key switch
        {
            "shader_compatibility_mode" => Enabled,
            "android_power_saving_mode" => PowerSaving ?? fallback,
            _ => fallback,
        };
    }
}
namespace STS2Mobile
{
    public static class PatchHelper
    {
        public static void Log(string message) => GD.Print(message);
        public static MethodInfo Method(Type type, string name) => AccessTools.Method(type, name);
        public static void Patch(Harmony harmony, Type type, string name, MethodInfo prefix = null, MethodInfo postfix = null) =>
            harmony.Patch(AccessTools.Method(type, name), prefix: prefix == null ? null : new HarmonyMethod(prefix), postfix: postfix == null ? null : new HarmonyMethod(postfix));
        public static void PatchGetter(Harmony harmony, Type type, string name, MethodInfo prefix) =>
            harmony.Patch(AccessTools.PropertyGetter(type, name), prefix: new HarmonyMethod(prefix));
    }
}
