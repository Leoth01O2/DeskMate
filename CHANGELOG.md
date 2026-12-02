# Changelog

All notable changes to **DeskMate** are documented in this file.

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
