using System;
using System.Linq;
using Mono.Cecil;
using Mono.Cecil.Cil;

public partial class Main
{
    // Optional, read-only gate against locally supplied commercial DLLs. Never
    // load their types into the Godot process or execute game static constructors.
    private static void CheckOriginalContracts()
    {
        var references = Environment.GetEnvironmentVariable("STS2_FRAME_REFERENCE_DLLS");
        if (string.IsNullOrWhiteSpace(references)) return;
        foreach (string path in references.Split(';', StringSplitOptions.RemoveEmptyEntries))
        {
            using var assembly = AssemblyDefinition.ReadAssembly(path);
            var types = assembly.MainModule.Types;
            if (assembly.MainModule.Mvid.ToString() is "5ea39e07-070b-4c4e-a0a4-4ba0e29ff9a5" or "6672e056-6803-48b0-bd60-8036a84e7fbd")
            {
                foreach (string root in new[] { "Rooms.NTreasureRoom", "Vfx.Utilities.NVfxParticleSystem" })
                {
                    var type = types.Single(t => t.FullName == "MegaCrit.Sts2.Core.Nodes." + root);
                    Require(type.Methods.Any(m => m.Name == "_Ready" && m.IsPublic && m.IsVirtual && !m.IsStatic
                        && !m.HasParameters && m.ReturnType.MetadataType == MetadataType.Void && m.HasBody),
                        $"Missing floor particle emission boundary: {path}: {root}");
                }
            }
            if (assembly.MainModule.Mvid == new Guid("6672e056-6803-48b0-bd60-8036a84e7fbd"))
            {
                var loader = types.Single(type => type.FullName == "MegaCrit.Sts2.Core.Assets.PreloadManager");
                foreach (string method in new[] { "LoadRunAssets", "LoadActAssets", "LoadRoomAssets" })
                {
                    var state = loader.NestedTypes.Single(type => type.Name.StartsWith($"<{method}>d__", StringComparison.Ordinal));
                    var body = state.Methods.Single(m => m.Name == "MoveNext").Body;
                    Require(body.Instructions.Count(i => i.OpCode == OpCodes.Call && i.Operand is MethodReference call &&
                        call.FullName == "System.Void System.GC::Collect()") == 1, $"Unknown collection boundary: {path}: {method}");
                }
            }
            var room = types.Single(type => type.FullName == "MegaCrit.Sts2.Core.Rooms.AbstractRoom");
            var enter = room.Methods.Single(method => method.Name == "Enter");
            var manager = types.Single(type => type.FullName == "MegaCrit.Sts2.Core.Runs.RunManager");
            var entering = manager.NestedTypes.Single(t => t.Name.StartsWith("<EnterRoomInternal>d__", StringComparison.Ordinal));
            var entry = entering.Methods.Single(m => m.Name == "MoveNext").Body.Instructions;
            var invocation = entry.Single(i => i.Operand is MethodReference call && call.FullName == enter.FullName);
            Require(!enter.IsStatic && !enter.IsVirtual && enter.ReturnType.FullName == "System.Threading.Tasks.Task" &&
                enter.Parameters.Count == 2 && enter.Parameters[0].ParameterType.FullName == "MegaCrit.Sts2.Core.Runs.IRunState" &&
                enter.Parameters[1].ParameterType.MetadataType == MetadataType.Boolean &&
                invocation.Next.Operand is MethodReference { Name: "GetAwaiter" } &&
                entry.SkipWhile(i => i != invocation).Any(i => i.Operand is MethodReference { Name: "GetResult" }),
                $"Room setup is no longer awaited before RunManager resumes: {path}");
            var clickable = types.Single(type => type.FullName == "MegaCrit.Sts2.Core.Nodes.GodotExtensions.NClickableControl");
            Require(clickable.Fields.Any(f => f.Name == "_isPressed" && f.FieldType.MetadataType == MetadataType.Boolean),
                $"Unsupported menu button press state: {path}");
            var session = types.Single(type => type.FullName == "MegaCrit.Sts2.Core.Assets.AssetLoadingSession");
            Require(session.Fields.Any(f => f.Name == "_vfxLoading" && f.FieldType.FullName == "System.Boolean"),
                $"Unsupported VFX poll state: {path}");
            foreach (string name in new[] { "FinalizeLoading", "ProcessLoadingQueue", "CheckLoadingStatus", "ProcessVfxQueue" })
            {
                var method = session.Methods.Single(candidate => candidate.Name == name);
                var il = method.Body.Instructions;
                int index = -1;
                for (int i = 0; i < il.Count; i++)
                    if (il[i].Operand is MethodReference call && call.Name == "TryDequeue" && call.DeclaringType.FullName.StartsWith("System.Collections.Generic.Queue`1")) { index = i; break; }
                Require(method.ReturnType.FullName == "System.Void" && !method.Body.HasExceptionHandlers && index >= 3
                    && il[index - 3].OpCode == OpCodes.Ldarg_0 && il[index - 2].OpCode == OpCodes.Ldfld
                    && (il[index - 1].OpCode == OpCodes.Ldloca || il[index - 1].OpCode == OpCodes.Ldloca_S),
                    $"Unsupported original queue guard shape: {path}: {name}");
            }
            foreach (var spec in new[] { ("NDamageNumVfx", "AnimVfx", "_tween"), ("NHitSparkVfx", "FlashAndFree", "_creatureNode"), ("NShivThrowVfx", "PlaySequence", "_cts"), ("NBigSlashVfx", "PlaySequence", "_cts"), ("NFireBurstVfx", "PlaySequence", "_cts") })
            {
                var type = types.Single(candidate => candidate.FullName == "MegaCrit.Sts2.Core.Nodes.Vfx." + spec.Item1);
                Require(type.Methods.Any(method => method.Name == spec.Item2 && method.ReturnType.FullName == "System.Threading.Tasks.Task")
                    && type.Fields.Any(field => field.Name == spec.Item3), $"Unsupported original playback/reset shape: {path}: {spec.Item1}");
                if (spec.Item1 is "NBigSlashVfx" or "NFireBurstVfx")
                    Require(type.Fields.Any(field => field.Name == "_cts"
                        && field.FieldType.FullName == "System.Threading.CancellationTokenSource"),
                        $"Unsupported original particle VFX cancellation type: {path}: {spec.Item1}");
                Require(type.Methods.Where(method => method.IsStatic && method.Name == "Create" && method.HasBody)
                    .Any(method => method.Body.Instructions.Any(instruction => instruction.Operand is GenericInstanceMethod call
                        && call.Name == "Instantiate" && call.DeclaringType.FullName == "Godot.PackedScene"
                        && call.GenericArguments.Count == 1 && call.GenericArguments[0].FullName == type.FullName)),
                    $"Original VFX factory lacks expected instantiation: {path}: {spec.Item1}");
            }
            var shiv = types.Single(type => type.Name == "NShivThrowVfx");
            Require(shiv.Fields.Any(field => field.Name == "_modulateParticles"
                && field.FieldType.FullName == "Godot.Collections.Array`1<Godot.GpuParticles2D>"), $"Unsupported original tint shape: {path}");
            Godot.GD.Print($"PASS original queue/VFX contracts: {path}");
        }
    }
}
