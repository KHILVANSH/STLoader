# Phases

## P0 — Recon
Write `STACK.md`, `MAP.md`, `ASSUMPTIONS.md`, `PROGRESS.md`, `DECISIONS.md`, and `AGENTS.md`.
Launch app and record idle working set / private memory baseline.
DoD: all files exist, app launches, baseline numbers recorded.

## P1 — Bug Cluster
- **P1a (Feedback HTTP 500)**: Surface server error text instead of generic status, cap payload size, add exponential backoff + jitter on transient failures, queue offline/failed submissions with retry.
- **P1b (Mouse Buttons 4/5)**: Reliable `XBUTTON1` / `XBUTTON2` history back/forward navigation across all views, ignoring text input focus, guarded against double triggers and history boundaries.
- **P1c (Memory Reduction)**: Profile and eliminate bitmap bloat, 60fps vector rasterization, unbounded caches, and WebView2 / collection retention. Cut idle RAM by 40%+.

## P2 — Documents Folder
Create `%USERPROFILE%\Documents\STLoader\` (`cloud-saves`, `achievements`, `lua-scripts`, `backups`, `logs`, `themes`, `crashlogs`). Migrate existing relative paths idempotently, set defaults for cloud saves & achievements, and add an "Open Folder" action.

## P3 — Settings Overhaul
Organize Settings into sub-areas (`General`, `Appearance`, `Paths`, `Injection`, `Repair`, `Network`, `Advanced`, `About`). Hide search bar, top toolbar tabs, and extra global chrome while Settings is open, with clean Back navigation and sub-area persistence.

## P4 — Animated Themes
Ship all 12 named GPU/transform-composited themes (`Drifting gradient mesh`, `Dim parallax starfield`, `Scanline sweep`, `Rain on glass`, `Bokeh dust motes`, `Isometric grid pulse`, `Aurora bands`, `Topographic contours`, `Film grain + vignette breathing`, `Hex lattice travel`, `Ink bloom`, `Vinyl groove rotation`) plus default `Waves` and zero-motion `Static` in both Dark and Light palettes, `<= 5%` idle CPU (12fps transform/opacity only), pausing on window blur/hide, static frame under reduced motion, and live muted preview tiles inside Settings -> Appearance.

## P5 — Enhanced Repair Section
Per-item severity (`Critical`, `Warning`, `Info`), deeper detection (missing manifests, absent depot content, broken shortcuts/paths, corrupt VDF/config, orphaned stplug-in entries), Dry-Run report mode, and Safe-Fix-Only mode.

## P6 — Own injector (currently broken — fix before extending)

### P6.0 — Triage the existing implementation
Reproduce the failure. Capture: does the DLL load at all (Process Explorer →
loaded modules), does it get as far as the hook, what does the log say, does
Steam reject it or silently ignore it. Write the finding to PROGRESS.md before
touching code. Do not rewrite blind.

### P6.1 — Analyze SteamTools (reference only)
SteamTools is closed-source. Treat it as a black box first, a binary second.

Static:
- `die` / Detect It Easy: compiler, packer, architecture.
- If packed (VMProtect/Themida/UPX): find OEP in x64dbg, dump with Scylla,
  fix imports, then load into Ghidra or IDA Free. If unpacking stalls, work
  from the packed binary's imports and strings instead of burning the phase.
- Export table: which `steamclient` / `steam_api` ordinals it proxies, if any.
- Strings: `config.vdf`, `appmanifest`, `depotcache`, `lua`, `steam://`,
  `-console`, `libraryfolders`. These name its mechanism.

Dynamic:
- ProcMon filtered to `steam.exe` + SteamTools: every file write, every reg key.
- API Monitor on `SteamAPI_*` and `CreateRemoteThread`/`LoadLibrary`.
- Note where it drops its lua payload, what the lua schema looks like, and
  whether it edits VDF directly or asks Steam to.

Deliverable: `INJECTOR_DESIGN.md` — mechanism table (DLL proxy vs. launcher
wrapper vs. config/VDF injection vs. file-drop), what SteamTools actually does,
what we do instead, and why. Behavior only, no copied code.

### P6.2 — Implement
Rebuild the primary path on the mechanism P6.1 identifies as ours. SteamTools
stays behind a fallback toggle, off by default. Handle: Steam already running,
Steam not running, Steam updating, our DLL missing, version mismatch.
DoD: injects a test lua into a live session, clean unload, Steam restart
survives it, fallback toggle verified, failure paths log a readable reason.

## P7 — Credits Redirect
Accessible keyboard-focusable external link button(s) in Credits / About opening in the default browser.

## P8 — Docs and Release
Complete `README.md`, `CHANGELOG.md`, version bump, privacy audit, single-file release build, and GitHub release.
