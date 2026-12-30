# Changelog

All notable changes to **DeskMate** are documented in this file.

## [1.15.2] - 2026-12-30

### Fixed
- **Throw & Wall-Bounce Visual Glitch (`PersistentDibSurface` & `PetStateMachine`):**
  - Fixed a pivot discontinuity in `PersistentDibSurface.BlitTrimmedTransformed` where triggering squash-and-stretch during mid-air rotation teleported the rotation pivot from body center (`0.54`) down to the feet anchor (`anchorY`), causing the sprite to violently jump/clip every time it bounced or the spring crossed `1.0`.
  - Smoothly blends pivot between feet anchor (grounded) and body center (rotating), applies wall/ceiling/floor bounce squash only when mostly upright (with gentle horizontal squish `+1.3` on upright vertical wall impacts), and adds a centroid-continuity regression test.

## [1.15.1] - 2026-12-30

### Added
- **Native Optional Lifecycle Clips (`run`, `loading`, `lie_down`, `wake_up`):**
  - `PetStateMachine` now automatically uses `run` when sprinting after or chasing the cursor (with moderated playback speed), switches to `loading` while idle/sitting whenever the Windows cursor shows `IDC_WAIT` / `IDC_APPSTARTING` (`WindowsScreenService.IsSystemCursorBusy()`), plays `lie_down` before looping `sleep`, and plays `wake_up` when waking naturally from `sleep` (all optional with graceful fallback for packs without those clips).
  - Added `OptionalLifecycleClips_PlayRunLoadingLieDownAndWakeUpNatively` unit test.

## [1.15.0] - 2026-12-30

### Added
- **Trimmed Sprite Frame Cache (`SpriteFrameCache` & `PersistentDibSurface`):**
  - Automatically crops fully transparent borders around each scaled 32bpp premultiplied BGRA sprite frame (`TrimmedSpriteFrame`) and tracks `EstimatedMemoryBytes`, `UncompressedFullFrameBytes`, and `MemorySavedPercent`, cutting resident sprite-cache RAM while keeping exact anchor alignment, horizontal mirroring, rotation, and per-pixel alpha hit-testing.
  - Logs per-character cache compression savings in `PetRuntimeHost` on rebuild.
- **Volume-Preserving Spring Squash-and-Stretch (`SpringSquashTracker`):**
  - Added a zero-allocation damped harmonic spring driving subtle volume-preserving `ScaleX` / `ScaleY` pops on click, double-click, petting, drag pickup, happy/surprised/action transitions, wall/ceiling/floor bounces, landing, and audio beats, settling cleanly to exact `(1.0, 1.0)` when idle.
- **Hookless Typing Activity Detection (`TypingActivityMonitor`):**
  - Added a passive `GetLastInputInfo` + mouse-only Raw Input (`WM_INPUT`, `usUsagePage=1, usUsage=2`) sink with elevated foreground-window filtering (never installs a keyboard hook and never reads keystrokes). Politely suspends autonomous cursor push/tug while you are actively typing.
- **Tests:**
  - Added `SpriteFrameCache_TrimsTransparentBorders_AndBlitsFlippedAndSquashedCorrectly` and `SpringSquashStretch_KicksOnClickAndSettlesBackToNeutral`.

## [1.14.3.ex2] - 2026-12-06

### Changed
- **Redesigned Rimuru Slime Expressions & Skills ("Ngầu Hài" Anime Overhaul):**
  - Replaced generic cartoon expressions in [generate_rimuru.py](tools/generate_rimuru.py) with authentic *TenSura* slime-form line art and anime comic expressions: smug half-lidded chill (`sit`: `ー ω ー`), inflating sleep bubble (`sleep`), cheerful `:3` / `^ ω ^` (`happy`), cheeky wink + salute (`wave`), tapered manga forehead shock lines + blank comic shock eyes + sweatdrop (`surprised`), and rounded squishy jelly wobble with `> 〰 <` / `@ 〰 @` (`drag`, `fall`).
  - Upgraded `rimuru-slime` special skills in [assets/characters/rimuru-slime/](assets/characters/rimuru-slime/character.json): `action` (Demon Lord Crown + sharp golden slit eyes + crackling purple-black lightning), `special_predator` (Predator vortex jaws snapping shut into innocent puff), `special_mask` (Shizu's Mask + Megiddo droplets), and `special_katana` (Tempest Katana dual crescent slash).

## [1.14.3.ex] - 2026-12-06

### Added
- **New Built-in Character — Rimuru (`rimuru-slime`):**
  - Added [assets/characters/rimuru-slime/](assets/characters/rimuru-slime/character.json) (`6144×3584` 4×-supersampled sprite atlas, `160×160` preview thumbnail, and bilingual `vi`/`en` dialogue pool) alongside reproducible asset generator [tools/generate_rimuru.py](tools/generate_rimuru.py) and source walk sheet [tools/assets/rimuru_walk_24f.png](tools/assets/rimuru_walk_24f.png).
  - Preserved and defringed all **24 frames** of the user-supplied Rimuru glide cycle (`walk`) and generated **13 color-matched cel-shaded animations** (`idle`, `sit`, `sleep` with comic snot-bubble, `happy`, `surprised`, `drag`, `fall`, `wave`, `climb`, `action` Demon Lord Crown + Black Lightning, `special_predator` Predator chomp, `special_mask` Shizu's Anti-Magic Mask + Megiddo droplets, and `special_katana` Tempest Katana slash).
  - Updated `ShippedCharacterPacks_AllLoadAndPassValidation` in [CoreComponentTests.cs](tests/DeskMate.Core.Tests/CoreComponentTests.cs) to validate `rimuru-slime`.
- **Extended Version Tag Support:**
  - Updated `Localizer.ResolveVersionTag()` in [Localizer.cs](src/DeskMate.App/Localization/Localizer.cs) to read `AssemblyInformationalVersionAttribute` so extended tags like `v1.14.3.ex` display accurately in Settings.

## [1.14.3] - 2026-12-05

### Fixed
- **Compact Window Controls & Clean Concise Copy:**
  - Resized `ChromeButtonStyle` (`28×28` → `22×22`, `CornerRadius="11"`) in [LiquidGlassResources.xaml](src/DeskMate.App/UI/LiquidGlassResources.xaml), compacted `SettingsWindow` header height (`30px`, `CaptionHeight="32"`) with proportional `38×3.5` drag pill, and replaced off-center Unicode characters with crisp vector `<Path>` minimize and close glyphs in [SettingsWindow.xaml](src/DeskMate.App/Views/SettingsWindow.xaml), [CharacterEditorWindow.xaml](src/DeskMate.App/Views/CharacterEditorWindow.xaml), and [QuickReminderDialog.xaml](src/DeskMate.App/Views/QuickReminderDialog.xaml).
  - Removed redundant marketing/filler phrases across [Localizer.cs](src/DeskMate.App/Localization/Localizer.cs) (shortened `FooterNote` to `DeskMate vX.Y.Z`, simplified `AppSubtitle`, and trimmed verbose parentheticals across behavior, display, diagnostics, and tray labels).

## [1.14.2] - 2026-12-05

### Fixed
- **Clean Glass Button & Control Surface Polish:**
  - Removed the artificial nested inner gloss overlay (`SurfaceHighlightBrush` strip) from `PrimaryButtonStyle` and `SecondaryButtonStyle` in [LiquidGlassResources.xaml](src/DeskMate.App/UI/LiquidGlassResources.xaml) so buttons like `Xuất .zip`, `Sửa`, `+ Thả thêm`, `Đang dùng`, and top toolbar capsules render as clean, single-layer translucent frosted glass with smooth anti-aliased squircle corners (`CornerRadius="11"`, `SnapsToDevicePixels="False"`).
  - Replaced high-contrast diagonal top-left corner strokes (`CardSpecularBrush`) on small controls with balanced overhead optical rim tokens (`ControlBorderBrush` / `ControlHoverBorderBrush` / `PrimaryBorderBrush`) and translucent pure-white neutral glass fills (`PillBgBrush`, `PillHoverBrush`, `PillPressedBrush`) in [LiquidGlassTheme.cs](src/DeskMate.App/UI/LiquidGlassTheme.cs), eliminating patchy white corner crescents and muddy slate button backgrounds.
  - Replaced legacy `ResizeMode="CanResizeWithGrip"` corner dots with `ResizeMode="CanResize"` in [SettingsWindow.xaml](src/DeskMate.App/Views/SettingsWindow.xaml) and [CharacterEditorWindow.xaml](src/DeskMate.App/Views/CharacterEditorWindow.xaml), aligned right-panel scroll margins with the floating sidebar dock, and balanced character card action button widths (`SettingsWindow.xaml.cs`).

## [1.14.1] - 2026-12-05

### Fixed
- **Liquid Glass Visual Refinement & Real Context-Menu Acrylic:**
  - Replaced glaring neon sky-cyan button/tile gradients with deeper, soothing cobalt-sapphire translucent glass fills (`#1A74E8 -> #0A52C2`), darkened smoked optical base tints so bright wallpapers remain calm without milky fog glare, and sharpened diagonal specular catchlight edges to a subtle top-left corner glint (`CardSpecularBrush` + `SurfaceHighlightBrush`).
  - Removed the redundant misaligned top `DeskMate` caption label in `SettingsWindow` (replacing it with a centered iPadOS-style glass drag grabber pill aligned symmetrically with the floating Minimize/Close capsules and `DeskMate` sidebar brand).
  - Fixed `LiquidGlassContextMenu` and `GlassSubmenuWindow` rendering solid grey instead of live Windows 11 Acrylic blur by attaching `WindowChrome`, clearing `HwndTarget.BackgroundColor`, and keeping `Window.Opacity` at `1.0` (animating inner content transform/opacity instead), while replacing black system emoji characters on dark glass with crisp theme-adaptive vector `Path` icons.

## [1.14.0] - 2026-12-05

### Added & Changed
- **iOS 26 / Windows 11 Liquid Glass UI/UX Overhaul:**
  - **Native DWM Acrylic Backdrop & Custom Frameless Chrome:** Added `DwmThemeHelper.TryEnableLiquidGlassBackdrop` (`DWMWA_SYSTEMBACKDROP_TYPE` = `DWMSBT_TRANSIENTWINDOW` Acrylic, rounded corners via `DWMWCP_ROUND`, and clean system border suppression) alongside unified [LiquidGlassResources.xaml](src/DeskMate.App/UI/LiquidGlassResources.xaml) and [LiquidGlassTheme.cs](src/DeskMate.App/UI/LiquidGlassTheme.cs) with adaptive Light/Dark optical transparency and graceful Windows 10 frosted gradient fallback.
  - **Specular Rim & Concentric Capsule Design:** Upgraded `SettingsWindow`, `CharacterEditorWindow`, and `QuickReminderDialog` to frameless `WindowChrome` with glowing diagonal specular rim borders (`CardSpecularBrush`), concentric card/tile corner radii, capsule navigation & action pills, iOS pill toggle switches for checkboxes, tactile sliders, and Adaptive Light/Dark glass `ComboBox` & minimal `ScrollBar` templates.
  - **Control-Center Floating Context Menu (`LiquidGlassContextMenu`):** Replaced the WinForms `ContextMenuStrip` & `FluentToolStripRenderer` for both **pet right-click** and **system tray icon right-click** with a floating Acrylic Liquid Glass menu featuring an active pet hero capsule (avatar + live status + quick Summon pill), a 2×2 iOS Control-Center quick-toggle grid (`Free/Pinned`, `Click-Through`, `Cursor Play+`, `Audio Vibe`), cascading Acrylic glass submenus (with character avatar thumbnails), multi-DPI taskbar-aware upward/inward positioning, and `Escape`/outside-click auto-dismiss.
  - **Liquid Glass Speech Bubbles:** Enhanced `LayeredBubbleWindow` with translucent gradient frosted glass fill, top-left specular rim stroke, and full-capsule `Done` / `Snooze` buttons.

## [1.13.0] - 2026-12-04

### Changed & Fixed
- **Engine Modularization & Hot-Path Optimization:**
  - Decomposed `PetStateMachine` cleanly into focused single-responsibility components (`PetMotionMath`, `DragVelocityEstimator`, `AudioBeatVibeTracker`, `WindowSurfaceTracker`, `CursorPlayController`) while preserving 100% of public APIs and desktop behaviors.
  - Eliminated per-tick `List<string>` / `HashSet<string>` / LINQ `OrderBy` allocations via `CharacterManifest.HasAnySpecialClip()` and allocation-free non-repeating special clip selection in `PetStateMachine`.
  - Unified duplicate `WindowPlatformInfo` / `ScreenRect` surface matching loops inside `WindowSurfaceTracker`.
- **Adversarial & Chaos Stress Tests + Discovered Bug Fixes:**
  - Added strict invariant & fuzz suites (`AdversarialAndStressTests` and `AdversarialPlatformTests`) covering 4-pet squad multi-DPI multi-monitor chaos fuzzing, `NaN`/`Infinity`/negative `dt` poisoning, tiny monitors + max scale, floating-window cursor bounds, instant abort across all cursor interaction phases, corrupt PNG/ZIP archives, and pathological ID slugs:
    - Fixed `NaN`/`Infinity` poisoning across `PetStateMachine`, `PetSquadCoordinator`, `FocusTimerService`, `BreakReminderService`, `AnimationPlayer`, `PersistentDibSurface`, and `CharacterPackValidator`.
    - Fixed degenerate small-monitor / large-scale `Math.Clamp` `ArgumentException` crashes via finite-safe `ClampCenter` / `ClampPreferMax` helpers.
    - Fixed cursor sprint/grab ignoring floating window surface bounds when perched above the taskbar, suppressed random ceiling bounce deflection during upward cursor-catch leaps, and stopped mid-walk/cursor-control cleanly when swapping to an idle-only pack (`SetCharacter`).
    - Fixed `CustomCharacterPackWriter.SanitizeCharacterId` trailing separator and single-character truncation bugs (`---`, `x____...y`), handled corrupt zip/JSON errors cleanly in `ImportPackFromZip`, handled corrupt PNG streams in `SpriteFrameCache`, filtered blank dialogue lines in `DialogueEngine`, and sanitized path-traversal tokens in `AppSettings.Normalize()`.

## [1.12.0] - 2026-12-04

### Added
- **True Momentum Shove-Slide & Parabolic Cursor Throw (`CursorInteractionStyle`):**
  - Replaced uniform carry-while-walking behavior with three distinct physical cursor interactions (`ThrowArc` ~34%, `ShoveSlide` ~33%, `Carry` ~33%):
    - **`ShoveSlide`:** Pet sprints briefly into the cursor (`0.28s`), shoves it forward at `1140 DIP/s`, and stops in `Happy`/`Action` facing the cursor while the pointer glides freely across the desktop with friction and bounces cleanly off horizontal `WorkArea` edges.
    - **`ThrowArc`:** Pet winds up (`0.28s`), stops to watch/celebrate, and flings the cursor on a gravity-driven parabolic arc (`1260 DIP/s` horizontally, `-780 DIP/s` upward launch, `1600 DIP/s²` gravity) that bounces realistically off screen edges, ceiling, and taskbar floor (`24 DIP` inset margin) before settling.
    - **`Carry`:** Preserves classic two-handed drag-along movement across up to `540 DIP`.
  - **Mid-Flight User Interrupt:** Grabbing or flicking the mouse (`> 8.5px`) during a shove or throw cancels launch physics immediately and triggers a `Surprised` reaction while contact shake-off keeps startled `Fall` recoil.
  - Added unit tests `CursorControl_ShoveSlideGlidesAfterPetStops`, `CursorControl_ThrowArcLaunchesParabolicBounceAndCanAbortMidFlight`, and `CursorControl_CarryWalksWithCursorAttached`.

## [1.11.0] - 2026-12-04

### Added & Fixed
- **Long-Range Sprint, High-Altitude Leap Catch & Extended Cursor Push/Tug (`v1.11.0`):**
  - **Removed Corner-to-Cursor Teleportation:** Eliminated the `3.2s` chase timeout bug in `PetStateMachine` that jumped `_x = _walkTargetX` instantaneously across the screen. Pets now **sprint briskly** (`3.15x` movement speed with `2.4x` `Walk` animation playback via `AnimationPlayer.Advance(dt, speedMultiplier)`) and stop naturally if unreachable within `7.5s`.
  - **Screen-Wide & High-Up Detection:** Resting cursors anywhere on the active monitor (`WorkArea`) now trigger a rapid sprint over after `~1.35s` (or `~0.60s` when beside the pet), including `Relaxed` mode. If the cursor is high above the taskbar, pets execute an **athletic upward leap (`StartCursorLeap`)**, snatch the cursor mid-air (`TryCatchCursorDuringLeap`), pull it smoothly down on landing, and continue dragging/pushing it.
  - **Extended Push/Tug Distance & Smooth Latch:** Increased push/tug runs to `380–540 DIP` (`1.55–2.65s`, `~10–16cm`), smoothly eased initial latch offsets with zero cursor snap, picked the open side with the most room on the active surface, and lowered post-interaction cooldown to `~6.5–7.0s` while keeping instant `AnyButtonDown` and user mouse-flick recoil (`8.5px`) safety guards intact.

## [1.10.1] - 2026-12-04

### Fixed
- **Cursor Push & Tug Runtime Activation (`StartCursorGrab` & `ApplyActiveCursorControl`):**
  - Fixed a first-tick ownership bug where `StartCursorGrab` activated `IsControllingCursor = true` while `DesiredCursorPosition` remained `null` until the next tick, causing `PetRuntimeHost.ApplyActiveCursorControl` to immediately drop ownership and enter the `16s` cooldown before calling `SetCursorPos` even once.
  - `StartCursorGrab` now seeds `DesiredCursorPosition` immediately, `ApplyActiveCursorControl` guards on `IsControllingCursor`, and resting hover activation is snappier (`0.65s`, wider reach across `Idle`/`Sit`/`Happy`/`Action`, with stronger visual push/tug motion).

## [1.10.0] - 2026-12-04

### Added
- **Alan-Becker Style Real Cursor Push & Tug (`EnableCursorControl`):**
  - Added optional real OS pointer interaction (`SetCursorPos`) in `WindowsScreenService`, `PetStateMachine`, and `PetRuntimeHost`: after playfully chasing or noticing a stationary cursor nearby, pets can shove the cursor aside or carry it playfully across `WorkArea` (keeping `24 DIP` away from screen corners/taskbar).
  - **Safety-First Guardrails:** Immediately aborts whenever any mouse button is held (`GetAsyncKeyState`), inside `ClickThrough`/`Pinned`/`Fullscreen` modes, or when `> 7.5px` user mouse motion is detected (`UserExternalDeltaPx`), triggering an instant release + startled backwards tumble (`Fall`).
  - Only one pet in a Multi-Pet Squad may interact with the cursor at a time with global cooldown (`SchemaVersion = 9`), and toggle controls (`EnableCursorControl`) are exposed cleanly in both *Settings → Behavior* (`CursorControlCheck`) and the system tray / right-click menu (`TrayCursorControl`).

## [1.9.0] - 2026-12-04

### Added
- **Multi-Pet Squad (`PetAgentInstance` & `PetSquadCoordinator`):**
  - Refactored `PetRuntimeHost` to manage a primary companion plus up to 3 extra companions (`AppSettings.MaxTotalPets = 4`, persisted via `SquadCharacterIds` in `SchemaVersion = 8`) driven by a single shared adaptive simulation loop, shared OS display/cursor polling, shared `WindowsAudioMeter`, and a shared `(CharacterId, Scale, DPI)` `SpriteFrameCache` pool so duplicate characters share memory instead of multiplying RAM.
  - Added elastic physical collisions (`PetSquadCoordinator`): throwing one pet into another deflects the throw and knocks the struck companion spinning into mid-air (`ApplyCompanionKnockback`), plus friendly crossing-path face-to-face wave/special greetings when strolling past one another on the taskbar or window tops.
  - Added a live **Active Squad** bar and per-card **`+ Spawn Extra`** buttons in `SettingsWindow`, plus a **`Pet Squad (Multi-Pet)`** submenu in `TrayIconController` (`+ Spawn Another Pet`, individual slot dismiss, and `Keep 1 Primary Pet Only`).

## [1.8.0] - 2026-12-04

### Added
- **Audio Beat Vibe (`WindowsAudioMeter` & Visual Rhythm Simulation):**
  - Added pure Win32 COM Core Audio peak metering (`IAudioMeterInformation.GetPeakValue`) via `WindowsAudioMeter` with automatic default render device rebinding and safe fallback on silent or headless systems (zero audio capture/recording and zero third-party packages).
  - Pets gently bounce and tilt (`_audioVisualLiftPx` / `_audioVisualTiltRad`) in rhythm with system music playback while resting/happy without altering grounded floor physics, automatically dropping back to power-saving idle cadence during silence.
- **Quick Reminder & Mini Pomodoro (`FocusTimerService` + Tray & Settings Controls):**
  - Added `FocusTimerService` managing independent 25m/5m Mini Pomodoro sprints and one-shot Quick Reminders (`1..240` min) with pause/resume, optional reminder notes, snooze, and interactive action buttons (`5m Break` / `Next 25m` / `Done` / `+5m`) directly inside the desktop speech bubble.
  - Added the **`Pomodoro & Quick Timer`** submenu in `TrayIconController`, a live Mini Pomodoro & Quick Timer card in `SettingsWindow`, and a theme-matched `QuickReminderDialog` (`SchemaVersion = 7`).

## [1.7.0] - 2026-12-04

### Added
- **Window Rider & Shake-to-Fling (`WindowPlatformInfo` Live Tracking):**
  - `WindowsScreenService` now returns `(Handle, Bounds)` window metadata (`GetVisibleWindowPlatformInfos`) plus fast single-HWND lookup (`TryGetWindowBounds`), avoiding `EnumWindows` on every tick and automatically detaching if a perched window is minimized, closed, or maximized.
  - Perched pets smoothly slide along when dragging Chrome/VS Code/explorer windows (boosting frame rate dynamically only while the attached window moves), and **rapidly shaking the window back and forth flings the pet spinning off into mid-air**.
- **Cursor Chase & Fast-Slash Dodge (`EnableCursorPlay`):**
  - Added `CursorSnapshot` polling in `PetRuntimeHost` and behavior logic in `PetStateMachine`: pets occasionally sprint playfully toward the cursor and pause beside it (`~44 DIP` margin so clicks remain unobstructed), and briskly hop out of the way when swiped directly at high speed (`>= 1650 DIP/s`, 4.5s cooldown).
  - Added toggle checkbox in *Settings → Behavior* and quick toggle in the system tray menu (`SchemaVersion = 6`).

## [1.6.0] - 2026-12-03

### Added
- **Live Floor Anchor Calibration (`Anchor Y`) in Character Studio:**
  - Added an interactive `Anchor Y` slider (`0.70..1.00`) paired with a real-time horizontal floor reference indicator directly over the live preview canvas in `CharacterEditorWindow` so GIF/PNG feet align cleanly with the Windows taskbar.
- **One-Click Character Pack Export & Import (`.zip`):**
  - Added `ExportPackToZip` and `ImportPackFromZip` in `CustomCharacterPackWriter` (using built-in `System.IO.Compression` with Zip-Slip path confinement, anti-zip-bomb entry/size caps, automatic single-wrapper folder detection, and collision-safe ID suffixing).
  - Exposed **`Import (.zip)`** and per-character **`Export .zip`** buttons in the *Character Gallery* of `SettingsWindow` (localized VI & EN).

## [1.5.0] - 2026-12-03

### Added
- **2D Throw, Tumble Spin, 4-Wall Ricochet & Edge-Catch Physics (All Built-In & Custom Characters):**
  - Added circular cursor-velocity sampling (`ComputeThrowVelocity`, up to `4200 DIP/s` scaled by DPI) and dynamic drag tilt in `PetStateMachine` (`UpdateDrag` / `EndDrag`), replacing the old `1200 px/s` cap and `60ms` reset cutoff.
  - Added realistic multi-surface bouncing across Left/Right screen edges, Top ceiling (`WorkArea.Top`), Taskbar floor, and visible window tops (`windowPlatforms`), plus horizontal surface skidding with ground friction and dizzy `Surprised` reaction on hard impacts.
  - Added mid-air spin/rotation (`PetPose.RotationRadians`) rendered via zero-allocation premultiplied PBGRA affine rotation inside `PersistentDibSurface.BlitFrame`, with live rotated pixel hit-testing directly from `_surface.BitsPointer` in `LayeredSpriteWindow`.
  - Added slow-speed wall-edge catch after bouncing (`TryCatchWallFromBounce`) with bidirectional edge climbing (`_climbDirection`: crawl up or down along monitor borders).
  - Added `EnableThrowBounce` setting (`SchemaVersion = 5` migration) and toggle checkbox in the *Behavior* settings page.

## [1.4.1] - 2026-12-02

### Fixed
- **Character Editor Launch Crash (`InitializeComponent` Event Firing Early):**
  - Defaulted `_suppressUiEvents = true` before `InitializeComponent()` and added `!IsLoaded` / `!IsInitialized` guards on all `CharacterEditorWindow` event handlers (`OnWalkModeToggled`, `OnClimbModeToggled`, `OnPreviewFlipChanged`, `OnNameBoxChanged`, `OnRenderHintChanged`, `OnScaleChanged`) so XAML default `IsChecked="True"` triggers never call `RebuildAllSlotHosts()` while stack panels are still `null`.
  - Added defensive error dialog reporting around `SettingsWindow.OpenCharacterEditor` so editor launch exceptions are never silently swallowed.

## [1.4.0] - 2026-12-02

### Added
- **In-App Character & Dialogue Studio (`CharacterEditorWindow`):**
  - Create new characters, edit existing custom packs, or clone/customize built-in characters directly inside the Settings *Character Gallery* (plus safe custom-pack deletion confined to `%AppData%\DeskMate\characters`).
  - Organizes character animations into the 6 core groups:
    1. **Move (`walk`):** Toggleable auto-flip or separate Right/Left clips (`walkLeft`).
    2. **Rest / Idle (`idle` + optional `sit` / `sleep`):** Supports 1 shared rest animation or full split clips.
    3. **Climb (`climb`):** Optional screen-edge climbing with auto-flip toggle or separate Left/Right (`climbLeft`) clips.
    4. **Single Click (`happy`):** Click & head-pat reaction.
    5. **Double Click (`action`):** Custom double-click animation (with option to join random special pool).
    6. **Special Animations Pool (`special_*`):** Dynamic multi-special list cycled randomly under 5 seconds.
    - Plus collapsible **Advanced Slots** (`drag`, `fall`, `surprised`, `wave`).
  - **Built-In Multi-Format Importer (`AnimatedAssetImporter`):**
    - Decodes **Animated GIFs** (full disposal compositing & exact frame-delay preservation), **multi-file PNG/image sequences** (natural numeric sorting), **PNG Sprite Sheets** (auto horizontal strip detection + interactive grid slice dialog), and static images — auto-normalizing frames to floor-aligned `256×256` atlas PNGs via `CustomCharacterPackWriter`.
  - **Live Animation Preview & Bilingual Dialogue Editor:**
    - Real-time preview canvas with FPS/Loop controls and horizontal-flip preview, plus bilingual (`vi` / `en`) line-by-line editors for all 6 dialogue categories with one-click trendy starter templates.
- Added `tests/DeskMate.Platform.Tests` covering GIF decoding, sprite strip slicing, natural sequence downsampling, and user pack serialization/deletion.

## [1.3.0] - 2026-12-02

### Added
- **Multi-Special Animation Rotation & Variable GIF Timing Core:**
  - Added `CharacterManifest.Specials` (`specials`) and `AnimationClipDefinition.FrameDurationsMs` (`frameDurationsMs`) so characters can ship multiple special animations rotated randomly without immediate repeats (playing natural loop cadences cleanly under 5 seconds) and accurate variable-delay frame playback.
  - Added 3 new special animations for Shadow (`shadow-stickman`): `special_cards` (5 orbiting cards + ink wisps), `special_zen` (floating lotus meditation with cards & sparkles), and `special_flip` (360-degree aerial parkour somersault), plus `loop: true` on `happy` and `action`.
  - Added `walkLeft` and `climbLeft` non-mirrored clip support (`allowFlipX: false`) respected by `PetStateMachine` and `PetRuntimeHost`.
- **Activity Frequency Selector:**
  - Added `ActivityFrequency` (`Relaxed`, `Balanced`, `Lively`, migrated under `SchemaVersion = 4`) in *Behavior & Break Reminder* settings to control sleep/rest balance versus roaming, climbing, and special animations.
- **Modern Trendy Bilingual Dialogues:**
  - Upgraded offline `vi` and `en` dialogue pools across `DialogueEngine` and all built-in character packs (`mochi-cat`, `byte-bot`, `shadow-stickman`) with fresh, witty lines.

### Fixed
- **Shadow Sleep `zZ` Placement & Abrupt Action Cutoffs:**
  - Fixed `draw_zzz` coordinates in `tools/generate_characters.py` so sleeping `zZ` icons float properly above Shadow's head instead of over the feet.
  - Prevented `happy` and `action` clicks from cutting off after `0.58s` by looping/holding natural clip durations cleanly.

## [1.2.0] - 2026-12-02

### Added
- **Ink-Sketch Redesign for Shadow (`shadow-stickman`):**
  - Replaced plain tube limbs with tapered comic/ink-brush anatomy, cel-shaded fills, expressive 4-fingered hands, and trailing ink wisps.
  - Added **Levitating Card-Magic** animation for `happy` (orbiting ♠ ♥ ♦ ♣ cards) and **Giant Calligraphy Brush Hero Strike** for `action` (wooden & gold ferrule brush with ink splashes).
- **Screen-Edge Climbing (`Climb`) & Window Perching:**
  - Added `climb` animations (Row 10) for all 3 characters (`mochi-cat`, `byte-bot`, `shadow-stickman`).
  - Pets in `FreeRoam` mode can now climb left/right monitor edges (either autonomously or when dropped near a screen edge) and land/walk on top of visible non-maximized application windows (`EnumWindows` + `DWMWA_EXTENDED_FRAME_BOUNDS`, dropping naturally if the window is minimized or closed).
  - Added toggles `AllowWallClimb` and `PerchOnWindows` in `AppSettings` and the *Behavior* settings page.

## [1.1.1] - 2026-12-02

### Fixed
- **Stay Pinned Above Maximized Apps:**
  - Ignored normal maximized windows with a title bar (`WS_CAPTION`) in `WindowsScreenService.IsMonitorCoveredByFullscreenApp` and switched bounds checking to `DWMWA_EXTENDED_FRAME_BOUNDS` so regular maximized windows never falsely hide the pet.
  - Changed `HideOnFullscreen` default to `false` (migrating via `SchemaVersion = 3`) so the pet stays pinned on the top layer above apps by default unless true borderless F11/game auto-hide is explicitly enabled.
  - Periodically re-asserted `HWND_TOPMOST` (non-activating) for both the pet and visible speech bubble so clicking maximized apps or the taskbar keeps the pet cleanly in the foreground layer.

## [1.1.0] - 2026-12-02

### Improved
- **Fluid High-FPS Motion & Dragging:**
  - Upgraded all 3 built-in character sprite sheets (`mochi-cat`, `byte-bot`, `shadow-stickman`) to 16-column clips running at 18–28 FPS (`walk` 24 FPS, `action` 28 FPS, `happy` 24 FPS).
  - Replaced `Task.Delay` loop with zero-allocation `PeriodicTimer` + on-demand `timeBeginPeriod(1)` precision during active motion/drag (default `MaxFps` raised to `60`, configurable `24–120` FPS, with `SchemaVersion = 2` migration).
  - Added zero-copy `LayeredSpriteWindow.MovePosition` via `SetWindowPos` when only coordinates change and stabilized drag flip hysteresis so rapid mouse movement never flickers.
- **Readable Real-Time Speech Bubbles:**
  - Increased speech bubble typography from `9.5px` to crisp `14.5px` (`Segoe UI`) with higher-contrast card borders/shadows and larger break-reminder buttons.
  - Added `LayeredBubbleWindow.MoveAnchor` so active bubbles smoothly follow the pet during drag, walk, and fall.

## [1.0.2] - 2026-12-02

### Added
- Added workspace engineering guardrails in `AGENTS.md` enforcing Git release discipline and Windows/WPF/.NET 10 invariants.
- Added on-demand `.agents/skills/git-release-ci/SKILL.md` runbook for local CI verification, semantic tagging, and GitHub Actions verification.

## [1.0.1] - 2026-12-02

### Fixed
- **CI Publish (`NETSDK1047`):** Declared `<RuntimeIdentifiers>win-x64</RuntimeIdentifiers>` in `DeskMate.App.csproj` and removed `--no-build` on the CI `dotnet publish` step so `win-x64` restore targets resolve cleanly on GitHub Actions.
- **CI Tag Triggers:** Enabled CI runs on `v*` release tags in `.github/workflows/ci.yml`.

## [1.0.0] - 2026-12-02

### Added
- Initial release of DeskMate (`.NET 10 LTS`, Win32 `UpdateLayeredWindow`, lazy Windows 11 Fluent settings UI).
- Three multi-state character packs (`mochi-cat`, `byte-bot`, `shadow-stickman`).
- Bilingual (`vi` / `en`) UI and offline dialogues, configurable Break Reminder, per-monitor DPI V2, alpha hit-testing, and fullscreen detection.
- Core unit test suite and character pack specification.
