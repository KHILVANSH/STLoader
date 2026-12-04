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

## P6 — Own Injector (STOP BEFORE THIS PHASE)
Research (`INJECTOR_DESIGN.md`) and implement built-in primary Lua/manifest injection without external SteamTools dependency, keeping SteamTools behind a fallback toggle.

## P7 — Credits Redirect
Accessible keyboard-focusable external link button(s) in Credits / About opening in the default browser.

## P8 — Docs and Release
Complete `README.md`, `CHANGELOG.md`, version bump, privacy audit, single-file release build, and GitHub release.
