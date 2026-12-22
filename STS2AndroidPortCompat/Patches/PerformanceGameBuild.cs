using System;
using System.Reflection;

namespace STS2Mobile.Patches;

// Performance rewrites depend on the actual game IL, not the compatibility pack
// selected in the launcher. A shared reference flavor can cover multiple builds.
internal static class PerformanceGameBuild
{
    internal static bool IsCompatible(Assembly assembly) => Series(assembly) != 0;

    internal static int Series(Assembly assembly)
    {
        if (assembly == null || assembly.IsDynamic || assembly.GetName().Name != "sts2") return 0;
        return assembly.ManifestModule.ModuleVersionId.ToString() switch
        {
            "623673a3-2f6a-4e15-a560-4f44f2297867" or // 0.103.2
            "530212c8-acd8-4187-8814-3f9ca9614a6b" => 103, // 0.103.3
            "cd2cd6cd-b45a-4a44-8227-eafbd4fd716f" or // 0.106.1 Steam
            "a82737d6-1817-47d2-9016-72c549a54b1d" => 106, // 0.106.1 reference (class state machines)
            "c06f074b-2dfe-4fc2-b681-717960ae6093" or // 0.107.0
            "97f10687-c306-4798-ab75-8b9f23f34dfb" => 107, // 0.107.1
            "f7d2a9e0-f1ae-4213-b874-1504473aaedb" => 108,
            "a49d3537-5a42-4dcd-9877-663e394f2b44" or // 0.109.0
            "db296a8d-d1db-4f9a-b229-9e9a5bb4d47e" => 109, // 0.109.1
            "fc7d1cd0-3eb8-4bc1-be64-afffa905aab8" or // 0.110.0
            "c0f649b8-8d57-4a9c-8b07-21aece97dca0" => 110, // 0.110.1
            "73b63ee0-6c0a-47bb-b0d1-b21f6d94222e" or // 0.111.0
            "a5742661-f95f-4ba1-8b21-18dedf86422b" => 111, // 0.111.1
            "ad562b4e-7352-4ca2-ae45-0ff44cd284bc" or // 0.113.0
            "9d417b39-1d40-4fc7-b993-28acdc29e151" => 113, // 0.113.1
            "5ea39e07-070b-4c4e-a0a4-4ba0e29ff9a5" => 114,
            "6672e056-6803-48b0-bd60-8036a84e7fbd" => 115,
            _ => 0
        };
    }
}
