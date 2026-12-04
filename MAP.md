# STLoader Feature-to-File Map

| Feature Area | Primary Files |
| --- | --- |
| App Startup, Prerequisites & Crash Guard | `src/STLoader/App.xaml`, `src/STLoader/App.xaml.cs`, `src/STLoader/Services/PrerequisiteService.cs`, `src/STLoader/Views/PrerequisiteDialog.xaml(.cs)`, `src/STLoader/Services/CrashLogService.cs`, `src/STLoader/Views/CrashReportDialog.xaml(.cs)` |
| Main Shell, Results Grid & Settings View | `src/STLoader/Views/MainWindow.xaml`, `src/STLoader/Views/MainWindow.xaml.cs`, `src/STLoader/ViewModels/MainViewModel.cs`, `src/STLoader/ViewModels/GameItemViewModel.cs` |
| Search, Sort, Categories & NSFW Filtering | `src/STLoader/Services/SearchService.cs`, `src/STLoader/Services/NsfwFilterService.cs`, `src/STLoader/Services/TitleNormalizer.cs`, `src/STLoader/Views/NsfwPromptDialog.xaml(.cs)` |
| Metadata, Posters & Trailers | `src/STLoader/Services/MetadataService.cs`, `src/STLoader/Services/PosterService.cs`, `src/STLoader/Services/CacheService.cs`, `src/STLoader/Services/ResilientHttpClient.cs` |
| Artifact Download, Validation & Steam Install | `src/STLoader/Services/ArtifactService.cs`, `src/STLoader/Services/ArtifactValidator.cs`, `src/STLoader/Services/SteamInstallerService.cs`, `src/STLoader/Services/BackupService.cs` |
| Cloud Save & Achievement Backup | `src/STLoader/Services/CloudSaveService.cs`, `src/STLoader/Models/AppConfig.cs` |
| Steam & SteamTools Diagnostics / Repair | `src/STLoader/Services/SteamRepairService.cs` |
| Feedback Form & Serverless Worker | `src/STLoader/Services/FeedbackService.cs`, `src/STLoader/Views/FeedbackDialog.xaml(.cs)`, `docs/feedback-worker/worker.js` |
| Theme Engine & DWM Dark Title Bar | `src/STLoader/Services/ThemeService.cs` |
| Updates & Toast Notifications | `src/STLoader/Services/UpdateService.cs` |
| Unit Tests | `tests/STLoader.Tests/STLoaderTests.cs` |
