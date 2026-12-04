# Progress Log

## Baseline (P0 — Completed)
- **Date**: 2026-12-04
- **Baseline Test Suite**: `25 passed, 0 failed` (`STLoader v1.4.2`)
- **Idle Memory Baseline (`publish\STLoader.exe`)**:
  - `WorkingSet64`: **494.6 MB**
  - `PrivateMemorySize64`: **417.3 MB**
- **Live Feedback Endpoint Probe (`https://stloader-feedback.stloader.workers.dev`)**:
  - Observed `HTTP 500` with body: `Server missing GITHUB_TOKEN secret`.
  - Root cause: Worker responds with diagnostic text on 4xx/5xx, but `FeedbackService.SubmitAsync` truncated `respText`, showed generic `"Server returned HTTP 500."`, lacked retry/backoff, and had no offline queue.

## Completed: P1 — Bug Cluster (P1a, P1b, P1c)
- **P1a (Feedback Resilience)**: Added payload caps (`120` title / `4000` body / `3000` diagnostics), exact server error extraction (`HTTP 500: Server missing GITHUB_TOKEN secret` surfaced verbatim), 3-attempt exponential backoff with jitter, and persistent `feedback-queue.json` + **Retry Queued** button in `FeedbackDialog`.
- **P1b (Mouse 4/5 History)**: Added bounded `_navBackStack` / `_navForwardStack` in `MainViewModel` + text-input focus/hit-test guard in `MainWindow.xaml.cs` with boundary inertness and 100-cycle navigation test.
- **P1c (Memory Reduction)**:
  - Before: `494.6 MB` WorkingSet / `417.3 MB` Private
  - After: `150.7 MB` WorkingSet (**-69.5%**) / `73.9 MB` Private (**-82.3%**)
  - Verified: `dotnet test STLoader.sln -c Release` -> **27 passed, 0 failed**.

## Completed: P2 — Documents Folder
- `%USERPROFILE%\Documents\STLoader\` subfolder tree implemented in `ConfigService.WorkspaceSubfolders`: `cloud-saves`, `achievements`, `lua-scripts`, `backups`, `logs`, `themes`, `crashlogs`, `cache`.
- Idempotent migration copies legacy portable files into Documents on first run without overwriting existing data (`MigrateLegacyDataIdempotently`).
- Default cloud backup targets `Documents\STLoader\cloud-saves` and mirrors achievement stat binaries into `Documents\STLoader\achievements\<appId>\`.
- Added **Open STLoader Folder** affordance in Settings and verified with `dotnet test STLoader.sln -c Release` -> **28 passed, 0 failed**.

## Completed: P3 — Settings Overhaul
- Split Settings into 8 deep-linkable sub-areas (`General`, `Appearance`, `Paths`, `Injection`, `Repair`, `Network`, `Advanced`, `About`) persisted in `AppConfig.LastSettingsSection`.
- Hides search bar, sort controls, global navigation toolbar, and Cloud Sync bar (`ShowGlobalChrome` / `ShowCloudSyncBar`) while Settings is open, with `< Back to Library` restoring navigation cleanly.

## Completed: P4 — Animated Background Themes
- Added 4 subtle token-driven background styles (`Waves`, `Aurora`, `Mesh`, `Static`) running at 12fps in both Dark (`#0D0D0D`) and Light (`#F4F7FB`) palettes.
- Honors Windows reduced-motion preference (`SystemParameters.ClientAreaAnimation`), with live clickable preview tiles inside **Settings -> Appearance**.

## Completed: P5 — Enhanced Repair Section
- Added `DiagnosticSeverity` (`Info`, `Warning`, `Critical`) + color-coded badges (`SeverityBadge`) per diagnostic item.
- Added detection for **Absent Depot Content** (`appmanifest_*.acf`), **Corrupt Steam Configs (VDF)** syntax, and **Orphaned Library Manifests**.
- Added **Dry Run Preview** (`dryRun: true`) and **Safe Fix Issues** (`bootStrapperInhibitAll` cleanup + Lua/manifest repair).

## Pause Point Before P6
- P0 through P5 are complete and verified.
- Ready for user model switch before starting **P6 — Own Injector**, **P7 — Credits Redirect**, and **P8 — Docs & Release**.
