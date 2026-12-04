# STLoader Engine & Injection Architecture Design

## 1. Purpose
This document evaluates Steam library tooling mechanisms—comparing **DLL Proxying**, **Process/AppList Injection**, **API Emulation**, **Launcher Wrappers**, and **Native Config/File-Drop Staging**—and documents the architecture chosen for **STLoader** (`v1.5.0+`).

## 2. Comparative Matrix

| Approach / Reference Tool | Mechanism | External Extension Required? | Pros | Cons / Constraints |
| --- | --- | --- | --- | --- |
| **Native File-Drop + Config Staging** *(STLoader Primary)* | Parses `.lua` directives (`addappid`, `setManifestid`) in C#; manages `.lua` archive in `Documents\STLoader\lua-scripts\`, stages `.manifest` blobs in `depotcache\`, and records backup-protected depot entries | **No** | Zero native memory hooks; clean Managed C#; zero antivirus false positives; deterministic backup & unload across Steam updates | Stock `steam.exe` enforces account license checks natively—does not unlock unowned apps without Steam account entitlement or an external plugin |
| **Launcher Wrapper** *(STLoader Game Launch Helper)* | Locates installed game `.exe` via `appmanifest_*.acf`, runs pre-launch cloud save restore / post-exit save & achievement backup, sets `steam_appid.txt` if needed | **No** | Simple process lifecycle orchestration; integrates directly with Cloud Sync & Error 54 checks | Cannot mount unowned encrypted depots by itself |
| **DLL Proxying (`hid.dll` / `version.dll`)** *(SteamTools, CreamAPI)* | Places a native Win32 proxy DLL beside `steam.exe` or game `.exe` to hook Steam API / `steamclient.dll` exports in-process | External binary (`hid.dll`) | Hooks runtime checks inside live `steam.exe` session | Fragile across Steam client updates; frequent Windows Defender flags; high crash risk; circumvents licensing/DRM when used for unowned software |
| **Process Injection / AppList** *(GreenLuma)* | Standalone injector spawns `steam.exe` with injected native DLL + AppList config | External injector binaries | Dynamically alters Steam AppList state at runtime | Tightly coupled to closed Steam offsets; elevated privileges; blocked by anti-cheat /Defender |
| **Offline Steam API Emulator** *(Goldberg)* | Replaces `steam_api(64).dll` in a game directory for offline LAN play & local achievements | Per-game DLL swap | Useful for LAN preservation and isolated offline testing | Requires modifying game binaries per title; breaks Steam Cloud/VAC/online features |

## 3. Architectural Decision for STLoader
1. **Primary Mode (`BuiltInPrimary` — No External Extension Required)**:
   - Implemented entirely in managed `.NET 8` C# (`LuaScriptParser` + `SteamInstallerService`).
   - Stores canonical `.lua` metadata under `%USERPROFILE%\Documents\STLoader\lua-scripts\<AppID>.lua`.
   - Stages `.manifest` dependencies into `<SteamPath>\depotcache` and `<SteamPath>\config\depotcache`, validates all payloads via `ArtifactValidator`, records transactional backups in `Documents\STLoader\backups\`, and maintains clean unload semantics without leaving orphan files.
   - **Boundary**: STLoader intentionally does **not** build or inject binary hook DLLs (`hid.dll` / memory patches) into `steam.exe`.
2. **Compatibility Fallback (`SteamToolsFallback` Toggle)**:
   - Located in **Settings -> Injection & Sync**.
   - When enabled, routes `.lua` placement to `<SteamPath>\config\stplug-in\<AppID>.lua` for users running a pre-existing SteamTools installation.
