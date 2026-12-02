---
name: git-release-ci
description: >-
  Run DeskMate's pre-push .NET 10 CI verification pipeline, bump version and
  CHANGELOG.md, commit and tag releases or test builds, push to GitHub, and
  verify GitHub Actions workflow success without requiring gh CLI. Use after
  any code, asset, test, or workflow modification in this repository.
---

# DeskMate Git Release & CI Verification

## Steps

1. **Verify exact CI pipeline locally (must exit 0 with 0 warnings):**
   ```powershell
   dotnet restore DeskMate.sln
   dotnet build DeskMate.sln -c Release --no-restore
   dotnet test DeskMate.sln -c Release --no-build --verbosity normal
   dotnet publish src/DeskMate.App/DeskMate.App.csproj -c Release -r win-x64 --self-contained false -o artifacts/DeskMate-win-x64
   ```

2. **Bump version & update `CHANGELOG.md`:**
   - Update `<Version>`, `<AssemblyVersion>`, and `<FileVersion>` in `Directory.Build.props`.
   - Document changes under `[X.Y.Z]` or `[X.Y.Z-test.N]` in `CHANGELOG.md`.

3. **Commit, tag, and push to GitHub:**
   ```powershell
   git add -A
   git commit -m "<type>(<scope>): <concise summary>"
   git tag -a v<version> -m "DeskMate v<version>: <summary>"
   git push origin main --follow-tags
   ```

4. **Verify GitHub Actions CI passes:**
   Query the latest runs for `Leoth01O2/DeskMate` (schedule a 60s wait via `schedule` if `status` is `queued` or `in_progress`):
   ```powershell
   $runs = Invoke-RestMethod -Uri 'https://api.github.com/repos/Leoth01O2/DeskMate/actions/runs?per_page=3' -Headers @{ 'User-Agent' = 'DeskMate-Check' }
   $runs.workflow_runs | Select-Object id, head_branch, head_sha, status, conclusion, html_url
   ```
   If `conclusion` is `failure`, inspect annotations on `/check-runs/<job_id>/annotations`, fix the root cause, and repeat from Step 1.
