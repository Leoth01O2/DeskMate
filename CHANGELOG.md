# Changelog

All notable changes to **DeskMate** are documented in this file.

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
