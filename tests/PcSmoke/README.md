# PC smoke tests for the Performance options

These tests check that the game still works with the Performance options on. They are not speed tests. They run
in the Steam PC game, which is the same game version as the Android target, and need no save files.

A small test mod builds the `Patches/Render` code and `RenderSelfTest` for PC. When the game shows its main menu,
the test mod does the following:

1. It starts runs that are never saved.
2. It jumps to each scenario with the game's own debug console (`fight`, `ancient`, `room`, `card`, `energy`).
3. It checks every scenario under every graphics preset.

| Scenario | Checks |
| --- | --- |
| neow | Neow is drawn when a new run opens on it |
| kaiser-crab | the boss background is not flattened and its Spine parts are drawn; cards are dealt |
| tezcatara | Tezcatara is drawn in her event |
| slimes, gremlin-merc | the fight starts and cards are dealt |
| defect-charge-battery | Charge Battery can be played and finishes, so the game does not get stuck |
| shop | the shop opens and its items show |

Every scenario also fails when the game logs an error or throws an exception that nothing catches. The Default
preset changes nothing, so a scenario that fails only on the lower presets points at our options.

## Run

Steam must be running and the game must be closed. Then run, in PowerShell:

```powershell
.\tests\PcSmoke\run-pc-smoke.ps1
.\tests\PcSmoke\run-pc-smoke.ps1 -Preset potato -Scenario neow,defect-charge-battery
```

The script does the following:

1. It builds the mod and copies it to `<game>\mods\STS2PcSmoke`.
2. It starts the game through Steam and waits for the game to close by itself.
3. It prints PASS or FAIL for each scenario and copies the report and the screenshots to `tests/PcSmoke/results/`.
4. It removes the mod again. Use `-Keep` to leave the mod installed.

The script exits with code 1 when anything failed.

The mod keeps its settings in its own folder, so the tests never change your `settings.save`. Mods you
enabled in the game load as well. Use `-GameDir` when the game is not in the default Steam folder.
