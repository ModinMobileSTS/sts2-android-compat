#nullable enable
using System.Collections.Generic;
using Godot;

namespace STS2Mobile.Patches.Render;

// The game-over screen and its pictures are loaded synchronously at the moment the player dies, which freezes
// slow devices for a while. Once a run is active, load them on a background thread and keep them referenced so
// that Godot's resource cache hands them out instantly when the screen opens.
internal static class GameOverPreloader
{
    private static readonly List<string> Pending = [];
    private static readonly List<Resource> Loaded = [];
    private static bool _started;

    private static IEnumerable<string> Paths()
    {
        yield return "res://scenes/screens/game_over_screen.tscn";
        yield return "res://scenes/screens/game_over_screen/score_line.tscn";
        yield return "res://scenes/screens/game_over_screen/badge.tscn";
        foreach (var image in new[]
                 {
                     "score_ascension", "score_boss", "score_elite", "score_floor", "score_gold",
                     "badge_bronze", "badge_silver", "badge_gold", "badge_elite", "badge_speedy"
                 })
            yield return $"res://images/ui/game_over_screen/{image}.png";
    }

    public static void Hook() => RenderPatches.OnEveryFrame(Update);

    private static void Update()
    {
        if (!RenderOptions.PreloadGameOverScreen || Engine.GetMainLoop() is not SceneTree tree) return;

        if (!_started)
        {
            // Wait until a run is active, so this never competes with startup loading
            if (tree.Root.GetNodeOrNull("Game/RootSceneContainer/Run") == null) return;
            _started = true;
            foreach (var path in Paths())
            {
                if (!ResourceLoader.Exists(path)) continue;
                if (ResourceLoader.LoadThreadedRequest(path) == Error.Ok) Pending.Add(path);
            }
            PatchHelper.Log($"Game-over screen: background loading {Pending.Count} resource(s)");
            return;
        }

        for (var i = Pending.Count - 1; i >= 0; i--)
        {
            var status = ResourceLoader.LoadThreadedGetStatus(Pending[i]);
            if (status == ResourceLoader.ThreadLoadStatus.InProgress) continue;
            if (status == ResourceLoader.ThreadLoadStatus.Loaded && ResourceLoader.LoadThreadedGet(Pending[i]) is { } resource)
                Loaded.Add(resource);
            Pending.RemoveAt(i);
            if (Pending.Count == 0) PatchHelper.Log($"Game-over screen: {Loaded.Count} resource(s) ready");
        }
    }
}
