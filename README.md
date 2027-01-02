# Android port compatibility MOD

This directory contains the first editable skeleton for the extracted Android
compatibility MOD / Harmony patcher. It is intentionally not a copy of the old
full game source.

Current implementation (`STS2AndroidPortCompat`):

- `ModEntry` exposes the same unmanaged entrypoints used by the reference
  launcher (`InitializeGodotSharp`, `Apply`).
- `InvariantPluralPatches` restores language-specific plural forms in cards,
  relics and other formatted text on CoreCLR without ICU. It leaves normal
  culture data, custom plural rules and explicit language choices intact.
  Run `LD_PRELOAD=libgcc_s.so.1 dotnet run --project tests/InvariantPlural.Tests`
  on Linux with .NET 11 and the launcher's staged Harmony assemblies, or
  with .NET 9 and matching `-p:HarmonyReferenceDir=...` references.
  Repeat with `-p:InvariantGlobalization=false` for the ICU path.
  The test uses the public SmartFormat 3.3.0 package, not game assets.
- `PlatformPatches` disables desktop Steam/Sentry/platform paths.
- `RunHistoryPatches` keeps persisted `PlatformType.Steam` run histories readable
  without loading desktop `steam_api64`: only history-screen identity lookups use
  the Android/null-platform ID and cached-name fallback, while Steam transport
  and lobby behavior still use the original game flow. Bionic Steam additionally
  forwards lobby-invite callbacks to the original `SteamJoinCallbackHandler`.
- `ReleaseInfoPatches` reads `release_info.json` from the imported private
  payload at `OS.GetDataDir()/game/release_info.json`.
- `AndroidSettingsBridge` reads extra-settings JSON from
  `OS.GetDataDir()/default/1/settings.save` without requiring PC `SettingsSave`
  to contain Android-only fields.
- `AndroidSettingsPatches` maps companion JSON fields that also exist in the PC
  `SettingsSave` (`aspect_ratio`, `vsync`, `msaa`, `fps_limit`, `fullscreen`),
  maps companion `mod_settings.mods_enabled` / `mod_list` / legacy
  `disabled_mods` into the runtime `ModSettings`, and merges Android-only JSON
  keys back after PC `SettingsSave` serialization would drop them.
- `DisplaySettingsPatches` applies Android-only companion fields for FPS, global
  content scale, UI font scale, and landscape orientation. It is the sole
  coordinator for root-window `ContentScaleMode`, `ContentScaleAspect`, and
  `ContentScaleSize`; logical layout always uses `CanvasItems`, with the ownership
  order `FixedAspect > UiScaleAuto`. Auto uses the UI-scale target and fixed
  aspect uses its corresponding fixed target. `fullscreen_render_size` never owns
  or replaces that logical target and Java no longer forwards it as Godot
  `--resolution`; changing it in the in-game settings immediately resizes only the
  root renderer render target. After all high-level `ContentScale*` setters finish,
  the coordinator applies `RenderingServer.ViewportSetRenderDirectToScreen(false)`,
  `ViewportSetSize()`, and `ViewportSetGlobalCanvasTransform()`. The scene `Window`,
  its input transform, and the Android `Surface` stay unchanged. Do not use
  `SurfaceHolder.setFixedSize()` or `ViewportAttachToScreen()` for this path.
  `0x0` restores both the native attachment-sized render target and the base canvas
  transform. A non-zero preset is a minimum reference rectangle: the effective
  target keeps the current native attachment aspect and uses Expand-style coverage
  (for example, native `2400x1080` plus `1280x720` becomes `1600x720`). The custom
  longest-dimension cap is `max(4096, native longest dimension)`. Root-window
  `SizeChanged`, application resume, and consistency repair reapply the renderer
  state after logical setters. Ownership is published before
  any compare-before-set Window mutation, reentrant requests are coalesced, and
  application resume schedules one deferred runtime apply instead of rebuilding the
  viewport from focus notifications. `UiScalePatches` only supplies the Auto target
  and requests a single-flight recalculation; it never writes `ContentScale*` directly.
  `global_scale` remains an independent `ContentScaleFactor` under every owner,
  and UI font scale remains independent.
  Each resume generation performs one deferred consistency check and at most one
  compare-before-set repair; stale targets are rejected by revision and a failed
  final check only logs a warning instead of entering a viewport rebuild loop.
- `MerchantLayoutPatches` animates the shop panel's anchor-relative offset against
  the inventory's live Control height, not the root `ContentScaleSize`. Global
  scale and UI scale can be applied before opening, after opening, or during the
  animation without a stale absolute Y target pushing the bottom row offscreen.
  Item sizes, purchase behavior, and the original easing remain unchanged; this
  does not shrink oversized content to fit arbitrarily high zoom levels.
  With the v0.113+ payloads, closing or reopening the shop cancels the opening
  animation through the original tween waiter. Touch confirmation waits for
  the original purchase task before accepting another selection in that shop.
- `MobileHandLayoutPatches` applies the companion `show_more_hand_card_text` /
  `show_more_hand_card_text_lift_height_percent` hand lift as a Harmony
  post-layout offset without rebuilding the game body.
- `RenderPerformancePatches` applies the render savings in `Patches/Render/`.
  Savings with no visible change are always on: the room stops rendering behind
  the map and full-screen menus, the idle transition rect and idle main-menu blur
  are hidden, card portraits without a material skip their CanvasGroup offscreen
  buffer, the game-over screen is loaded in the background during a run, and
  the Timeline epoch slots re-render their blurred viewports only after a change.
  Savings that change the look are `render_*` companion fields in their own
  "Performance" settings tab, next to Mobile, set at once by a Potato / Low /
  Balanced / Default preset: combat and Neow background particles, animation and
  flattening into one texture, scenery and attack effects, full-screen effects,
  the shop behind its item list, a plain submenu backdrop, the character-select
  portrait and Timeline effects. The visual effect patches are ported from
  Simplified Visuals by exscape (MIT, `Patches/Render/LICENSE-SimplifiedVisuals.txt`).
  The tab texts are in all 16 game languages (`RenderText*.cs`); names of game
  things come from the game's own localization. The patches find game classes by
  name, so they build for every target; a missing member only disables that
  feature. The per-frame watchers start from an `NGame._Ready` postfix, not
  during early init. The Mobile and Performance panels follow their rows'
  height, so they no longer scroll into empty space.
- `DevTools/` hosts the file-based Java bridge for the in-game overlay. It is
  started independently from optional version-specific feature patches, writes a
  `launcher/devtools/host.json` ready marker, and answers protocol-2 requests in
  their own atomic `response-<uuid>.json` files (while retaining legacy
  `response.json` compatibility): reflection inspector, collapsible Godot scene
  tree, nested Godot object / node property inspection, and temporary GDScript execution
  with non-Nil result capture,
  companion settings runtime apply, and overlay quick-restart.
- `QuickRestartPatches` adds the built-in Android retry button on the pause menu
  when `quick_sl_enabled` is true and no external Quick Restart UI mod is loaded;
  it waits for pending run-save work, awaits saved-run setup before loading the
  new run, and fades back in on failure so async restart errors do not leave a
  permanent black transition screen.
- `ExternalSettingsPatches` adds a fallback in-game settings row that opens the
  Java companion settings shell, redirects game Quit back to the settings shell,
  and applies the companion `pending_unlock_all.flag` command.
- `ModLoaderPatches` uses the selected profile's local MOD directory and skips
  Steam mod enumeration. It honors the game's startup skip gates and, in
  v0.115.0, preserves its startup log path and once-only initialization guard.
  Runtime manifest aliases accept only file basenames and never follow symlinks.
  Declared DLL/PCK probes prefer an exact match and otherwise accept one
  unambiguous case-insensitive sibling without renaming it. `[ModLoad]` in
  the log distinguishes registration, actual file loading and initializer
  results. A MOD may still disable a feature internally. Pass a matching
  `-p:CompatReferenceDir=...` to `ModManifestAlias.Tests` to exercise the
  original loader contracts instead of the synthetic regressions.
  On ARM64 CoreCLR 11, path loads of unsigned x64 IL-only DLLs in this MOD
  directory use private copies. `Assembly.Location` still points at the MOD's
  own resources. Native and signed images are not converted. Run
  `DOTNET_BIN=/path/to/dotnet11 tools/test-coreclr-harmony.sh` with the paired
  launcher BCL for the loader and legacy `PlatformTriple` regressions.
  Run `dotnet run --project tests/ModManifestAlias.Tests/ModManifestAlias.Tests.csproj`
  for isolated path and startup regressions (no game assemblies required).
- `ModelDbInitPatch` keeps early vanilla models in a shadow registry until
  phase 1. Canonical-dictionary keyed reads cover generic, Type, ID and
  category lookups without patching shared generic method bodies. Existing
  canonical values and original casts/errors take precedence. Publication
  preserves object identity and removes the temporary read prefixes.
- `DeferredModPatchQueue` protects Android/Mono from user-MOD patches that
  eagerly initialize STS2 UI/Godot/model types or read ModelDb before
  essential startup. It covers direct `PatchProcessor.Patch()`, the
  per-target private `PatchClassProcessor.ProcessPatchJob()` path used by
  `Harmony.PatchAll()`, and `HarmonyTargetMethods` / `HarmonyTargetMethod`
  factories whose target discovery reads ModelDb. It also defers resource
  types whose static initialization reads models or consumes modded pools,
  including helper and iterator calls. ID-only discovery and safe registration
  remain immediate; unsafe jobs retain their original Harmony owner, patch lists,
  ordering, and per-target prepare/cleanup flow and replay once after
  model/network type initialization. A synthetic `sts2` fixture regression
  is available through `tools/test-deferred-mod-patch-queue.sh`; it covers
  direct patches, PatchAll jobs, target factories, resource cctors, pool
  registration/freeze boundaries, failure isolation and duplicate-flush idempotence.
- `ShaderCompatibilityPatches` loads `port_compat.pck` and applies a finite, explicit
  resource-path allowlist of handwritten Godot 4 canvas-item variants when
  `shader_compatibility_mode` is enabled. Screen-sensitive variants retain their
  `SCREEN_UV`/screen-texture path and must not degrade to a solid white or black
  output; this is a visual contract, not a claim of GPU-identical output. A loaded
  replacement `Shader` may be reused, but every CanvasItem receives its own
  duplicated `ShaderMaterial`, so per-node uniforms and the original shared
  material stay isolated. The current variant set includes card portrait and
  non-Ancient canvas-group blur, water reflection, flipbook/row-flipbook,
  screen chromatic aberration, HSV, scry reveal, rest-site light, Vantom oil,
  and hash-allowlisted generated fire/VFX variants. `SceneTree.NodeAdded` only
  observes CanvasItem nodes; Spine slot materials and material assignments that
  happen outside the deferred NodeAdded batch are not automatically covered.
  Known `AssetCache.GetMaterial()` and `NCard.Reload()` repair paths explicitly
  bind replacement material copies; the current integration exposes no generic
  late-material helper, so callers must not assume arbitrary dynamic assignments
- Crystal Sphere keeps the compatibility shader enabled while rebinding both
  `NCrystalSphereMask`'s cached material and its displayed material during the
  deferred replacement. Cell-fade parameters and time continue to reach the same
  copy, including when compatibility is enabled after cells were already revealed.
  Native pixel regression coverage is in `tests/FramePreparation.Tests`.
- **Power optimization** uses the existing `android_power_saving_mode` setting and defaults to on when absent.
  With a matching engine, it also reduces repeated CPU work in text, cards,
  drawing, animations, resource reads and audio. Dynamic effects and game logic
  keep their timing; unrecognized and modded inputs use the original paths
  where a fast path requires stock content.
  The launch snapshot respects a saved opt-out. It reduces background particles, fog, lights, selected impact
  sparks and screen distortion without changing the frame cap or viewport.
  The pack matches stock shader bodies and their included helpers across game
  versions. It substitutes cheaper water, flame, attack, form and card effects,
  skips idle menu blur and finished damage vignettes, and preserves the game's
  original playback. This does not require shader compatibility. Unrecognized
  programs do not opt into these replacements. `STS2_FRAME_POWER_PCK` enables
  additional original-resource checks in `tests/FramePreparation.Tests`.
  Particle variants reduce the active count in dense streams, mist, sparks,
  bursts and secondary accents. Some drifting motes and flashes use simpler
  motion. Game-driven completion, coin and healing amounts are not scaled.
  It also simplifies selected decorative effects on Spine characters, including
  mods. Dark flames such as the Necrobinder's and Osty's keep both moving
  distortion layers. The matching Android engine can downsample large scenery, effect and
  Spine textures before upload. OpenGL ES can combine adjacent compatible
  attachments without skipping poses, changing slot order or retiming events.
  With the paired runtime, weighted meshes use GPU skinning when their work
  outweighs a separate draw. Complex joints, clipped meshes, deformations and
  custom materials use CPU skinning. On OpenGL ES, supported Underdocks fights
  render distant scenery separately at 75% size, normally at 24 Hz. Actors,
  card values and UI remain live. Paused single-player rooms can reuse a still
  image behind overlays, and stationary grid cards can reuse their portrait
  and frame. Close the overlay or move a card to restore live drawing. See the
  launcher's native build notes for Spine licensing and optional GPU tests.
- The same shader-compatibility switch enables a narrow Android/Maleoon workaround
  only with the actual `gl_compatibility` renderer. At `NEnergyCounter.Create()`
  return, before tree entry, the known built-in Ironclad front energy-ember emitter
  receives a shallow `ParticleProcessMaterial` copy with only turbulence disabled.
  Original scene identities, embedded material provenance, one-shot playback and
  absence of a custom particle script are required. Shared materials, other emitters,
  particle counts/timing and combat logic stay unchanged; custom MOD resources and
  Vulkan/non-Maleoon runtimes are excluded. Repeated settings application is
  idempotent; disabling stops future replacements but restoring existing copies
  requires restarting the game. Native boundaries are covered by
  `tests/FramePreparation.Tests`; desktop OpenGL does not certify Huawei drivers.
- Inline VisualShader resources with no stable resource path are handled only by
  an exact generated-code SHA-256 allowlist plus a built-in source identity prefix
  (`res://scenes/`, `res://images/`, or `res://shaders/`). `res://mods/`,
  `res://user/`, and other roots are excluded; a hash match alone is not enough.
  The allowlist is audited against the v0.111.0 generated code and does not
  provide a generic arbitrary-inline fallback. It intentionally keeps the original
  `canvas_group_mask_blur.gdshader` card/Ancient-card face shader and does not
  ship the old mobile substitute because it can render Ancient card faces solid
  white.
- `AndroidSettingsMerge` preserves `android_compat_pack_enabled` when the game
  serializes settings, including an explicit `false`. A later launch must not
  silently re-enable compatibility because the PC serializer omitted this key.
  Consumer round-trip: `tests/AndroidSettingsMerge.Tests`.
- With low-level optimizations on, the RitsuLib combat fix recognizes the redundant
  dynamic scan and the original rejection path, not a list of release numbers.
  It skips the scan only when an incomplete static assembly already requires the
  full listener list. Playability, costs and MOD callbacks are still evaluated live.
  For the recovery and patch-conflict regression, run `tests/CombatHotPath.Tests`
  in a fresh process with `--ritsu <variant/STS2-RitsuLib.Runtime.dll> <game-reference-dir>`
  using a trusted extracted release with its `shared/` directory intact.
- With the matching Android runtime, GLES startup scans exclude inputs
  identified as external packs. Required game input failures still prevent
  a cache hit. First-turn preparation can include installed combat observers
  within the existing MOD budget; it never runs callbacks to warm them up.
- Swipe vertically on overflowing main-menu buttons to scroll without selecting
  an entry. No MOD is required. A custom scrolling list such as RitsuLib's
  retains its own layout, limits and animation. Regression: `tests/FramePreparation.Tests`.
- `TouchInputPatches` adds the first touch-friendly card-play cancellation path
  for releases outside the play zone / untargeted releases.
- `MobileTapPreviewPatches` adds a first-pass tap-to-lift card preview flow using
  companion `touch_lift_preview` / `touch_lift_retap_action` settings.
  Rejected untargeted play-zone taps and play-configured retaps reuse the payload's
  localized failure dialogue and thought bubble, then lower the card instead of
  re-pinning it. Residual hover is suppressed until exit; an explicit new selection
  can play normally once resources are sufficient. Regression: `tests/MobileHotPath.Tests`.
- `MobileReactionButtonPatches` injects the Android reaction-wheel button while
  reusing the payload's reaction synchronizer. Android detection accepts either
  the mobile feature tag or the Android OS name, and networking lifecycle hooks
  refresh visibility immediately. Visible multiplayer lobby/player containers
  and ready/wait overlays keep the button available before the run starts.
  Because the compat assembly uses plain `Microsoft.NET.Sdk` without the game's
  Godot source-generated virtual callback dispatch, the dynamic button connects
  `Control.gui_input` and `Timer.timeout` signals explicitly; an `NGame._Input`
  postfix forwards active-pointer drag and release events. Button and wheel
  centers are resolved in viewport coordinates with the full CanvasItem
  transforms, then the wheel correction is converted back into its parent's
  coordinates. Before dispatch, that viewport center is also inverted through
  `NReactionContainer.GetGlobalTransformWithCanvas()` so the payload's
  `DoLocalReaction` receives control-space coordinates for both the local
  animation and existing normalized network message. On first show, the compat
  path captures every anchored wedge's live neutral position and refreshes the
  payload's `_defaultPosition` after responsive wheel-size changes; selection
  still moves one wedge radially, but deselection and a full sweep return all
  eight wedges to stable baselines. Diagnostics cover platform, setting,
  network, scene, geometry, press, wheel requested/actual centers, alignment
  error, dispatch viewport/control positions, stale payload wedge delta, reset
  correction, release/react, and failures while single-player stays hidden.
  The 250ms visibility timer queries a small `MobileReactionSurfaceTracker` index,
  not the scene tree. The index seeds once and follows `SceneTree.NodeAdded` /
  `NodeRemoved`; hidden ancestors and current scene/overlay ownership remain part
  of visibility checks. Disabling the setting or leaving the tree disconnects and
  clears the index; reentry seeds it again. Do not restore recursive `GetChildren()`
  polling: it allocates native-array/name wrappers even in single-player with the
  button hidden. Regression coverage lives in `tests/MobileReactionButton.Tests`.
- `AndroidInputCompatPatches` bridges Android back-button, two-finger inspect
  right-click, and trigger-axis controller compatibility into original input.
  LT/RT release correctly even when Android reports half-scale at rest. The
  game handles the bindings in both input modes; the right stick stays separate.
  Button-only L2/R2 controllers also need the updated launcher.
  Each Android Back gesture cancels or pauses once, including rapid consecutive
  gestures. Keyboard Escape keeps its original bindings and press/release events.
- `ExtendedMultiplayerRoomPatches` keeps the original multiplayer synchronizers
  authoritative while extending client room UI beyond the four prebuilt slots:
  treasure rooms create and lay out one holder per synchronized relic, use a
  bounded default focus target, spread award/fight hands around the screen, and
  rest sites create one ordered character container per player. A commercial-
  code-free synthetic regression is available through
  `tools/test-extended-multiplayer-rooms.sh`.
  Older payloads without `_relicContainer` use the existing `Container` child;
  default-focus protection does not depend on that optional field. Run the
  synthetic runner and native `FramePreparation.Tests` with both default and
  `-p:LegacyTreasureShape=true` shapes. These fixtures do not replace real-game
  multiplayer verification of animation/completion and network synchronizers.
- `LanMultiplayerPatches` bridges companion LAN settings while leaving the
  original `MessageTypes` ID assignment and `NetMessageBus`
  serialization/deserialization untouched. It adds configured compatibility
  mod names to multiplayer checks, honors persistent/custom LAN player IDs,
  replaces the no-Steam join screen with host/port input, and hosts ENet games
  with a limit of 2–7 players including the host for new lobbies. Daily keeps
  four; loaded games retain space for the saved roster. The v0.111.0 and
  v0.111.1 targets pass
  `PeerVersionInfo.LocalDefault()` into the original host/client services and
  let the original transport-level `HandshakeManager` own version, ModelDb
  hash, and MOD compatibility validation.
- In-game Android settings expose the launcher's display refresh-rate modes:
  `android_display_refresh_rate_mode=high/60hz/system`, with high refresh as the
  default. Changes call the Java Activity bridge immediately, and
  `AndroidSettingsMerge` preserves the string through the game's typed settings
  save. Legacy booleans migrate in the launcher; no legacy key is written back.
  A 60Hz request requires an exposed compatible target; follow-system clears the
  app's Window/Surface request. Neither mode changes the game's FPS cap or VSync.
- Layout scale subscriptions are owned by scene-node lifetime: detach on
  `TreeExiting`, restore on reentry, and ignore repeated Ready registration.
  Old rooms and event layouts no longer need a later scale change to be collectible.
- Main-menu scaling records neutral button/logo geometry per node. Repeated Ready
  or scale notifications do not accumulate logo offsets; returning to 100% restores
  anchors, offsets, grow directions, size flags and logo position without changing
  the root display-scale owner. Native coverage: `tests/FramePreparation.Tests`.
- Font scaling distinguishes inherited sizes from existing explicit overrides.
  Returning to 100% removes only scaler-created overrides and releases the old
  baseline, so later theme changes and scaling cycles use current font sizes.
  Existing or externally replaced overrides and auto-size bounds remain owned
  by their original caller; font fallback selection is unchanged.
- Disabling preload gates only `PreloadManager.LoadAssets`; the outer asset-set
  operation still performs cache and missed-set eviction. The resource disposal
  guard stays active; no forced GC is added. On this performance branch the
  startup screen loads Common resources once on the Godot thread. The first
  default menu call still prepares atlases and evicts obsolete assets, but
  does not enqueue a threaded Common session. Later menu returns and gameplay
  keep the game's normal loading policy. Menu-only assets can be reclaimed
  during runs. Shared, explicit gameplay,
  learned and runtime pins remain protected. Low-level optimizations default
  on independently of the saved legacy preload settings. The four options
  cover GLES program caching, common combat effects, combat code compilation
  and missed-resource learning. On verified solo builds, the standard deck
  picker can populate across frames and card rewards can warm blank displays.
  The game still owns selection, rerolls and upgrades. Unknown layouts and
  conflicting hooks retain the original behavior for the affected optimization.
  On supported builds, combat and hand queries create fresh ordered results
  with fewer intermediate allocations. Run and combat effects retain their
  original checks, MOD subscribers and lazy ordering, including nested queries.
  Only shared stock paths can be learned. After
  model and menu initialization, CoreCLR and the paired Mono VM can prepare code
  without invoking game methods. Runtime-specific profiles rank game-thread misses
  by native code size (CoreCLR) or compile time (Mono). Learning excludes worker
  compilations. Stock learning stays separate from a bounded share
  of work for the selected MOD models. Neither startup pass walks MOD directories
  or assemblies. Patched entry points and state machines are excluded per module.
  The worker prioritizes the party's cards, their powers and current act enemies;
  a pending job for the actual room or deck can still preempt that broad selection.
  First-turn paths and current cards also warm the closed async helpers used by
  their IL. Newly drawn cards preempt broad work. Only startup and confirmed
  opaque solo combat transitions give pending compilation extra time; gameplay
  never joins a compiler thread. Matching game builds may reuse core rankings
  after a mod change, but not the old selection of cold content.
  In optimized single-player transitions, add shared resources for the current run
  and temporary resources for the actual room after normal eviction. Extra work
  yields after eight loads or 2 ms and stops admitting work at its wall deadline.
  On Vulkan, the effects cache prepares the particle materials for common hits
  and blocks while the startup screen is visible. This includes nested defaults
  and overrides, without spawning emitters or changing shared materials.
  With the effects cache enabled, draw isolated Spine poses and native material
  replicas behind an opaque cover before handing back control. Never run a scene
  constructor or a gameplay callback to preview an effect. Prepare menu essentials
  during results, not as permanent pins. See `FramePreparation.Tests`,
  `SpineWarmup.Tests` and `FirstRunJitProfile.Tests` for focused regressions.
  Ordinary MODs can supply run and room declarations, including Unicode paths.
  The GLES pass uses cached resources; visual previews use isolated Spine copies
  or static first-frame sprites. No encounter generation or move construction.
  Text, card presentation and native Spine hooks opt out on Harmony conflicts;
  playability query reuse stays disabled with MODs. `RoomWarmup.Tests` exercises
  these asset boundaries against the local game references.
  On audited versions, asynchronous act and room loads that finish a full collection
  allow a draw before scene construction, including when the loader finishes
  after rendering. Waiting is bounded to two process frames.
- Only the idle main menu and an interactive map may temporarily use 24 FPS.
  Wake on input, transitions, combat, loss of focus or a screen change. Honor
  lower caps and concurrent changes; never save the temporary limit. Test the
  ownership rules with `dotnet run --project tests/IdleFramePacing.Tests`.
- On audited game assemblies, index map segments without
  constructing keys for every occurrence. Retain the game's path traversal,
  final ordinal ordering and RNG, and opt out when other mods patch pruning.
  Compare with the original using `LD_PRELOAD=libgcc_s.so.1 dotnet run -c Release --project tests/MapSegment.Tests -p:CompatReferenceDir="$STS2_ORIGINAL_V1150_REFERENCE_DIR" -p:HarmonyReferenceDir="$PWD/../android/assets/dotnet_bcl"`.
- On Android GLES, avoid a driver sampler-limit link failure on a verified
  floor-particle scene. Only inactive samplers are folded on per-emitter copies;
  the shared shader, active curves and emission are unchanged. Common startup
  preload submits a single off-screen particle for this program, not a scene.
- Learned warm assets use one atomic schema-2 snapshot capped at 512 paths and
  scoped to the launch profile, payload/compat assemblies, and ordered loaded-MOD
  identities/file metadata. Unscoped legacy lists or mismatched contexts are relearned.
- Optional combat animation warmup constructs a fresh native `SpineSprite` via
  `ClassDB.Instantiate`, sharing read-only data/materials and copying the current
  skin attachment map and render properties. Spine owns its skeleton, state and
  mesh children: never `Duplicate()` then strip children, or free meshes separately.
  Scripts, game signals and child audio/particles are not copied. Temporary and
  preview-only bindings are released on the Godot main thread; source/shared
  bindings stay borrowed, and tree exit stops later sampling before root disposal.
  It never triggers or rewinds the live creature animator; trigger-driven VFX/audio
  remain outside animation warmup. Unsupported Spine APIs skip the preview. Existing
  animation/hit-effect settings and defaults are unchanged. Native rendered regression:
  `tests/SpineWarmup.Tests/run-native.sh` (`GODOT`, `DOTNET`, `SPINE_EXTENSION_DIR`);
  provide Godot 4.5.1 mono, .NET 9 and the official Spine 4.2 extension separately,
  plus Xvfb/Mesa on display-less Linux. Synthetic skeleton/atlas and generated artwork
  exercise real pixels, skin/state isolation, interruption and GC; no game files.
  Spine's [runtime license](https://esotericsoftware.com/spine-runtimes-license),
  not MIT, applies to the supplied native extension; do not commit its binaries.
- Known Waterfall Giant/Orobas backgrounds only bound excessive preprocessing of
  standard continuous ambient particles to one lifetime plus the original phase.
  Burst, one-shot, trail, sub-emitter, custom-material and long-lived effects remain
  unchanged. This mitigation is not evidence that reported crashes were OOM.
  Synthetic lifetime/cache/particle regressions: `tools/test-resource-safety.sh`.

Build locally from the parent repository after configuring `.env`:

```bash
../tools/android/build-port-mod.sh
```

Or build the schema-2 family compatibility pack from this submodule with local environment variables:

```bash
export DOTNET_BIN=/path/to/dotnet
export STS2_ORIGINAL_V1080_REFERENCE_DIR=/path/to/original-v0.108.0/bin/Debug
./tools/build-compat-matrix.sh --target v0.108.0

# Historical V1090 names identify the shared v0.109.x target; use the latest v0.109.1 gate.
export STS2_ORIGINAL_V1090_REFERENCE_DIR=/path/to/original-v0.109.1/bin/Debug
./tools/build-compat-matrix.sh --target v0.109.0

# Shared v0.110.x public-beta API/protocol target.
# Keep the historical V1100 variable/flavor name; point it at the latest v0.110.1 gate.
export STS2_ORIGINAL_V1100_REFERENCE_DIR=/path/to/original-v0.110.1/bin/Debug
./tools/build-compat-matrix.sh --target v0.110.0

# Separate v0.111.1 stable/public and v0.111.0 beta/public-beta metadata targets.
# Both reuse original-v0.111.0 + STS2_TARGET_1110 and the existing v0.111.0 references.
export STS2_ORIGINAL_V1110_REFERENCE_DIR=/path/to/original-v0.111.0/bin/Debug
./tools/build-compat-matrix.sh --target v0.111.1
./tools/build-compat-matrix.sh --target v0.111.0

# Shared v0.113.x public-beta target; retain the V1130 name and use the latest v0.113.1 gate.
export STS2_ORIGINAL_V1130_REFERENCE_DIR=/path/to/original-v0.113.1/data_sts2_windows_x86_64
./tools/build-compat-matrix.sh --target v0.113.0

# Retained v0.114.0 public-beta target.
export STS2_ORIGINAL_V1140_REFERENCE_DIR=/path/to/original-v0.114.0/data_sts2_windows_x86_64
./tools/build-compat-matrix.sh --target v0.114.0

# Current v0.115.0 public-beta target.
export STS2_ORIGINAL_V1150_REFERENCE_DIR=/path/to/original-v0.115.0/data_sts2_windows_x86_64
./tools/build-compat-matrix.sh --target v0.115.0
```

The local matrix family uses `compat_version=0.8.2-dev.1` and contains 12 active targets. It upgrades `0.8.1` without superseding stable `0.8.2` or claiming an official revision. The `v0.111.1` and `v0.111.0` targets keep their separate `public` and `public-beta` metadata while sharing the V1110 reference, `original-v0.111.0`, and `STS2_TARGET_1110`.

The v0.111.0/v0.111.1 managed API, runtime IL and dependencies are equivalent; build identities, release metadata and one patch-notes PCK resource differ. Separate metadata is still required: Workshop `auto` prefers a recorded Steam payload branch, then falls back to the selected target's `steam_branch` when an archive import has no such source. Keeping v0.111.1/`public` separate avoids incorrectly falling back to v0.111.0's `public-beta`. Desktop audit and native/headless ModelDb initialization do not certify Android UI/gameplay, ordinary MODs or LAN, nor establish v0.111.0/v0.111.1 cross-version LAN support. Each target continues using its actual payload's original handshake and message tables.

The stable `v0.113.0` target id displays as `STS2 v0.113.x` and supports both v0.113.0 and v0.113.1 by version and exact DLL SHA. v0.113.1 changes gameplay, saves and tooltip APIs, but retains the contracts used by this variant and the same scene/material/shader entries. Shared Android compatibility does not imply ordinary MOD API equivalence or cross-version LAN support.

Steam `public-beta` build `26909018` identifies itself as **v0.114.0**, not v0.113.2. It has a separate target and `original-v0.114.0` compile gate in the same family pack; the v0.113.x target is unchanged. It reuses `STS2_TARGET_1130` without additional patches: the original game still handles hotkey ownership, relic voting rounds, and LAN handshake/messages. Use a v0.114.0 payload and version-matched mods.

Steam `public-beta` build `27301894` uses a separate **v0.115.0** target and exact original DLL SHA. It retains the `STS2_TARGET_1130` implementations of atlas-aware blur, treasure layout and LAN routing. The original game owns unlock-state serialization and network messages; use the same game version on both peers.

`tools/build-compat-pack.sh` is the legacy schema-1 path; use it only when also providing a matching `COMPAT_MANIFEST`.

The patched Godot runtime expects `STS2Mobile.dll` / `STS2Mobile.ModEntry`; the parent build script builds this skeleton under that assembly name and copies it into `android/assets/dotnet_bcl/`.
