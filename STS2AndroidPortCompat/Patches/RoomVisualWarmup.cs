using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Godot;
using MegaCrit.Sts2.Core.Nodes.Combat;
using MegaCrit.Sts2.Core.Nodes.Rooms;
using MegaCrit.Sts2.Core.Rooms;

namespace STS2Mobile.Patches;

// The caller owns the single-player transition. Never schedule a detached pass:
// all previews and their opaque cover are gone before the transition resumes.
internal static class RoomVisualWarmup
{
    private static readonly string[] StandardHits =
    [
        "res://scenes/vfx/hit_spark_vfx.tscn",
        "res://scenes/vfx/vfx_attack_slash.tscn",
        "res://scenes/vfx/vfx_attack_blunt.tscn",
        "res://scenes/vfx/vfx_damage_num.tscn",
    ];

    internal static async Task RunAsync(NCombatRoom room, IReadOnlyCollection<string> paths, Func<bool> active, ulong deadline)
    {
        bool Current() => active() && room.Mode == CombatRoomMode.ActiveCombat;
        if (!PreloadPolicy.Optimized || Time.GetTicksUsec() >= deadline || !GodotObject.IsInstanceValid(room)
            || !room.IsInsideTree() || room.IsQueuedForDeletion() || !Current()) return;

        using var render = new RenderReplicaWarmup(room, isActive: Current, deadline: deadline, includeVfx: PreloadPolicy.VfxEnabled);
        await SampleCreaturesAsync(room, render);
        if (!render.Active) return;
        int loaded = 0;
        if (PreloadPolicy.VfxEnabled)
        {
            // Don't spend the entire first batch on stock hits before seeing a
            // cached MOD sprite. The caller has already filtered the room plan.
            var scenes = paths.Where(path => (!WarmAssetPolicy.StockRoot(path) || path.Contains("orb", StringComparison.OrdinalIgnoreCase))
                && (path.EndsWith(".tscn", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".scn", StringComparison.OrdinalIgnoreCase)));
            foreach (string path in scenes.Concat(StandardHits).Concat(paths).Distinct(StringComparer.Ordinal))
            {
                if (!render.Active) return;
                try
                {
                    Resource resource;
                    using (FrameTrace.Measure("room.visual.load", path))
                    {
                        // Never retry a failed request or introduce cold I/O during drawing.
                        resource = ResourceLoader.GetCachedRef(path);
                        if (resource == null) continue;
                    }
                    await render.QueueResourceAsync(resource);
                }
                catch (Exception error)
                {
                    PatchHelper.Log($"Room visual skipped: path={path} error={error.GetType().Name}: {error.Message}");
                }
                if (++loaded == 24) break;
                // Mix the first mounted batch into the high-priority work rather
                // than letting a long list of encounter scenes starve the room.
                if (loaded == 4 && render.Active) await render.WarmAsync(room, maxNodes: 32);
                else if (loaded % 4 == 0 && render.Active)
                {
                    var tree = room.GetTree();
                    await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
                }
            }
        }
        if (loaded < 4 && render.Active) await render.WarmAsync(room, maxNodes: 32);
        else await render.FlushAsync();
    }

    internal static bool IsVisualPath(string path)
    {
        if (!WarmAssetPolicy.SafePath(path)) return false;
        // Only consume the caller's plan, never walk MOD directories. A visual
        // need not have an English name or use the stock creature_visuals layout.
        if (!WarmAssetPolicy.StockRoot(path))
        {
            if (path.Contains("/ui/", StringComparison.OrdinalIgnoreCase) || path.Contains("/screens/", StringComparison.OrdinalIgnoreCase) ||
                path.Contains("/debug/", StringComparison.OrdinalIgnoreCase) || path.Contains("/menus/", StringComparison.OrdinalIgnoreCase)) return false;
            if (WarmAssetPolicy.ProgramExtension(path)) return true;
        }
        if (path.EndsWith(".gdshader", StringComparison.OrdinalIgnoreCase)) return true;
        bool visual = path.StartsWith("res://scenes/creature_visuals/", StringComparison.Ordinal)
            || path.Contains("orb", StringComparison.OrdinalIgnoreCase) || path.Contains("vfx", StringComparison.OrdinalIgnoreCase)
            || path.Contains("particle", StringComparison.OrdinalIgnoreCase) || path.Contains("material", StringComparison.OrdinalIgnoreCase);
        if (path.EndsWith(".tres", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".res", StringComparison.OrdinalIgnoreCase))
            return visual || path.Contains("shader", StringComparison.OrdinalIgnoreCase);
        return visual && (path.EndsWith(".tscn", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".scn", StringComparison.OrdinalIgnoreCase)
            || path.EndsWith(".png", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".webp", StringComparison.OrdinalIgnoreCase));
    }

    private static async Task SampleCreaturesAsync(NCombatRoom room, RenderReplicaWarmup render)
    {
        // Snapshot the current roster, not a live enumerator across frame waits.
        var creatures = room.CreatureNodes.ToArray();
        var previews = new List<(SpineWarmupPreview Preview, string[] Clips)>(4);
        for (int start = 0; start < creatures.Length && render.Active; start += 4)
        {
            try
            {
                for (int i = start; i < Math.Min(start + 4, creatures.Length) && render.Active; i++)
                {
                    var creature = creatures[i];
                    SpineWarmupPreview preview = null;
                    try
                    {
                        using var phase = FrameTrace.Measure("room.spine.copy");
                        if (!GodotObject.IsInstanceValid(creature) || !creature.IsInsideTree() || creature.IsQueuedForDeletion()
                            || !creature.HasSpineAnimation) continue;
                        if (creature.Visuals?.SpineBody?.BoundObject is not Node2D body || !GodotObject.IsInstanceValid(body)) continue;
                        using var script = body.GetScript();
                        if (script.VariantType != Variant.Type.Nil) continue;
                        preview = SpineWarmupPreview.Create(body);
                        if (preview == null) continue;
                        var clips = SpineWarmupPreview.SelectCombatClips(preview.GetAnimationNames());
                        if (clips.All(name => name == null)) continue;
                        var node = preview.Node;
                        node.Visible = true;
                        node.Position = room.GetViewport().GetVisibleRect().Size * new Vector2(0.5f, 0.65f);
                        render.Surface.AddChild(node);
                        previews.Add((preview, clips));
                        preview = null;
                    }
                    catch (Exception error)
                    {
                        PatchHelper.Log($"Room Spine copy skipped: {error.GetType().Name}: {error.Message}");
                    }
                    finally { preview?.Dispose(); }
                }
                for (int pose = 0; pose < 3 && render.Active; pose++)
                {
                    bool sampled = false;
                    foreach (var (preview, clips) in previews)
                    {
                        if (!render.Active) return;
                        string name = clips[pose];
                        if (name == null) continue;
                        try
                        {
                            using var phase = FrameTrace.Measure("room.spine.sample", name);
                            float duration = preview.Play(name, loop: false);
                            preview.Sample(duration * 0.35f);
                            sampled = true;
                        }
                        catch (Exception error)
                        {
                            PatchHelper.Log($"Room Spine pose skipped: clip={name} error={error.GetType().Name}: {error.Message}");
                        }
                    }
                    if (sampled) await render.WaitForDrawAsync();
                }
            }
            finally
            {
                foreach (var (preview, _) in previews) preview.Dispose();
                previews.Clear();
            }
        }
    }
}
