using System;
using System.Threading.Tasks;
using Godot;

public partial class Main
{
    // A custom skeleton using the same GDExtension as a MOD. No game resources.
    private async Task CheckSlotRendering()
    {
        string directory = ProjectSettings.GlobalizePath("user://spine-warmup-fixture");
        WriteFixture(directory + "/slots.spjson", FileAccess.GetFileAsString("res://slots.spjson.txt"));
        using var file = Instantiate<Resource>("SpineSkeletonFileResource");
        Require(file.Call("load_from_file", directory + "/slots.spjson").AsInt32() == (int)Error.Ok, "Load the multi-slot skeleton.");
        using var data = Instantiate<Resource>("SpineSkeletonDataResource");
        data.Call("set_atlas_res", _atlas);
        data.Call("set_skeleton_file_res", file);
        var sprite = Instantiate<Node2D>("SpineSprite");
        sprite.Position = new Vector2(220, 96);
        sprite.Call("set_update_mode", 2);
        sprite.Call("set_skeleton_data_res", data);
        int strikes = 0, completed = 0;
        sprite.Connect("animation_event", Callable.From<Variant, Variant, Variant, Variant>((_, _, _, _) => strikes++));
        sprite.Connect("animation_completed", Callable.From<Variant, Variant, Variant>((_, _, _) => completed++));
        AddChild(sprite);
        try
        {
            var state = CallObject(sprite, "get_animation_state");
            using var attack = CallObject(state, "set_animation", "attack", false, 0);
            sprite.Call("update_skeleton", 0f);
            using (var start = await Capture())
            {
                Require(start.GetPixel(207, 96).R > 0.7 && start.GetPixel(220, 96).G > 0.7 && start.GetPixel(252, 96).B < 0.1,
                    "Draw order or zero-alpha attachment changed before the attack.");
            }
            for (int step = 1; step <= 30; step++)
            {
                sprite.Call("update_skeleton", 1f / 120);
                Require(Math.Abs(CurrentTime(state) - step / 120.0) < 1e-6, "Lost a high-refresh pose.");
            }
            using (var hit = await Capture())
                Require(strikes == 1 && completed == 0 && hit.GetPixel(207, 96).R < 0.1 && hit.GetPixel(235, 96).G > 0.7 && hit.GetPixel(267, 96).B > 0.7,
                    "The hidden slot must reappear at the moved hit position on its event frame.");

            // A MOD can override alpha and use custom shading. Rendering must
            // switch to the ordinary path with current geometry, then back.
            using var shader = new Shader { Code = "shader_type canvas_item; void fragment() { COLOR = vec4(1., 0., 1., 1.); }" };
            using var material = new ShaderMaterial { Shader = shader };
            sprite.Call("set_normal_material", material);
            sprite.Call("update_skeleton", 0.125f);
            using (var custom = await Capture())
                Require(custom.GetPixel(258, 96).R > 0.9 && custom.GetPixel(258, 96).B > 0.9 && custom.GetPixel(218, 96).R < 0.1,
                    "Changing material must not reuse stale vertex positions or ignore custom shading.");
            sprite.Call("set_normal_material", default(Variant));
            sprite.Call("update_skeleton", 0.13f);
            using (var end = await Capture())
                Require(end.GetPixel(250, 96).G > 0.7 && end.GetPixel(282, 96).B > 0.7 && strikes == 1 && completed == 1,
                    "Restoring ordinary slots must preserve animation completion and final pose.");
            GD.Print("PASS: live Spine overlapping slots, 120 Hz pose steps, hit event, alpha reappearance, custom material and completion.");
        }
        finally { sprite.Free(); }
    }
}
