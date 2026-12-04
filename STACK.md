# STLoader Technology Stack

## Core Runtime & UI Framework
- **Language / SDK**: C# 12 on .NET 8 (`net8.0-windows`, `x64`, self-contained single-file publish)
- **Desktop UI**: WPF (`UseWPF=true`) with custom chrome/styles in `src/STLoader/App.xaml` and dynamic resource theming in `Services/ThemeService.cs`
- **Embedded Browser / Video**: `Microsoft.Web.WebView2` (`1.0.2903.40`) + embedded `Assets/hls.min.js` for Steam HLS/DASH trailers (lazy-initialized on trailer Play)
- **Tests**: xUnit (`tests/STLoader.Tests/STLoaderTests.cs`)

## Build & Publish Commands
- Test: `dotnet test STLoader.sln -c Release`
- Portable single-file publish:
  `dotnet publish src\STLoader\STLoader.csproj -c Release -r win-x64 --self-contained true -p:PublishSingleFile=true -p:IncludeNativeLibrariesForSelfExtract=true -o publish_out`

## Entry Points
- Application startup & unhandled exception handlers: `src/STLoader/App.xaml` & `src/STLoader/App.xaml.cs`
- Main window UI & input hooks: `src/STLoader/Views/MainWindow.xaml` & `src/STLoader/Views/MainWindow.xaml.cs`
- Primary state & commands: `src/STLoader/ViewModels/MainViewModel.cs`

## State & Persistence Locations
- Configuration: `AppConfig` serialized via `ConfigService` (`config.json` / `%USERPROFILE%\Documents\STLoader\`)
- Cache: `CacheService` (`cache/search/`, `cache/probes/`, `cache/posters/`, `cache/artifacts/`, `cache/metadata/`, `cache/catalog.json`)
- History: `HistoryService` (`cache/history.json`)
- Cloud Backups: `CloudSaveService` (`<SyncFolder>/STLoader-CloudBackups/<AppId>/` or Documents default)
- Logs & Crash Reports: `AppLogger` (`logs/stloader-*.log`) and `CrashLogService` (`crashlogs/crash-*.log`)
- Serverless Feedback Proxy: `docs/feedback-worker/worker.js` (Cloudflare Worker)
