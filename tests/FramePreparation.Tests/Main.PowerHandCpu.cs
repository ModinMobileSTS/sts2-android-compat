using System;
using System.Threading;
using System.Threading.Tasks;
using Godot;
using MegaCrit.Sts2.Core.Nodes;
using MegaCrit.Sts2.Core.Nodes.Cards.Holders;
using STS2Mobile.Patches;
using Axis = STS2Mobile.Patches.PowerHandCpu.Axis;

public partial class Main
{
    private static void CheckPowerHandCpu(NGame game)
    {
        using var shader = new Shader { Code = "shader_type canvas_item; uniform float width; void fragment(){ COLOR.a *= width; }" };
        using var material = new ShaderMaterial { Shader = shader };
        using var width = new StringName("width");
        const float shown = 0.075f;
        material.SetShaderParameter(width, shown);
        Require(PowerHandCpu.SettledWidth(null, material, shown), "Settled hand glow should not restart");
        Require(!PowerHandCpu.SettledWidth(null, material, 0f), "Hiding a visible hand glow must animate");
        material.SetShaderParameter(width, MathF.BitDecrement(shown));
        Require(!PowerHandCpu.SettledWidth(null, material, shown), "A single ULP still needs the original tween");
        material.SetShaderParameter(width, 0f);
        var tween = game.CreateTween();
        tween.TweenInterval(0.5);
        try
        {
            Require(!PowerHandCpu.SettledWidth(tween, material, 0f), "An active hand animation must be interrupted normally");
            tween.Pause();
            Require(!PowerHandCpu.SettledWidth(tween, material, 0f), "A paused tween is still active");
        }
        finally { tween.Kill(); }
        Require(PowerHandCpu.SettledWidth(tween, material, 0f), "A killed tween cannot change the glow again");

        var holder = new NHandCardHolder();
        var derived = new ModdedHandCardHolder();
        var label = new Label();
        game.AddChild(holder);
        holder.AddChild(label);
        try
        {
            using var key = new StringName("font_color");
            var inherited = label.GetThemeColor(key);
            Require(!PowerHandCpu.SameOverride(label, key, inherited), "Inherited cost color is not a local override");
            label.AddThemeColorOverride(key, inherited);
            Require(PowerHandCpu.SameOverride(label, key, inherited), "Equal local cost color must not invalidate layout");
            var changed = inherited;
            changed.A = MathF.BitDecrement(changed.A);
            Require(!PowerHandCpu.SameOverride(label, key, changed), "A one-ULP change in cost color must repaint");

            using var first = new CancellationTokenSource();
            using var next = new CancellationTokenSource();
            var animation = new TaskCompletionSource();
            PowerHandCpu.Observe(animation.Task, holder, first, Axis.Position);
            PowerHandCpu.Observe(Task.CompletedTask, holder, next, Axis.Scale);
            Require(!PowerHandCpu.Idle(holder, first, Axis.Position) && PowerHandCpu.Idle(holder, next, Axis.Scale),
                "Finishing scale must not make a pending position animation skippable");
            first.Cancel();
            Require(!PowerHandCpu.Idle(holder, first, Axis.Position), "Cancellation must not skip position hitbox cleanup");
            animation.SetResult();
            Require(PowerHandCpu.Idle(holder, first, Axis.Position) && !PowerHandCpu.Idle(holder, next, Axis.Position),
                "Only the exact completed position animation may be skipped");
            Require(!PowerHandCpu.Idle(derived, null, Axis.Scale), "A custom holder must retain its animation path");
        }
        finally
        {
            holder.Free();
            derived.Free();
        }
    }
}
