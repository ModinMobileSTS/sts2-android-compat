using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Godot;

public partial class Main
{
    // Author a weighted grid in memory so we can test the real Spine parser,
    // retained influences, two poses, culling, tint and off-ramp, without game art.
    private static object GridMesh(int cols, bool mirror, Action<List<float>, int, float, float> weights)
    {
        var uv = new List<float>();
        var vertices = new List<float>();
        var indices = new List<int>();
        for (int y = 0; y <= 6; y++)
        for (int x = 0; x < cols; x++)
        {
            float u = x / (cols - 1f), v = y / 6f;
            int i = y * cols + x;
            uv.AddRange([mirror ? 1 - u : u, v]);
            weights(vertices, i, u * 48 - 24, 18 - v * 36);
            if (x < cols - 1 && y < 6) indices.AddRange([i, i + 1, i + cols, i + 1, i + cols + 1, i + cols]);
        }
        return new { type = "mesh", path = "tile", uvs = uv, triangles = indices, vertices, hull = 4 };
    }

    private static string WeightedGrid(bool wide)
    {
        const int cols = 9;
        // Distinct bone-local coordinates, arranged to recover a 48x36 rectangle.
        void Weights(List<float> vertices, int i, float px, float py) =>
            vertices.AddRange([4, 1, px, py, wide ? 0.40f : 0.495f,
                2, px - 10, py, 0.3f, 3, px + 10, py, 0.2f, 0, px, py, wide ? 0.1f : 0.005f]);
        var shift = new float[cols * 7 * 4 * 2];
        for (int i = 0; i < shift.Length; i += 2) shift[i] = 10;
        return System.Text.Json.JsonSerializer.Serialize(new {
            skeleton = new { hash = "weighted", spine = "4.2.0" },
            bones = new object[] { new { name = "root" }, new { name = "a", parent = "root" },
                new { name = "b", parent = "root", x = 10 }, new { name = "c", parent = "root", x = -10 } },
            slots = new[] { new { name = "body", bone = "root", attachment = "tile" } },
            skins = new[] { new { name = "default", attachments = new { body = new {
                tile = GridMesh(cols, false, Weights), mirror = GridMesh(cols, true, Weights)
            } } } },
            events = new { strike = new { } },
            animations = new { attack = new {
                bones = new { a = new { translate = new[] { new { time = 0, x = 0 }, new { time = 1, x = 80 } } } },
                events = new[] { new { time = 0.25, name = "strike" } }
            }, bend = new {
                attachments = new { @default = new { body = new { tile = new {
                    deform = new[] { new { time = 0, vertices = shift } }
                } } } }
            } }
        });
    }

    private async Task CheckGpuSkinning()
    {
        using var spriteType = new StringName("SpineSprite");
        using var enable = new StringName("_sts2_enable_gpu_skinning");
        Require(ClassDB.ClassHasMethod(spriteType, enable), "Use the rebuilt Spine extension for GPU verification.");
        foreach (bool wide in new[] { false, true })
        {
            string path = ProjectSettings.GlobalizePath("user://spine-warmup-fixture/grid.spjson");
            WriteFixture(path, WeightedGrid(wide));
            using var file = Instantiate<Resource>("SpineSkeletonFileResource");
            Require(file.Call("load_from_file", path).AsInt32() == (int)Error.Ok, "Load weighted skeleton");
            using var data = Instantiate<Resource>("SpineSkeletonDataResource");
            data.Call("set_atlas_res", _atlas);
            data.Call("set_skeleton_file_res", file);
            var sprite = Instantiate<Node2D>("SpineSprite");
            sprite.Position = new Vector2(225, 96);
            sprite.Call("set_update_mode", 2);
            sprite.Call("set_skeleton_data_res", data);
            int hits = 0;
            sprite.Connect("animation_event", Callable.From<Variant, Variant, Variant, Variant>((_, _, _, _) => hits++));
            AddChild(sprite);
            try
            {
                var state = CallObject(sprite, "get_animation_state");
                using var attack = CallObject(state, "set_animation", "attack", false, 0);
                var slot = sprite.GetChild<CanvasItem>(0);
                var skeleton = CallObject(sprite, "get_skeleton");
                skeleton.Call("set_color", new Color(0, 1, 0, 1));
                sprite.Call("update_skeleton", 0f);
                Require(slot.Material is CanvasItemMaterial, "Disabled skinning and overweight joints must take the CPU path.");
                using var baseline = await Capture();
                if (!wide) ClassDB.ClassCallStatic(spriteType, enable).Dispose();
                sprite.Call("update_skeleton", 0f);
                Require((slot.Material is ShaderMaterial) != wide, "GPU eligibility must reject significant discarded weight.");
                using var rest = await Capture();
                var cpu = GreenPixels(baseline, 190, 320);
                var gpu = GreenPixels(rest, 190, 320);
                Require(gpu.Count > 1500 && Math.Abs(cpu.Count - gpu.Count) < 10 && Math.Abs(cpu.CenterX - gpu.CenterX) < 0.2,
                    $"Rest pose drift or UV loss: CPU {cpu}, selected path {gpu}");
                // Clear a visible pose, let the empty slot go idle, then attach
                // a MOD draw handler and restore the original on the next pose.
                var body = CallObject(skeleton, "find_slot", "body");
                body.Call("set_attachment", default(Variant));
                sprite.Call("update_skeleton", 0f);
                using (var blank = await Capture())
                    Require(GreenPixels(blank, 190, 320).Count == 0, "An empty slot must not retain its last mesh.");
                await DrawFrame();
                slot.Material = null; // The marker is a regular rect, not a skinned mesh.
                int callbacks = 0;
                void DrawMarker()
                {
                    callbacks++;
                    slot.DrawRect(new Rect2(2, -4, 12, 8), Colors.Green);
                }
                slot.Draw += DrawMarker;
                using (var marker = await Capture())
                    Require(callbacks > 0 && GreenPixels(marker, 190, 320).Count > 0, "An idle slot missed a new draw listener.");
                slot.Draw -= DrawMarker;
                using (var cleared = await Capture())
                    Require(GreenPixels(cleared, 190, 320).Count == 0, "A removed draw listener left its marker on the canvas.");
                await DrawFrame();
                skeleton.Call("set_attachment", "body", "tile");
                sprite.Call("update_skeleton", 0f);
                using (var reattached = await Capture())
                    Require(GreenPixels(reattached, 190, 320).Count == gpu.Count, "An idle slot missed the reattachment frame.");
                // The command now has a live attachment. A late listener must
                // still be called each frame, and removing it must erase its ink.
                await DrawFrame();
                callbacks = 0;
                void DrawBadge()
                {
                    callbacks++;
                    slot.DrawRect(new Rect2(46, 10, 8, 8), Colors.Green);
                }
                slot.Draw += DrawBadge;
                await DrawFrame();
                await DrawFrame();
                Require(callbacks >= 2, "Retained mesh stopped live draw notifications.");
                slot.Draw -= DrawBadge;
                using (var noBadge = await Capture())
                    Require(GreenPixels(noBadge, 190, 320).Count == gpu.Count, "Listener draw commands persisted after removal.");
                sprite.Hide();
                using (var hidden = await Capture())
                    Require(GreenPixels(hidden, 190, 320).Count == 0, "Hidden mesh stayed on the canvas.");
                sprite.Show();
                using (var shown = await Capture())
                    Require(GreenPixels(shown, 190, 320).Count == gpu.Count, "Visibility change lost live mesh commands.");
                if (wide)
                {
                    // This attachment stays on the CPU path. Its replacement has
                    // identical topology, tint and texture, but mirrored coordinates.
                    skeleton.Call("set_attachment", "body", "mirror");
                    sprite.Call("update_skeleton", 0f);
                    sprite.Call("update_skeleton", 0f);
                    using var flipped = await Capture();
                    Require(flipped.GetPixel(244, 96).G > rest.GetPixel(244, 96).G + 0.1f &&
                        flipped.GetPixel(206, 96).G < rest.GetPixel(206, 96).G - 0.1f,
                        "Same-size UV changes must survive another pose before redraw.");
                    skeleton.Call("set_attachment", "body", "tile");
                    sprite.Call("update_skeleton", 0f);
                    using var original = await Capture();
                    Require(original.GetPixel(244, 96).IsEqualApprox(rest.GetPixel(244, 96)),
                        "Reattaching the original grid must restore its UVs.");
                }
                for (int tick = 1; tick <= 60; tick++) sprite.Call("update_skeleton", 1f / 120);
                using var moved = await Capture();
                var motion = GreenPixels(moved, 190, 320);
                Require(Math.Abs(motion.CenterX - gpu.CenterX - (wide ? 16 : 20)) < 1 && hits == 1,
                    $"Weighted movement or event timing changed: {gpu} -> {motion} hits={hits}");
                skeleton.Call("set_color", new Color(1, 0, 0, 1));
                sprite.Call("update_skeleton", 0f);
                using var tinted = await Capture();
                var pixel = tinted.GetPixel(240, 96);
                Require(pixel.R > 0.7 && pixel.G < 0.05, $"Lost slot tint: {pixel}");
                sprite.Call("set_normal_material", _material);
                sprite.Call("update_skeleton", 0f);
                using var custom = await Capture();
                Require(slot.Material == _material && custom.GetPixel(240, 96).R > 0.7, "CPU override must show the latest pose.");
                sprite.Call("set_normal_material", default(Variant));
                sprite.Call("update_skeleton", 0f);
                using var restored = await Capture();
                Require((slot.Material is ShaderMaterial) != wide && hits == 1 && restored.GetPixel(240, 96).R > 0.7,
                    "Wrong skinning path, stale pose or repeated event on restore.");
                using var bend = CallObject(state, "set_animation", "bend", false, 0);
                sprite.Call("update_skeleton", 0.01f);
                using var deformed = await Capture();
                Require(slot.Material is CanvasItemMaterial && deformed.GetPixel(255, 96).R > 0.7 && deformed.GetPixel(264, 96).R < 0.1,
                    "A deformation timeline must restore CPU skinning and move the grid.");
            }
            finally { sprite.Free(); }
        }
        GD.Print("PASS: actual weighted Spine CPU/GPU pose pixels, three influences, excessive weight fallback, events, tint and material override.");
        await CheckSkinningBalance();
    }

    private static string BalanceGrid()
    {
        var bones = new List<object> { new { name = "root" } };
        for (int i = 1; i <= 9; i++) bones.Add(new { name = $"joint{i}", parent = "root" });
        object Mesh(int influences, int palette, int cols = 9, bool mirror = false) =>
            GridMesh(cols, mirror, (vertices, i, x, y) => {
                vertices.Add(influences);
                for (int j = 0; j < influences; j++)
                    vertices.AddRange([1 + (i + j) % palette, x, y, 1f / influences]);
            });
        return System.Text.Json.JsonSerializer.Serialize(new {
            skeleton = new { hash = "balance", spine = "4.2.0" }, bones,
            slots = new object[] { new { name = "clip", bone = "root" }, new { name = "left", bone = "root" },
                new { name = "body", bone = "root", attachment = "tile" }, new { name = "right", bone = "root" } },
            skins = new object[] {
                new { name = "default", attachments = new {
                    clip = new { half = new { type = "clipping", end = "body", vertexCount = 4,
                        vertices = new[] { -26, -22, -26, 22, 0, 22, 0, -22 } } },
                    left = new { tile = new { path = "tile", width = 8, height = 8, x = -36 } },
                    right = new { tile = new { path = "tile", width = 8, height = 8, x = 36 } },
                    body = new { tile = Mesh(2, 2), rigid = Mesh(1, 1), spread = Mesh(2, 9),
                        triple = Mesh(3, 3), dense = Mesh(2, 2, 17) }
                } },
                new { name = "flipped", attachments = new { body = new { tile = Mesh(2, 2, mirror: true) } } }
            }
        });
    }

    private async Task CheckSkinningBalance()
    {
        string path = ProjectSettings.GlobalizePath("user://spine-warmup-fixture/balance.spjson");
        WriteFixture(path, BalanceGrid());
        using var file = Instantiate<Resource>("SpineSkeletonFileResource");
        Require(file.Call("load_from_file", path).AsInt32() == (int)Error.Ok, "Load weighted batch fixture.");
        using var data = Instantiate<Resource>("SpineSkeletonDataResource");
        data.Call("set_atlas_res", _atlas);
        data.Call("set_skeleton_file_res", file);
        var sprite = Instantiate<Node2D>("SpineSprite");
        sprite.Position = new Vector2(250, 96);
        sprite.Call("set_update_mode", 2);
        sprite.Call("set_skeleton_data_res", data);
        AddChild(sprite);
        try
        {
            var skeleton = CallObject(sprite, "get_skeleton");
            void Attach(string slot, string name) => skeleton.Call("set_attachment", slot, name);
            void Clear(string slot) => CallObject(skeleton, "find_slot", slot).Call("set_attachment", default(Variant));
            async Task Check(bool gpu, string reason, bool flipped = false, bool clipped = false)
            {
                sprite.Call("update_skeleton", 0f);
                var material = sprite.GetChild<CanvasItem>(2).Material;
                Require(gpu ? material is ShaderMaterial : material is CanvasItemMaterial, $"Wrong path: {reason}.");
                using var frame = await Capture();
                var left = frame.GetPixel(231, 96);
                var right = frame.GetPixel(269, 96);
                Require(left.G > 0.7f && (clipped ? right.G < 0.1f : right.G > 0.7f &&
                    (flipped ? right.G - left.G : left.G - right.G) > 0.1f),
                    $"Stale first frame: {reason}, left={left}, right={right}.");
            }

            await Check(true, "isolated weighted mesh");
            Attach("right", "tile");
            await Check(false, "one following ordinary slot");
            Clear("right");
            Attach("left", "tile");
            await Check(false, "one preceding ordinary slot");
            Attach("body", "triple");
            await Check(true, "more influences at the same vertex count");
            Attach("right", "tile");
            await Check(false, "two stream edges");
            Attach("body", "dense");
            await Check(true, "dense mesh between ordinary slots");
            Clear("left");
            Clear("right");
            Attach("body", "rigid");
            await Check(false, "same topology with one influence");
            Attach("body", "spread");
            await Check(false, "same weight count spread over more bones");
            Attach("body", "tile");
            await Check(true, "return to a compact palette");
            Attach("clip", "half");
            await Check(false, "active CPU clip", clipped: true);
            Clear("clip");
            skeleton.Call("set_scale_x", -1f);
            await Check(true, "unclip into mirrored pose", flipped: true);
            skeleton.Call("set_scale_x", 1f);
            skeleton.Call("set_skin_by_name", "flipped");
            skeleton.Call("set_slots_to_setup_pose");
            await Check(true, "same-size skin replacement", flipped: true);
            sprite.Call("set_skeleton_data_res", data);
            await Check(true, "rebuilt skeleton and private meshes");
            GD.Print("PASS: weighted path balance, live left/right stream edges, clipping, mirrored skin and respawn pixels.");
        }
        finally { sprite.Free(); }
    }

    // Optional local reference. Instantiate just the skeleton data, never a game scene or its scripts.
    private async Task CheckOriginalWeightedMeshes()
    {
        string input = System.Environment.GetEnvironmentVariable("STS2_SPINE_PCK");
        if (string.IsNullOrEmpty(input)) return;
        Require(ProjectSettings.LoadResourcePack(input, false), "Cannot mount the local graphics reference.");
        int total = 0;
        foreach (var (path, animation) in new[] {
            ("characters/ironclad/ironclad_skel_data", "idle_loop"),
            ("characters/necrobinder/necrobinder_skel_data", "attack"),
            ("monsters/the_insatiable/the_insatiable_skel_data", "idle_loop"),
            ("monsters/ceremonial_beast/ceremonial_beast_skel_data", "attack"),
            ("monsters/kaiser_crab/kaiser_crab_skeleton_data", "left/idle_loop")
        })
        {
            var data = ResourceLoader.Load<Resource>($"res://animations/{path}.tres");
            Require(data != null && data.Call("is_skeleton_data_loaded").AsBool(), $"No native skeleton: {path}");
            var sprite = Instantiate<Node2D>("SpineSprite");
            sprite.Call("set_update_mode", 2);
            sprite.Call("set_skeleton_data_res", data);
            AddChild(sprite);
            try
            {
                var state = CallObject(sprite, "get_animation_state");
                using var track = CallObject(state, "set_animation", animation, false, 0);
                sprite.Call("update_skeleton", 0.1f);
                Rect2 bounds = Bounds(CallObject(sprite, "get_skeleton"));
                sprite.Scale = Vector2.One * (150 / Mathf.Max(1, Mathf.Max(bounds.Size.X, bounds.Size.Y)));
                sprite.Position = new Vector2(192, 96) - sprite.Scale * (bounds.Position + bounds.Size * 0.5f);
                await DrawFrame();
                int gpuSlots = 0;
                foreach (var node in sprite.GetChildren())
                    if (node is CanvasItem { Material: ShaderMaterial }) gpuSlots++;
                using var gpu = await Capture();
                using var fallback = new CanvasItemMaterial();
                sprite.Call("set_normal_material", fallback);
                sprite.Call("update_skeleton", 0f);
                using var cpu = await Capture();
                gpu.Convert(Image.Format.Rgba8);
                cpu.Convert(Image.Format.Rgba8);
                var a = gpu.GetData();
                var b = cpu.GetData();
                long delta = 0, coverage = 0;
                for (int j = 0; j < a.Length; j += 4)
                    for (int k = j; k < j + 3; k++)
                    {
                        delta += Math.Abs(a[k] - b[k]);
                        coverage += b[k];
                    }
                Require(coverage > 10000 && delta < coverage / 10, $"Unexpected pose deviation in {path}: {delta}/{coverage}");
                GD.Print($"Spine {path}: weighted GPU slots={gpuSlots}, relative RGB difference={delta/(double)coverage:P3}");
                total += gpuSlots;
            }
            finally { sprite.Free(); }
        }
        Require(total > 0, "No actual game mesh used the GPU path.");
    }
}
