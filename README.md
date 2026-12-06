# DeskMate

> **Ultra-lightweight, 100% offline Windows 10/11 desktop companion** built with **.NET 10 LTS**, pure **Win32 Layered Windows (`UpdateLayeredWindow`)**, and a lazy-loaded **Windows 11 Fluent UI** control center.

## Highlights

- **Native Win32 Overlay Performance:** No Chromium/Electron/WebView2 and no heavy 3D game engine. Uses a single reusable 32-bit premultiplied `DIBSection` and adaptive frame pacing (`PeriodicTimer`) for minimal RAM and near-0% idle CPU.
- **Zero Interruption Design:**
  - `WS_EX_NOACTIVATE` — never steals keyboard focus while coding, typing, or gaming.
  - Per-pixel alpha hit-testing (`WM_NCHITTEST`) — transparent pixels around the pet pass mouse clicks right through to windows underneath.
  - Optional full **Click-Through** mode (`WS_EX_TRANSPARENT`).
  - Per-monitor **Fullscreen App Detection** — pauses/hides automatically when a fullscreen game or video covers the pet's monitor (immune to Windows `WorkerW` desktop false positives).
  - **Per-Monitor DPI V2** and `WorkingArea` / Taskbar awareness across multi-monitor setups.
- **4 Built-in Multi-State Characters:**
  - **Mochi (`mochi-cat`)** — Cel-shaded calico desk cat.
  - **Byte (`byte-bot`)** — Sleek floating AI companion bot with expressive cyan LED visor.
  - **Shadow (`shadow-stickman`)** — Expressive black stickman with a soft light sticker rim so it stays readable on both Dark and Light backgrounds, complete with acrobatic backflip (`action`) animations.
  - **Rimuru (`rimuru-slime`)** — Cel-shaded blue Rimuru Tempest slime with a 24-frame glide walk cycle, Demon Lord Crown + Black Lightning, Predator chomp, Shizu's Anti-Magic Mask, and Tempest Katana slash.
- **Interactive & Offline:**
  - Free-roam along the taskbar or **Pin** to any coordinate on screen.
  - Drag & drop with damped gravity fall, click, double-click tricks, and head-patting detection.
  - Configurable **Break Reminder** (5–180 minutes) with non-intrusive *Done* / *+5 min* speech bubble controls.
  - Bilingual UI & offline dialogue support (**Tiếng Việt / English**).

## Architecture

```text
DeskMate.sln
├── src/DeskMate.Core              # Pure C# FSM, physics, break timer, dialogue, validation (0 OS deps)
├── src/DeskMate.Platform.Windows  # Win32 UpdateLayeredWindow, DIBSection, DPI V2, fullscreen & tray lifecycle
├── src/DeskMate.App               # Runtime host, adaptive loop, Tray menu, lazy Windows 11 Fluent Settings
├── tests/DeskMate.Core.Tests      # xUnit test suite covering FSM, break timer, pack security, settings recovery
├── assets/characters/             # Built-in extensible character packs (Mochi, Byte, Shadow, Rimuru)
├── tools/generate_characters.py   # 4x-supersampled sprite sheet generator script
└── tools/generate_rimuru.py       # Rimuru Slime pack generator (24f walk + 13 cel-shaded clips)
```

## Build & Run

### Prerequisites

- Windows 10 / Windows 11 (x64)
- [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) (for building from source)

### Commands

```powershell
# Build entire solution (Release, zero warnings)
dotnet build DeskMate.sln -c Release

# Run unit and character pack tests
dotnet test DeskMate.sln -c Release --no-build --verbosity normal

# Run the desktop app
dotnet run --project src/DeskMate.App/DeskMate.App.csproj -c Release

# Publish portable framework-dependent package
dotnet publish src/DeskMate.App/DeskMate.App.csproj -c Release -r win-x64 --self-contained false -o artifacts/publish-fd
```

## Adding Custom Characters

Drop any character folder containing a valid `character.json` and PNG sprite sheet(s) into `%AppData%\DeskMate\characters\` (or click **Open characters folder** in Settings), then click **Reload packs**.

See [docs/character-pack-spec.md](docs/character-pack-spec.md) for the complete schema v1 specification and security constraints.

## License

MIT License — see [LICENSE](LICENSE).
