using System.Runtime.CompilerServices;
using System.Threading.Tasks;
using Godot;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Nodes.Screens.MainMenu;
using MegaCrit.Sts2.Core.Nodes.Vfx.Ui;
using STS2Mobile.Android;
using STS2Mobile.Patches;

namespace MegaCrit.Sts2.Core.Nodes.Screens.MainMenu
{
    public partial class NMainMenu
    {
        private ShaderMaterial _blur;
        public ShaderMaterial MenuTarget => _blur;

        public void AttachBackstop(ColorRect rect)
        {
            AddChild(rect);
            rect.Owner = this;
            _blur = (ShaderMaterial)rect.Material;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        private void UpdateShaderMix(float mix) => _blur.SetShaderParameter("mix_percentage", mix);

        public Tween AnimateMenu(bool opening)
        {
            GetNode<ColorRect>("BlurBackstop").MouseFilter = opening ? Control.MouseFilterEnum.Stop : Control.MouseFilterEnum.Ignore;
            var tween = CreateTween();
            tween.Pause();
            tween.TweenMethod(Callable.From<float>(t =>
            {
                _blur.SetShaderParameter("lod", 3f * t);
                UpdateShaderMix(0.7f * t);
            }), opening ? 0f : 1f, opening ? 1f : 0f, 1);
            return tween;
        }

        [MethodImpl(MethodImplOptions.NoInlining)]
        public void EnableBackstopInstantly() => SetInstant(1);
        [MethodImpl(MethodImplOptions.NoInlining)]
        public void DisableBackstopInstantly() => SetInstant(0);

        private void SetInstant(float strength)
        {
            _blur.SetShaderParameter("mix_percentage", strength * 0.7f);
            _blur.SetShaderParameter("lod", strength * 3);
        }
    }
}

namespace MegaCrit.Sts2.Core.Nodes.Vfx.Ui
{
    public partial class NLowHpBorderVfx : ColorRect
    {
        private Material _originalMaterial;
        private ShaderMaterial _materialCopy;
        public ShaderMaterial HurtTarget => _materialCopy;

        public override void _Ready()
        {
            _originalMaterial = Material;
            _materialCopy = (ShaderMaterial)_originalMaterial.Duplicate(true);
            Material = _materialCopy;
            SetProperties(1);
        }

        public void Sample(float progress) => SetProperties(progress);

        [MethodImpl(MethodImplOptions.NoInlining)]
        private void SetProperties(float progress)
        {
            _materialCopy.SetShaderParameter("main_color", Colors.Red);
            _materialCopy.SetShaderParameter("alpha_multiplier", 1f - progress * 0.9975f);
        }
    }
}

public partial class Main
{
    private async Task CheckPowerUi(NGame game)
    {
        var menu = PowerSource("shaders/dark_blur.gdshader");
        var hurt = PowerSource("shaders/vfx/ui/vfx_ui_low_hp_border_shader.gdshader");
        if (menu == null && hurt == null) return;
        bool enabled = AndroidSettingsBridge.Enabled;
        var view = new SubViewport
        {
            Size = new Vector2I(64, 64), World2D = new World2D(), Disable3D = true, HandleInputLocally = true,
            RenderTargetUpdateMode = SubViewport.UpdateMode.Always,
        };
        game.AddChild(view);
        try
        {
            AndroidSettingsBridge.Enabled = false;
            ShaderCompatibilityPatches.RefreshSettings();
            view.AddChild(new ColorRect { Size = view.Size, Color = Colors.Green });
            if (menu != null) await CheckMenuPass(view, menu);
            if (hurt != null) await CheckHurtPass(view, hurt);
        }
        finally
        {
            view.Free();
            AndroidSettingsBridge.Enabled = enabled;
            ShaderCompatibilityPatches.RefreshSettings();
        }
    }

    private async Task CheckMenuPass(SubViewport view, Shader shader)
    {
        var right = new ColorRect { Position = new(32, 0), Size = new(32, 64), Color = Colors.Blue };
        view.AddChild(right);
        var menu = new NMainMenu { SceneFilePath = "res://scenes/screens/main_menu.tscn" };
        using var source = new ShaderMaterial { Shader = shader, ResourceLocalToScene = true };
        source.SetShaderParameter("lod", 0f);
        source.SetShaderParameter("mix_percentage", 0f);
        var rect = new ColorRect { Name = "BlurBackstop", Material = source, Size = view.Size, VisibilityLayer = 4,
            MouseFilter = Control.MouseFilterEnum.Ignore };
        menu.AttachBackstop(rect);
        view.AddChild(menu);
        var target = menu.MenuTarget;
        Require(target == rect.Material && (target != source) == ExpectPowerSaving && (rect.VisibilityLayer == 0) == ExpectPowerSaving,
            "Only power saving may isolate and skip the idle menu screen pass.");
        if (ExpectPowerSaving)
        {
            var fade = menu.AnimateMenu(true);
            fade.CustomStep(0.5);
            AndroidSettingsBridge.Enabled = true;
            ShaderCompatibilityPatches.RefreshSettings();
            await RenderWarmupFrame();
            using (var image = view.GetTexture().GetImage())
                Require(image.GetPixel(16, 30).G is > 0.55f and < 0.75f && rect.Material == target && menu.MenuTarget == target,
                    "Enabling compatibility mid-fade must retain the live, half-darkened backstop.");
            fade.CustomStep(0.5);
            fade.Kill();
            await RenderWarmupFrame();
            using (var image = view.GetTexture().GetImage())
                Require(image.GetPixel(16, 30).G is > 0.22f and < 0.38f && image.GetPixel(31, 30).B > 0.04f,
                    "The submenu should darken the scene and still blur its edges.");
            menu.DisableBackstopInstantly();
            AndroidSettingsBridge.Enabled = false;
            ShaderCompatibilityPatches.RefreshSettings();
            await RenderWarmupFrame();
            int presses = 0;
            rect.GuiInput += input => { if (input is InputEventMouseButton { Pressed: true }) presses++; };
            foreach (bool down in new[] { true, false })
                view.PushInput(new InputEventMouseButton { Position = new(24, 24), GlobalPosition = new(24, 24),
                    ButtonIndex = MouseButton.Left, Pressed = down }, true);
            using (var image = view.GetTexture().GetImage())
                Require(rect.Visible && rect.VisibilityLayer == 0 && presses == 1 && image.GetPixel(31, 30).IsEqualApprox(Colors.Green),
                    "Clearing the settings backstop must remove the screen pass without losing its click shield.");
            menu.EnableBackstopInstantly();
            Require(rect.VisibilityLayer == 4, "An instant enable must restore the authored drawing layer.");
            var close = menu.AnimateMenu(false);
            close.CustomStep(0.5);
            Require(rect.VisibilityLayer == 4 && rect.MouseFilter == Control.MouseFilterEnum.Ignore,
                "The menu should fade out even after it has released input.");
            close.CustomStep(0.5);
            close.Kill();
            using var untouched = source.GetShaderParameter("mix_percentage");
            Require(rect.VisibilityLayer == 0 && menu.MenuTarget == target && target == rect.Material && source.Shader == shader &&
                untouched.AsSingle() == 0, "A completed fade must stop screen reads and leave the source alone.");
        }
        menu.Free();
        right.Free();
    }

    private async Task CheckHurtPass(SubViewport view, Shader shader)
    {
        using var white = RenderWarmupWhiteTexture();
        using var source = new ShaderMaterial { Shader = shader };
        source.TakeOverPath("res://materials/vfx/ui/vfx_ui_low_hp_border.tres");
        source.SetShaderParameter("noise", white);
        source.SetShaderParameter("inner_radius", 0.5f);
        source.SetShaderParameter("outer_radius", 1.75f);
        source.SetShaderParameter("smoothstep_factors", new Vector2(0.1f, 0.8f));
        source.SetShaderParameter("alpha_multiplier", 1f);
        var hurt = new NLowHpBorderVfx { SceneFilePath = "res://scenes/vfx/ui/vfx_low_hp_border.tscn", Size = view.Size,
            Material = source, MouseFilter = Control.MouseFilterEnum.Ignore, SelfModulate = new Color(1, 1, 1, 0.75f) };
        view.AddChild(hurt);
        var target = hurt.HurtTarget;
        Require(target != source && target == hurt.Material && (hurt.VisibilityLayer == 0) == ExpectPowerSaving,
            "The border must retain the game's private target and only skip the terminal sample in power mode.");
        if (ExpectPowerSaving)
        {
            for (int play = 0; play < 2; play++)
            {
                hurt.Sample(0);
                AndroidSettingsBridge.Enabled = play == 0;
                ShaderCompatibilityPatches.RefreshSettings();
                await RenderWarmupFrame();
                using var active = view.GetTexture().GetImage();
                var red = active.GetPixel(1, 1).R;
                Require(red > 0.3f && active.GetPixel(32, 32).IsEqualApprox(Colors.Green) && hurt.Material == target,
                    "A damage replay must light the rim, not cover the play area or replace the animation target.");
                hurt.Sample(0.5f);
                await RenderWarmupFrame();
                using var fading = view.GetTexture().GetImage();
                Require(Mathf.Abs(fading.GetPixel(1, 1).R * 2 - red) < 0.04f,
                    "The original alpha curve must control the low-health warning.");
                hurt.Sample(1);
                await RenderWarmupFrame();
                using var done = view.GetTexture().GetImage();
                Require(hurt.Visible && hurt.VisibilityLayer == 0 && done.GetPixel(1, 1).IsEqualApprox(Colors.Green),
                    "A finished low-health warning must no longer submit a full-screen draw.");
            }
            view.RemoveChild(hurt);
            hurt.RequestReady();
            view.AddChild(hurt);
            hurt.Sample(0);
            await RenderWarmupFrame();
            using var replay = view.GetTexture().GetImage();
            Require(hurt.HurtTarget == hurt.Material && hurt.HurtTarget != target && replay.GetPixel(1, 1).R > 0.3f,
                "Re-entering after a completed warning must wake the new material, not leave its layer disabled.");
            using var untouched = source.GetShaderParameter("alpha_multiplier");
            Require(source.Shader == shader && untouched.AsSingle() == 1, "Damage playback must not write the shared material.");
        }
        hurt.Free();
    }
}
