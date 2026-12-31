using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Godot;

namespace STS2Mobile.Patches;

// On Vulkan, assigning a GPUParticles2D process material requests its RID and
// can synchronously compile a compute pipeline. Loading the scene alone does not.
internal sealed class VulkanParticleWarmup
{
    private readonly HashSet<ulong> _seen = new();
    private int _nodesLeft = 128;
    private int _materialsLeft = 24;

    internal static async Task PrepareAsync(CanvasItem cover, string[] paths)
    {
        bool Covered() => GodotObject.IsInstanceValid(cover) && !cover.IsQueuedForDeletion() && cover.IsVisibleInTree();
        if (!Covered() || RenderingServer.GetCurrentRenderingDriverName() != "vulkan") return;

        var pass = new VulkanParticleWarmup();
        var tree = cover.GetTree();
        ulong started = Time.GetTicksMsec();
        int prepared = 0;
        foreach (string path in paths)
        {
            try
            {
                if (ResourceLoader.GetCachedRef(path) is not PackedScene scene) continue;
                foreach (var material in pass.Collect(scene))
                {
                    // Each driver call is indivisible. Let the loading screen draw
                    // between calls, not just between whole effects.
                    using (FrameTrace.Measure("vulkan.particles", path))
                        if (material.GetRid().IsValid) prepared++;
                    await tree.ToSignal(tree, SceneTree.SignalName.ProcessFrame);
                    if (!Covered()) return;
                }
            }
            catch (Exception error)
            {
                PatchHelper.Log($"Vulkan particle preparation skipped {path}: {error.Message}");
            }
        }
        PatchHelper.Log($"Vulkan impact particles: prepared={prepared} elapsed_ms={Time.GetTicksMsec() - started}");
    }

    // Nested emitters receive the child scene's default first, then the parent
    // override. Both assignments can compile, even if only the latter is drawn.
    internal IEnumerable<ParticleProcessMaterial> Collect(PackedScene root)
    {
        var pending = new Stack<PackedScene>();
        pending.Push(root);
        while (pending.Count > 0 && _nodesLeft > 0 && _materialsLeft > 0)
        {
            var scene = pending.Pop();
            if (!_seen.Add(scene.GetInstanceId())) continue;
            var state = scene.GetState();
            int count = Math.Min(state.GetNodeCount(), _nodesLeft);
            _nodesLeft -= count;
            for (int node = 0; node < count; node++)
            {
                if (state.GetNodeInstance(node) is PackedScene child) pending.Push(child);
                int properties = state.GetNodePropertyCount(node);
                for (int p = 0; p < properties; p++)
                {
                    using var name = state.GetNodePropertyName(node, p);
                    if (name != "process_material") continue;
                    using var value = state.GetNodePropertyValue(node, p);
                    if (value.VariantType != Variant.Type.Object || value.AsGodotObject() is not ParticleProcessMaterial material
                        || !_seen.Add(material.GetInstanceId())) break;
                    using var script = material.GetScript();
                    // Never normalize a 3D material, duplicate a local resource or run a script.
                    if (script.VariantType == Variant.Type.Nil && material.ParticleFlagDisableZ && !material.ResourceLocalToScene)
                    {
                        yield return material;
                        if (--_materialsLeft == 0) yield break;
                    }
                    break;
                }
            }
        }
    }
}
