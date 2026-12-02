# DeskMate Workspace Rules

## Mandatory Git, Versioning & CI Workflow
1. Never leave verified code, asset, test, or workflow changes uncommitted locally.
2. Before committing, run the local CI mirror cleanly with zero warnings:
   - `dotnet restore DeskMate.sln`
   - `dotnet build DeskMate.sln -c Release --no-restore`
   - `dotnet test DeskMate.sln -c Release --no-build --verbosity normal`
   - `dotnet publish src/DeskMate.App/DeskMate.App.csproj -c Release -r win-x64 --self-contained false -o artifacts/DeskMate-win-x64`
3. Update `Version` / `AssemblyVersion` / `FileVersion` in `Directory.Build.props` and add an entry to `CHANGELOG.md` for every user-facing change, fix, or test milestone.
4. Use Conventional Commits (`feat:`, `fix:`, `test:`, `docs:`, `chore:`), create an annotated tag (`vX.Y.Z` for releases or `vX.Y.Z-test.N` for test builds), push to `origin` (`git push origin main --follow-tags`), and verify GitHub Actions CI completes with `conclusion: success` (see the `git-release-ci` skill).

## Windows / WPF / .NET 10 Engineering Invariants
- Preserve `ShutdownMode="OnExplicitShutdown"` in `App.xaml` and keep `SettingsWindow` lazy-loaded.
- Never insert keys into `Window.Resources` before `InitializeComponent()` when XAML declares the same keys; apply Dark/Light brush overrides after `InitializeComponent()` and before `Show()`.
- Keep `LayeredSpriteWindow` backed by a single reusable `PersistentDibSurface` (zero per-frame GDI allocations) and use `WM_NCHITTEST` alpha checking rather than `WS_EX_TRANSPARENT` for normal transparent pixels.
- Filter `WorkerW`, `Progman`, `Shell_TrayWnd`, and Windows shell processes in fullscreen checks; clamp simulation `deltaTime` (`<= 0.10s`) and unsubscribe all `SystemEvents` on `Dispose()`.
- Keep `<RuntimeIdentifiers>win-x64</RuntimeIdentifiers>` in `DeskMate.App.csproj` so `dotnet publish -r win-x64` works reliably on CI.
