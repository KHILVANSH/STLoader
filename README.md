# STLoader

**STLoader** is a fast, lightweight Windows 10/11 x64 desktop application (`.NET 8 + WPF`) for browsing Steam games, managing `.lua` and `.manifest` library artifacts, backing up Steam game saves and achievements locally or to cloud drives, diagnosing common Steam issues, and customizing themes.

[![Latest Release](https://img.shields.io/github/v/release/KHILVANSH/STLoader)](https://github.com/KHILVANSH/STLoader/releases/latest)
[![Platform](https://img.shields.io/badge/platform-Windows%2010%2F11%20x64-1E90FF)](https://github.com/KHILVANSH/STLoader/releases)

## Download & Auto-Update Options

- **Portable Single-File Executable (`STLoader.exe`)**: Self-contained `.NET 8` desktop binary from [GitHub Releases](https://github.com/KHILVANSH/STLoader/releases/latest) — no installer needed. Supports silent in-app self-update + restart (`Update Now`).
- **Unpacked File-Patch Bundle (`STLoader-files.zip`)**: Framework-dependent multi-file folder (`Requires .NET 8.0 Desktop Runtime x64`) that updates purely via tiny file patches (`STLoader-patch.zip`) in-app with no `.exe` download needed, plus live zero-restart config syncing (`Sync Config Files`).

On startup, STLoader organizes user data under `%USERPROFILE%\Documents\STLoader\` (`cloud-saves\`, `achievements\`, `lua-scripts\`, `backups\`, `logs\`, `themes\`, `crashlogs\`, `cache\`) and idempotently migrates any legacy files placed next to the executable.

## Feature Matrix

| Feature Area | Highlights in v1.5.5 |
| --- | --- |
| **Game Search & Sort** | Debounced lag-free search, **Relevance / Top / Newest / Random** (`RandomNumberGenerator` offset catalog sampling), local catalog + Steam Store / SteamDB / `steamtools.site` sources |
| **25 Curated Categories** | Genre cards with preview banners & descriptions, **Load More** pagination, plus strict descriptor-verified 18+ NSFW categories (gated & off by default) |
| **Media & Trailers** | Inline HLS/MP4 trailers (`Edge WebView2` + `hls.js`), large lightbox viewer, synchronized thumbnail slider, smooth side-scrolling |
| **Lua & Manifest Staging** | **Built-in Primary** engine (`LuaScriptParser` + `Documents\STLoader\lua-scripts` + `depotcache`) with timestamped backups, live processing logs, clean **Unload**, and optional **SteamTools Fallback** toggle |
| **Cloud Save & Achievement Backup** | Guided 3-step backup/restore for `userdata` saves & `appcache\stats` achievement binaries; defaults to `Documents\STLoader\cloud-saves\` and mirrors stats to `achievements\`, plus OneDrive/Google Drive/Dropbox/rclone support |
| **Low-RAM Viewport Virtualization** | Software-rendered WPF shell (`~150 MB` working set / `< 85 MB` private idle RAM), 180px decoded posters, off-screen skeleton unloading |
| **Overhauled Settings & Themes** | Two-pane Settings (`General`, `Appearance`, `Paths`, `Injection`, `Repair`, `Network`, `Advanced`, `About`) hiding extra toolbar chrome while open; System, Dark (`#0D0D0D`), and Light (`#F4F7FB`) palettes + dark DWM title bars + **14 display-synced animated backgrounds** (Drifting Gradient Mesh, Dim Parallax Starfield, Scanline Sweep, Rain on Glass, Bokeh Dust Motes, Isometric Grid Pulse, Aurora Bands, Topographic Contours, Film Grain + Vignette, Hex Lattice Travel, Ink Bloom, Vinyl Groove Rotation, Layered Waves, Calm Static) with live previews, pause on blur/hide, and Reduced Motion support |
| **Silent In-App Updater & Toast** | Happy-Eyeballs resumable streaming downloads (`HTTP Range` resume, 45s per-chunk stall timeout, live `MB/s` speed, `Cancel` button), `STLoader-patch.zip` file deltas or PE-validated binary swap (`STLoader.exe`), zero-restart `Sync Config Files`, interpolated progress bars, and opaque auto-dismiss notification toast with hover pause |
| **Enhanced Steam Repair** | Plain-English problem-first **Settings -> Repair** layout with **Check Steam** / **Auto-Fix Common Issues**, inline result log, non-Valve system DLL override detection & `.disabled` toggle (`Disable Blocking DLLs` / `Restore DLLs`), Windows Security **Protection History** shortcut & confirmed folder exclusion, `steamui.dll` PE/arch checks, compatibility flag cleanup, crash/staging cleanup, `SteamService.exe /repair`, `steam://` repair, VDF/manifest validation & `.bak` restore, cache clears, dead library paths, VC++ links, DNS/CDN & firewall rules, safe display mode, **Preview Library Fix**, and Error 54 DRM unpack |
| **Diagnostics & Feedback** | Automatic sanitized crash reports in `crashlogs\` with `CrashReportDialog` redirect actions, exponential-backoff offline-queued feedback client, accessible external links in Credits |

## Requirements

- **OS**: Windows 10 or Windows 11 (64-bit)
- **Standalone EXE**: Self-contained (`.NET 8` bundled inside `STLoader.exe`); Microsoft Edge WebView2 Runtime is recommended for inline video trailers (checked on first run with official download links).
- **Building from Source**: [.NET 8+ SDK](https://dotnet.microsoft.com/en-us/download/dotnet/8.0)

## Keyboard & Mouse Controls

- `/` or `Ctrl+F`: Focus search box
- `Enter`: Search immediately or confirm selected game
- `Arrow keys`: Navigate the poster grid or lightbox media
- `Mouse Button 4 / 5` (`XButton1` / `XButton2`): History Back / Forward across pages (or Prev/Next in media viewer; automatically ignored inside text inputs)
- `Mouse Wheel / Tilt`: Smooth horizontal scroll on the media strip
- `Esc`: Close expanded media viewer or confirm panel

## Build from Source

```powershell
# Run application
dotnet run --project src\STLoader

# Run automated xUnit test suite
dotnet test STLoader.sln -c Release

# Publish standalone self-contained single-file executable
dotnet publish src\STLoader\STLoader.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o publish_out
```

## Troubleshooting

- **Missing Prerequisites / WebView2 Trailers**: Use `Check Prerequisites` in **Settings -> General** to verify `.NET 8`, Steam, and `Edge WebView2`.
- **Feedback Endpoint Returns HTTP 500**: Check exact server message surfaced in the Feedback dialog (for custom proxies, verify `GITHUB_TOKEN` secret is deployed via `wrangler secret put GITHUB_TOKEN`). Failed submissions queue automatically in `feedback-queue.json` and **Open GitHub Issues** remains available directly.
- **Steam Library / Manifest Issues**: Run **Dry Run Preview** then **Safe Fix Issues** under **Settings -> Repair**, or inspect logs under `%USERPROFILE%\Documents\STLoader\logs\` and `crashlogs\`.
- **Script Staging Architecture**: See [INJECTOR_DESIGN.md](INJECTOR_DESIGN.md) for the technical breakdown of Built-in Primary staging vs external SteamTools compatibility fallback.
