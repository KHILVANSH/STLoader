using System.Collections.ObjectModel;
using System.IO;
using System.Windows;
using System.Windows.Media.Imaging;
using STLoader.Models;
using STLoader.Services;

namespace STLoader.ViewModels;

public sealed class CategoryItemViewModel : ObservableObject
{
    private BitmapImage? _previewImage;

    public CategoryItemViewModel(CategoryDefinition model)
    {
        Model = model;
    }

    public CategoryDefinition Model { get; }
    public int TagId => Model.TagId;
    public string Name => Model.Name;
    public string Description => Model.Description;
    public bool IsNsfwCategory => Model.IsNsfwCategory;
    public bool ShowPreviewImage => !IsNsfwCategory && PreviewImage is not null;

    public BitmapImage? PreviewImage
    {
        get => _previewImage;
        set
        {
            if (SetProperty(ref _previewImage, value))
                OnPropertyChanged(nameof(ShowPreviewImage));
        }
    }
}

public sealed class InstallStepViewModel : ObservableObject
{
    private StepStatus _status = StepStatus.Pending;
    private string _detail = string.Empty;

    public int StepIndex { get; init; }
    public string Name { get; init; } = string.Empty;

    public StepStatus Status
    {
        get => _status;
        set
        {
            if (SetProperty(ref _status, value))
            {
                OnPropertyChanged(nameof(Marker));
                OnPropertyChanged(nameof(IsRunning));
            }
        }
    }

    public string Detail
    {
        get => _detail;
        set => SetProperty(ref _detail, value);
    }

    public bool IsRunning => Status == StepStatus.Running;

    public string Marker => Status switch
    {
        StepStatus.Pending => "[ ]",
        StepStatus.Running => "[>]",
        StepStatus.Succeeded => "[OK]",
        StepStatus.Skipped => "[-]",
        StepStatus.Failed => "[X]",
        _ => "[ ]"
    };
}

public sealed class MainViewModel : ObservableObject, IDisposable
{
    private readonly ConfigService _configService;
    private readonly AppConfig _config;
    private readonly AppLogger _logger;
    private readonly CacheService _cache;
    private readonly ResilientHttpClient _http;
    private readonly MetadataService _metadata;
    private readonly SearchService _search;
    private readonly ArtifactService _artifacts;
    private readonly PosterService _posters;
    private readonly HistoryService _history;
    private readonly BackupService _backups;
    private readonly SteamInstallerService _installer;
    private readonly CloudSaveService _cloudSync;
    private readonly UpdateService _updater;
    private readonly SteamRepairService _repair;
    private readonly FeedbackService _feedback;

    private CancellationTokenSource? _searchCts;
    private CancellationTokenSource? _enrichCts;
    private CancellationTokenSource? _installCts;
    private CancellationTokenSource? _confirmMetaCts;

    private string _searchQuery = string.Empty;
    private string _statusMessage = "Type a game name or Steam AppID to search.";
    private string _loadingMessage = "Looking for matching games...";
    private bool _isNetworkOffline;
    private bool _isSearching;
    private int _selectedIndex = -1;
    private GameItemViewModel? _selectedGame;
    private GameItemViewModel? _confirmGame;
    private bool _isInstalling;
    private int _installProgressPercent;
    private InstallResult? _installResult;
    private SortMode _selectedSort = SortMode.Relevance;
    private ViewTabMode _activeTab = ViewTabMode.Search;
    private bool _isCloudPanelOpen;
    private string _cloudStatusMessage = string.Empty;
    private bool _isCloudBusy;
    private CloudSyncReport? _lastCloudReport;
    private bool _isTrailerPlaying;
    private bool _isTrailerMuted = true;
    private string? _trailerError;
    private bool _isMediaExpanded;
    private string _updateStatusMessage = $"Auto-update check is off (installed: v{UpdateService.GetCurrentVersionString()}).";
    private UpdateCheckResult? _lastUpdateResult;
    private bool _isCheckingUpdates;
    private bool _isUpdatingApp;
    private bool _isUpdateToastVisible;
    private string _updateToastTitle = "NEW UPDATE AVAILABLE";
    private double _updateToastTotalSeconds = 10.0;
    private double _updateToastRemainingSeconds = 10.0;
    private bool _isUpdateToastAutoDismissEnabled = true;
    private bool _isUpdateToastHovered;
    private double _updateDownloadPercent;
    private double _smoothInstallProgressPercent;
    private double _smoothUpdateDownloadPercent;
    private int _lastToastWholeSecond = -1;
    private string _lastNsfwPromptQuery = string.Empty;
    private bool _isRepairBusy;
    private string _repairStatusMessage = "Click Check Steam to scan for problems, or Auto-Fix Common Issues.";
    private string _error54AppIdInput = string.Empty;
    private CategoryDefinition? _activeCategory;
    private CategoryDefinition? _pendingNsfwCategory;
    private int _categoryOffset;
    private bool _canLoadMore;
    private bool _isLoadingMore;

    private readonly List<NavigationSnapshot> _navBackStack = [];
    private readonly List<NavigationSnapshot> _navForwardStack = [];
    private bool _isRestoringNavigation;
    private readonly CancellationTokenSource _lifetimeCts = new();
    private CancellationTokenSource? _updateCts;
    private bool _disposed;
    private bool _isWindowBlurredOrHidden;

    private sealed record NavigationSnapshot(
        ViewTabMode Tab,
        CategoryDefinition? Category,
        GameResult? ConfirmGameModel);

    public event Action<int, string>? NsfwPromptRequested;

    public MainViewModel()
    {
        _configService = new ConfigService();
        _config = _configService.LoadOrCreate();

        var logDir = _configService.ResolvePath(_config.LogDir);
        var cacheDir = _configService.ResolvePath(_config.CacheDir);
        var downloadDir = _configService.ResolvePath(_config.DownloadDir);
        var backupDir = _configService.ResolvePath(_config.BackupDir);

        _logger = new AppLogger(logDir);
        _logger.Info("APP", $"STLoader started. SteamPath={_config.SteamPath}");

        _cache = new CacheService(cacheDir);
        _http = new ResilientHttpClient(_config, _logger);
        _metadata = new MetadataService(_config, _cache, _http, _logger);
        _search = new SearchService(_config, _cache, _http, _logger, _metadata);
        _artifacts = new ArtifactService(_config, _cache, _http, _logger, downloadDir);
        _posters = new PosterService(_config, _cache, _http);
        _history = new HistoryService(cacheDir);
        _backups = new BackupService(backupDir, _logger);
        _installer = new SteamInstallerService(_config, _artifacts, _backups, _logger, cacheDir, downloadDir);
        _cloudSync = new CloudSaveService(_config, _backups, _logger);
        _updater = new UpdateService(_config, _http, _logger);
        _repair = new SteamRepairService(_config, _http, _backups, _logger, downloadDir);
        _feedback = new FeedbackService(_config, _logger, queueDirectory: cacheDir);

        AddToSteamCommand = new RelayCommand(_ => _ = ExecuteInstallAsync(), _ => CanInstall);
        UnloadFromSteamCommand = new RelayCommand(_ => _ = ExecuteUnloadAsync(), _ => CanUnload);
        CloseConfirmCommand = new RelayCommand(_ => CloseConfirmPanel(), _ => !IsInstalling);
        OpenConfirmCommand = new RelayCommand(p => OpenConfirmFor(p as GameItemViewModel ?? SelectedGame));
        ClearHistoryCommand = new RelayCommand(_ => ClearHistory());
        ReshuffleCommand = new RelayCommand(_ => ReshuffleCurrent());
        ToggleCloudPanelCommand = new RelayCommand(_ => IsCloudPanelOpen = !IsCloudPanelOpen);
        BackupCloudCommand = new RelayCommand(p => _ = ExecuteCloudBackupAsync(p as GameItemViewModel), _ => !IsCloudBusy && (ActiveTab == ViewTabMode.Loaded || CloudTargetAppId > 0));
        RestoreCloudCommand = new RelayCommand(p => _ = ExecuteCloudRestoreAsync(p as GameItemViewModel), _ => !IsCloudBusy && (ActiveTab == ViewTabMode.Loaded || CloudTargetAppId > 0));
        BackupAllLoadedCommand = new RelayCommand(_ => _ = ExecuteBackupAllLoadedAsync(), _ => !IsCloudBusy);
        CheckUpdatesCommand = new RelayCommand(_ => _ = CheckForUpdatesAsync(userInitiated: true), _ => !IsCheckingUpdates && !IsUpdatingApp);
        UpdateAppCommand = new RelayCommand(_ => _ = ExecuteSilentUpdateAsync(), _ => !IsUpdatingApp && !IsCheckingUpdates);
        CancelUpdateCommand = new RelayCommand(_ => _updateCts?.Cancel(), _ => IsUpdatingApp);
        SyncConfigFilesCommand = new RelayCommand(_ => _ = ExecuteSyncConfigFilesAsync(), _ => !IsUpdatingApp && !IsCheckingUpdates);
        PrevMediaCommand = new RelayCommand(_ => StepMedia(-1), _ => ConfirmGame?.MediaItems.Count > 1);
        NextMediaCommand = new RelayCommand(_ => StepMedia(1), _ => ConfirmGame?.MediaItems.Count > 1);
        SelectCategoryCommand = new RelayCommand(p => { if (p is CategoryItemViewModel cat) _ = ExecuteCategorySearchAsync(cat); });
        LoadMoreCommand = new RelayCommand(_ => _ = ExecuteLoadMoreAsync(), _ => CanLoadMore && !IsLoadingMore && !IsSearching);
        ToggleMediaExpandedCommand = new RelayCommand(_ => IsMediaExpanded = !IsMediaExpanded, _ => ConfirmGame?.HasMediaItems == true);
        SelectSettingsSectionCommand = new RelayCommand(p => { if (p is string sec) SelectedSettingsSection = sec; });
        SelectBackgroundStyleCommand = new RelayCommand(p => { if (p is string bg) SelectedBackgroundStyle = bg; });
        BackFromSettingsCommand = new RelayCommand(_ => ExitSettingsView());
        ClearCacheCommand = new RelayCommand(_ => ExecuteClearLocalCache());
        DismissUpdateToastCommand = new RelayCommand(_ => IsUpdateToastVisible = false);
        DisableUpdateToastCommand = new RelayCommand(_ => { ShowUpdateToastNotifications = false; IsUpdateToastVisible = false; });
        RunDiagnosticsCommand = new RelayCommand(_ => RunSteamDiagnostics(), _ => !IsRepairBusy);
        FullSafeRepairCommand = new RelayCommand(_ => _ = RunRepairAsync(() => _repair.RunFullSafeSteamRepairAsync()), _ => !IsRepairBusy);
        RepairSteamUiDllCommand = new RelayCommand(_ => _ = RunRepairAsync(() => Task.FromResult(_repair.Client.RepairSteamStartupAndUiDll(forceCoreRedownload: false, relaunchSteam: true))), _ => !IsRepairBusy);
        DisableSystemDllsCommand = new RelayCommand(_ => _ = RunRepairAsync(() => Task.FromResult(_repair.Client.DisableSystemDllOverrides())), _ => !IsRepairBusy);
        RestoreSystemDllsCommand = new RelayCommand(_ => _ = RunRepairAsync(() => Task.FromResult(_repair.Client.RestoreDisabledSystemDllOverrides())), _ => !IsRepairBusy);
        OpenWindowsSecurityCommand = new RelayCommand(_ => _ = RunRepairAsync(() => Task.FromResult(_repair.Client.OpenWindowsSecurityThreats())), _ => !IsRepairBusy);
        ForceCoreRepairCommand = new RelayCommand(_ => _ = RunRepairAsync(() => Task.FromResult(_repair.Client.RepairSteamStartupAndUiDll(forceCoreRedownload: true, relaunchSteam: true))), _ => !IsRepairBusy);
        ClearCompatFlagsCommand = new RelayCommand(_ => _ = RunRepairAsync(() => Task.FromResult(_repair.Client.ClearSteamCompatibilityFlags())), _ => !IsRepairBusy);
        RepairSteamServiceCommand = new RelayCommand(_ => _ = RunRepairAsync(() => Task.FromResult(_repair.Client.RepairSteamClientService())), _ => !IsRepairBusy);
        RepairUrlProtocolCommand = new RelayCommand(_ => _ = RunRepairAsync(() => Task.FromResult(_repair.Client.RepairSteamUrlProtocol())), _ => !IsRepairBusy);
        RepairDryRunCommand = new RelayCommand(_ => _ = RunRepairAsync(() => _repair.RepairSteamToolsArtifactsAsync(CancellationToken.None, dryRun: true)), _ => !IsRepairBusy);
        RepairArtifactsCommand = new RelayCommand(_ => _ = RunRepairAsync(() => _repair.RepairSteamToolsArtifactsAsync()), _ => !IsRepairBusy);
        ClearSteamCacheCommand = new RelayCommand(_ => _ = RunRepairAsync(() => Task.FromResult(_repair.ClearSteamAppAndWebCache())), _ => !IsRepairBusy);
        ClearDownloadCacheCommand = new RelayCommand(_ => _ = RunRepairAsync(() => Task.FromResult(_repair.Client.ClearSteamDownloadCache())), _ => !IsRepairBusy);
        ClearWebShaderCacheCommand = new RelayCommand(_ => _ = RunRepairAsync(() => Task.FromResult(_repair.Client.ClearWebAndShaderCache())), _ => !IsRepairBusy);
        CleanCrashConfigsCommand = new RelayCommand(_ => _ = RunRepairAsync(() => Task.FromResult(_repair.Client.RepairCorruptConfigsAndCrashes())), _ => !IsRepairBusy);
        FlushNetworkDnsCommand = new RelayCommand(_ => _ = RunRepairAsync(() => _repair.Client.FlushNetworkAndDnsAsync()), _ => !IsRepairBusy);
        AddFirewallRulesCommand = new RelayCommand(_ => _ = RunRepairAsync(() => Task.FromResult(_repair.Client.AddSteamFirewallRules())), _ => !IsRepairBusy);
        ForceStopSteamCommand = new RelayCommand(_ => _ = RunRepairAsync(() => Task.FromResult(_repair.Client.ForceStopSteam())), _ => !IsRepairBusy);
        RestartSteamCommand = new RelayCommand(_ => _ = RunRepairAsync(() => Task.FromResult(_repair.RestartSteam())), _ => !IsRepairBusy);
        LaunchSteamSafeUiCommand = new RelayCommand(_ => _ = RunRepairAsync(() => Task.FromResult(_repair.Client.LaunchSteamWithArgs("-cef-disable-gpu -cef-disable-gpu-compositing -no-dwrite", "Safe UI"))), _ => !IsRepairBusy);
        FlushSteamConfigCommand = new RelayCommand(_ => _ = RunRepairAsync(() => Task.FromResult(_repair.FlushSteamConfigProtocol())), _ => !IsRepairBusy);
        OpenVcRedistCommand = new RelayCommand(_ => _ = RunRepairAsync(() => Task.FromResult(_repair.Client.OpenOfficialVcRedistDownload())), _ => !IsRepairBusy);
        AddDefenderExclusionCommand = new RelayCommand(_ => _ = RunRepairAsync(() => Task.FromResult(_repair.AddDefenderExclusion())), _ => !IsRepairBusy);
        RepairSteamToolsLoaderCommand = new RelayCommand(_ => _ = RunRepairAsync(() => _repair.RepairSteamToolsLoaderAsync()), _ => !IsRepairBusy);
        FixError54Command = new RelayCommand(_ => _ = RunError54FixAsync(), _ => !IsRepairBusy);

        foreach (var cat in SearchService.GetCuratedCategories())
            Categories.Add(new CategoryItemViewModel(cat));

        var activeBg = BackgroundThemeCatalog.NormalizeKey(_config.BackgroundStyle);
        foreach (var def in BackgroundThemeCatalog.All)
            BackgroundThemes.Add(new BackgroundThemeItemViewModel(def) { IsSelected = def.Key == activeBg });

        RefreshDetectedCloudProviders();
        InitializeSteps(isUnload: false);
        LoadInitialCachedView();

        if (_config.AutoUpdateFromRepo)
        {
            _ = CheckForUpdatesAsync(userInitiated: false);
        }
    }

    public ObservableCollection<GameItemViewModel> Results { get; } = [];
    public ObservableCollection<CategoryItemViewModel> Categories { get; } = [];
    public ObservableCollection<BackgroundThemeItemViewModel> BackgroundThemes { get; } = [];
    public ObservableCollection<InstallStepViewModel> InstallSteps { get; } = [];
    public ObservableCollection<string> ProcessingLogs { get; } = [];
    public ObservableCollection<string> DetectedCloudFolders { get; } = [];
    public ObservableCollection<DiagnosticCheck> DiagnosticChecks { get; } = [];
    public ObservableCollection<string> RepairLogs { get; } = [];

    public IReadOnlyList<SortMode> SortModes { get; } = [SortMode.Relevance, SortMode.Top, SortMode.Newest, SortMode.Random];
    public IReadOnlyList<ThemePreference> ThemeOptions { get; } = [ThemePreference.SystemDefault, ThemePreference.Dark, ThemePreference.Light];
    public IReadOnlyList<string> BackgroundStyles { get; } = [.. BackgroundThemeCatalog.All.Select(t => t.Key)];
    public IReadOnlyList<string> SettingsSections { get; } = ["General", "Appearance", "Paths", "Injection", "Repair", "Network", "Advanced", "About"];
    public IReadOnlyList<string> CloudProviderOptions { get; } = ["Auto", "OneDrive", "GoogleDrive", "Dropbox", "iCloudDrive", "CustomFolder", "Rclone"];

    public RelayCommand AddToSteamCommand { get; }
    public RelayCommand UnloadFromSteamCommand { get; }
    public RelayCommand CloseConfirmCommand { get; }
    public RelayCommand OpenConfirmCommand { get; }
    public RelayCommand ClearHistoryCommand { get; }
    public RelayCommand ReshuffleCommand { get; }
    public RelayCommand ToggleCloudPanelCommand { get; }
    public RelayCommand BackupCloudCommand { get; }
    public RelayCommand RestoreCloudCommand { get; }
    public RelayCommand BackupAllLoadedCommand { get; }
    public RelayCommand CheckUpdatesCommand { get; }
    public RelayCommand UpdateAppCommand { get; }
    public RelayCommand CancelUpdateCommand { get; }
    public RelayCommand SyncConfigFilesCommand { get; }
    public RelayCommand PrevMediaCommand { get; }
    public RelayCommand NextMediaCommand { get; }
    public RelayCommand SelectCategoryCommand { get; }
    public RelayCommand LoadMoreCommand { get; }
    public RelayCommand ToggleMediaExpandedCommand { get; }
    public RelayCommand SelectSettingsSectionCommand { get; }
    public RelayCommand SelectBackgroundStyleCommand { get; }
    public RelayCommand BackFromSettingsCommand { get; }
    public RelayCommand ClearCacheCommand { get; }

    public bool CanLoadMore
    {
        get => _canLoadMore;
        set
        {
            if (SetProperty(ref _canLoadMore, value))
                LoadMoreCommand.RaiseCanExecuteChanged();
        }
    }

    public bool IsLoadingMore
    {
        get => _isLoadingMore;
        set
        {
            if (SetProperty(ref _isLoadingMore, value))
                LoadMoreCommand.RaiseCanExecuteChanged();
        }
    }
    public RelayCommand DismissUpdateToastCommand { get; }
    public RelayCommand DisableUpdateToastCommand { get; }
    public RelayCommand RunDiagnosticsCommand { get; }
    public RelayCommand FullSafeRepairCommand { get; }
    public RelayCommand RepairSteamUiDllCommand { get; }
    public RelayCommand DisableSystemDllsCommand { get; }
    public RelayCommand RestoreSystemDllsCommand { get; }
    public RelayCommand OpenWindowsSecurityCommand { get; }
    public RelayCommand ForceCoreRepairCommand { get; }
    public RelayCommand ClearCompatFlagsCommand { get; }
    public RelayCommand RepairSteamServiceCommand { get; }
    public RelayCommand RepairUrlProtocolCommand { get; }
    public RelayCommand RepairDryRunCommand { get; }
    public RelayCommand RepairArtifactsCommand { get; }
    public RelayCommand ClearSteamCacheCommand { get; }
    public RelayCommand ClearDownloadCacheCommand { get; }
    public RelayCommand ClearWebShaderCacheCommand { get; }
    public RelayCommand CleanCrashConfigsCommand { get; }
    public RelayCommand FlushNetworkDnsCommand { get; }
    public RelayCommand AddFirewallRulesCommand { get; }
    public RelayCommand ForceStopSteamCommand { get; }
    public RelayCommand RestartSteamCommand { get; }
    public RelayCommand LaunchSteamSafeUiCommand { get; }
    public RelayCommand FlushSteamConfigCommand { get; }
    public RelayCommand OpenVcRedistCommand { get; }
    public RelayCommand AddDefenderExclusionCommand { get; }
    public RelayCommand RepairSteamToolsLoaderCommand { get; }
    public RelayCommand FixError54Command { get; }

    public bool HasRepairLogs => RepairLogs.Count > 0;

    public bool IsRepairBusy
    {
        get => _isRepairBusy;
        set
        {
            if (SetProperty(ref _isRepairBusy, value))
            {
                RunDiagnosticsCommand.RaiseCanExecuteChanged();
                FullSafeRepairCommand.RaiseCanExecuteChanged();
                RepairSteamUiDllCommand.RaiseCanExecuteChanged();
                DisableSystemDllsCommand.RaiseCanExecuteChanged();
                RestoreSystemDllsCommand.RaiseCanExecuteChanged();
                OpenWindowsSecurityCommand.RaiseCanExecuteChanged();
                ForceCoreRepairCommand.RaiseCanExecuteChanged();
                ClearCompatFlagsCommand.RaiseCanExecuteChanged();
                RepairSteamServiceCommand.RaiseCanExecuteChanged();
                RepairUrlProtocolCommand.RaiseCanExecuteChanged();
                RepairDryRunCommand.RaiseCanExecuteChanged();
                RepairArtifactsCommand.RaiseCanExecuteChanged();
                ClearSteamCacheCommand.RaiseCanExecuteChanged();
                ClearDownloadCacheCommand.RaiseCanExecuteChanged();
                ClearWebShaderCacheCommand.RaiseCanExecuteChanged();
                CleanCrashConfigsCommand.RaiseCanExecuteChanged();
                FlushNetworkDnsCommand.RaiseCanExecuteChanged();
                AddFirewallRulesCommand.RaiseCanExecuteChanged();
                ForceStopSteamCommand.RaiseCanExecuteChanged();
                RestartSteamCommand.RaiseCanExecuteChanged();
                LaunchSteamSafeUiCommand.RaiseCanExecuteChanged();
                FlushSteamConfigCommand.RaiseCanExecuteChanged();
                OpenVcRedistCommand.RaiseCanExecuteChanged();
                AddDefenderExclusionCommand.RaiseCanExecuteChanged();
                RepairSteamToolsLoaderCommand.RaiseCanExecuteChanged();
                FixError54Command.RaiseCanExecuteChanged();
            }
        }
    }

    public string RepairStatusMessage
    {
        get => _repairStatusMessage;
        set => SetProperty(ref _repairStatusMessage, value);
    }

    public string Error54AppIdInput
    {
        get => _error54AppIdInput;
        set => SetProperty(ref _error54AppIdInput, value);
    }

    public AppConfig ConfigModel => _config;
    public FeedbackService Feedback => _feedback;

    public string FeedbackEndpointUrl
    {
        get => _config.FeedbackEndpointUrl;
        set
        {
            if (_config.FeedbackEndpointUrl != value)
            {
                _config.FeedbackEndpointUrl = value;
                _configService.Save(_config);
                OnPropertyChanged();
            }
        }
    }

    public string SteamPathDisplay => _config.SteamPath;
    public string SteamToolsLoaderStatus => _config.InjectionMode == InjectionEngineMode.SteamToolsFallback
        ? (ConfigService.IsSteamToolsLoaderPresent(_config.SteamPath)
            ? "Fallback Mode: External SteamTools (config\\stplug-in + hid.dll detected)"
            : "Fallback Mode Active: SteamTools selected (hid.dll not detected in Steam root)")
        : "Primary Mode: Built-in STLoader Lua & Manifest Engine (no external extension required)";

    public bool UseSteamToolsFallback
    {
        get => _config.InjectionMode == InjectionEngineMode.SteamToolsFallback;
        set
        {
            var nextMode = value ? InjectionEngineMode.SteamToolsFallback : InjectionEngineMode.BuiltInPrimary;
            if (_config.InjectionMode != nextMode)
            {
                _config.InjectionMode = nextMode;
                _configService.Save(_config);
                OnPropertyChanged();
                OnPropertyChanged(nameof(SteamToolsLoaderStatus));
            }
        }
    }

    public string ConfigPathDisplay => _config.ConfigFilePath;
    public string LogPathDisplay => _logger.CurrentLogFilePath;
    public string WorkspaceRootDisplay => _configService.WritableDataDirectory;
    public string DownloadDirDisplay => _configService.ResolvePath(_config.DownloadDir);
    public string CacheDirDisplay => _configService.ResolvePath(_config.CacheDir);
    public string BackupDirDisplay => _configService.ResolvePath(_config.BackupDir);
    public string CrashLogDirDisplay => CrashLogService.GetCrashLogDirectory(_configService);
    public string AchievementsDirDisplay => _configService.ResolvePath("achievements");
    public string CloudSavesDirDisplay => _configService.ResolvePath("cloud-saves");
    public string ThemesDirDisplay => _configService.ResolvePath("themes");
    public string CurrentVersionDisplay => UpdateService.GetCurrentVersionString();

    public ThemePreference SelectedTheme
    {
        get => _config.Theme;
        set
        {
            if (_config.Theme != value)
            {
                _config.Theme = value;
                _configService.Save(_config);
                ThemeService.ApplyTheme(value);
                OnPropertyChanged();
            }
        }
    }

    public string SelectedBackgroundStyle
    {
        get => BackgroundThemeCatalog.NormalizeKey(_config.BackgroundStyle);
        set
        {
            var normalized = BackgroundThemeCatalog.NormalizeKey(value);
            if (!string.Equals(_config.BackgroundStyle, normalized, StringComparison.Ordinal))
            {
                _config.BackgroundStyle = normalized;
                _configService.Save(_config);
                foreach (var item in BackgroundThemes)
                    item.IsSelected = item.Key.Equals(normalized, StringComparison.Ordinal);

                OnPropertyChanged();
                OnPropertyChanged(nameof(ActiveBackgroundDisplay));
                OnPropertyChanged(nameof(IsBgWaves));
                OnPropertyChanged(nameof(IsBgAurora));
                OnPropertyChanged(nameof(IsBgMesh));
                OnPropertyChanged(nameof(IsBgStatic));
            }
        }
    }

    public bool IsWindowBlurredOrHidden
    {
        get => _isWindowBlurredOrHidden;
        set
        {
            if (SetProperty(ref _isWindowBlurredOrHidden, value))
            {
                OnPropertyChanged(nameof(IsBackgroundPaused));
                OnPropertyChanged(nameof(ArePreviewAnimationsPaused));
                OnPropertyChanged(nameof(ActiveBackgroundDisplay));
            }
        }
    }

    public bool IsBackgroundPaused => _isWindowBlurredOrHidden || !System.Windows.SystemParameters.ClientAreaAnimation;
    public bool ArePreviewAnimationsPaused => IsBackgroundPaused || ActiveTab != ViewTabMode.Settings || !IsSettingsAppearance;

    public string ActiveBackgroundDisplay
    {
        get
        {
            var current = BackgroundThemeCatalog.All.FirstOrDefault(t => t.Key == SelectedBackgroundStyle);
            var label = current?.DisplayName ?? SelectedBackgroundStyle;
            if (current is { IsAnimated: false })
                return label;
            if (!System.Windows.SystemParameters.ClientAreaAnimation)
                return $"{label} · Reduced motion";
            if (_isWindowBlurredOrHidden)
                return $"{label} · Paused";
            return label;
        }
    }

    public bool IsBgWaves => SelectedBackgroundStyle == "Waves";
    public bool IsBgAurora => SelectedBackgroundStyle == "Aurora";
    public bool IsBgMesh => SelectedBackgroundStyle == "Mesh";
    public bool IsBgStatic => SelectedBackgroundStyle == "Static";

    public string SelectedSettingsSection
    {
        get => SettingsSections.Contains(_config.LastSettingsSection, StringComparer.OrdinalIgnoreCase)
            ? _config.LastSettingsSection
            : "General";
        set
        {
            var normalized = SettingsSections.FirstOrDefault(s => s.Equals(value, StringComparison.OrdinalIgnoreCase)) ?? "General";
            if (!string.Equals(_config.LastSettingsSection, normalized, StringComparison.Ordinal))
            {
                _config.LastSettingsSection = normalized;
                _configService.Save(_config);
                NotifySettingsSectionsChanged();
            }
        }
    }

    public bool IsSettingsGeneral
    {
        get => SelectedSettingsSection == "General";
        set { if (value) SelectedSettingsSection = "General"; }
    }

    public bool IsSettingsAppearance
    {
        get => SelectedSettingsSection == "Appearance";
        set { if (value) SelectedSettingsSection = "Appearance"; }
    }

    public bool IsSettingsPaths
    {
        get => SelectedSettingsSection == "Paths";
        set { if (value) SelectedSettingsSection = "Paths"; }
    }

    public bool IsSettingsInjection
    {
        get => SelectedSettingsSection == "Injection";
        set { if (value) SelectedSettingsSection = "Injection"; }
    }

    public bool IsSettingsRepair
    {
        get => SelectedSettingsSection == "Repair";
        set { if (value) SelectedSettingsSection = "Repair"; }
    }

    public bool IsSettingsNetwork
    {
        get => SelectedSettingsSection == "Network";
        set { if (value) SelectedSettingsSection = "Network"; }
    }

    public bool IsSettingsAdvanced
    {
        get => SelectedSettingsSection == "Advanced";
        set { if (value) SelectedSettingsSection = "Advanced"; }
    }

    public bool IsSettingsAbout
    {
        get => SelectedSettingsSection == "About";
        set { if (value) SelectedSettingsSection = "About"; }
    }

    public int SearchDebounceMs
    {
        get => _config.SearchDebounceMs;
        set
        {
            var clamped = Math.Clamp(value, 400, 2500);
            if (_config.SearchDebounceMs != clamped)
            {
                _config.SearchDebounceMs = clamped;
                _configService.Save(_config);
                OnPropertyChanged();
            }
        }
    }

    public int RequestTimeoutSeconds
    {
        get => _config.RequestTimeoutSeconds;
        set
        {
            var clamped = Math.Clamp(value, 3, 60);
            if (_config.RequestTimeoutSeconds != clamped)
            {
                _config.RequestTimeoutSeconds = clamped;
                _configService.Save(_config);
                OnPropertyChanged();
            }
        }
    }

    private void NotifySettingsSectionsChanged()
    {
        OnPropertyChanged(nameof(SelectedSettingsSection));
        OnPropertyChanged(nameof(IsSettingsGeneral));
        OnPropertyChanged(nameof(IsSettingsAppearance));
        OnPropertyChanged(nameof(IsSettingsPaths));
        OnPropertyChanged(nameof(IsSettingsInjection));
        OnPropertyChanged(nameof(IsSettingsRepair));
        OnPropertyChanged(nameof(IsSettingsNetwork));
        OnPropertyChanged(nameof(IsSettingsAdvanced));
        OnPropertyChanged(nameof(IsSettingsAbout));
        OnPropertyChanged(nameof(ArePreviewAnimationsPaused));
    }

    public void ExitSettingsView()
    {
        if (!NavigateBack())
            ActiveTab = ViewTabMode.Search;
        else if (ActiveTab == ViewTabMode.Settings)
            ActiveTab = ViewTabMode.Search;
    }

    public bool ShowNsfwContent
    {
        get => _config.ShowNsfwContent;
        set
        {
            if (_config.ShowNsfwContent != value)
            {
                _config.ShowNsfwContent = value;
                _configService.Save(_config);
                OnPropertyChanged();
            }
        }
    }

    public bool AutoUpdateFromRepo
    {
        get => _config.AutoUpdateFromRepo;
        set
        {
            if (_config.AutoUpdateFromRepo != value)
            {
                _config.AutoUpdateFromRepo = value;
                _configService.Save(_config);
                OnPropertyChanged();
                if (value) _ = CheckForUpdatesAsync();
                else UpdateStatusMessage = $"Auto-update check is off (installed: v{CurrentVersionDisplay}).";
            }
        }
    }

    public bool ShowUpdateToastNotifications
    {
        get => _config.ShowUpdateToastNotifications;
        set
        {
            if (_config.ShowUpdateToastNotifications != value)
            {
                _config.ShowUpdateToastNotifications = value;
                _configService.Save(_config);
                OnPropertyChanged();
                if (!value) IsUpdateToastVisible = false;
                else if (HasAvailableUpdate && LastUpdateResult is not null)
                    TriggerUpdateToast("NEW UPDATE AVAILABLE", LastUpdateResult.Message, durationSeconds: 10.0, autoDismiss: true);
            }
        }
    }

    public bool IsUpdateToastVisible
    {
        get => _isUpdateToastVisible;
        set => SetProperty(ref _isUpdateToastVisible, value);
    }

    public string UpdateToastTitle
    {
        get => _updateToastTitle;
        set => SetProperty(ref _updateToastTitle, value);
    }

    public double UpdateToastRemainingFraction =>
        !_isUpdateToastAutoDismissEnabled
            ? 1.0
            : Math.Clamp(_updateToastRemainingSeconds / Math.Max(0.1, _updateToastTotalSeconds), 0.0, 1.0);

    public string UpdateToastCountdownText =>
        IsUpdatingApp ? "Updating..."
        : !_isUpdateToastAutoDismissEnabled ? string.Empty
        : _isUpdateToastHovered ? "Paused"
        : $"{Math.Ceiling(Math.Max(0.1, _updateToastRemainingSeconds)):0}s";

    public double UpdateDownloadPercent
    {
        get => _updateDownloadPercent;
        set
        {
            var clamped = Math.Clamp(value, 0, 100);
            if (SetProperty(ref _updateDownloadPercent, clamped) && clamped == 0)
            {
                _smoothUpdateDownloadPercent = 0;
                OnPropertyChanged(nameof(SmoothUpdateDownloadPercent));
            }
        }
    }

    public double SmoothInstallProgressPercent
    {
        get => _smoothInstallProgressPercent;
        private set => SetProperty(ref _smoothInstallProgressPercent, value);
    }

    public double SmoothUpdateDownloadPercent
    {
        get => _smoothUpdateDownloadPercent;
        private set => SetProperty(ref _smoothUpdateDownloadPercent, value);
    }

    public bool ShowToastUpdateButton => HasAvailableUpdate && !IsUpdatingApp;

    public bool IsUpdateToastHovered
    {
        get => _isUpdateToastHovered;
        set
        {
            if (SetProperty(ref _isUpdateToastHovered, value))
                OnPropertyChanged(nameof(UpdateToastCountdownText));
        }
    }

    public void TriggerUpdateToast(string title, string message, double durationSeconds = 9.0, bool autoDismiss = true)
    {
        UpdateToastTitle = title;
        UpdateStatusMessage = message;
        _updateToastTotalSeconds = Math.Max(0.5, durationSeconds);
        _updateToastRemainingSeconds = _updateToastTotalSeconds;
        _isUpdateToastAutoDismissEnabled = autoDismiss;
        _lastToastWholeSecond = (int)Math.Ceiling(_updateToastRemainingSeconds);
        OnPropertyChanged(nameof(UpdateToastRemainingFraction));
        OnPropertyChanged(nameof(UpdateToastCountdownText));
        IsUpdateToastVisible = true;
    }

    public void TickUpdateToast(double elapsedSeconds, bool notifyFraction = true)
    {
        if (!IsUpdateToastVisible || !_isUpdateToastAutoDismissEnabled || _isUpdateToastHovered || IsUpdatingApp)
            return;

        if (elapsedSeconds <= 0)
            return;

        _updateToastRemainingSeconds = Math.Max(0.0, _updateToastRemainingSeconds - elapsedSeconds);
        if (notifyFraction)
            OnPropertyChanged(nameof(UpdateToastRemainingFraction));

        var wholeSec = _updateToastRemainingSeconds <= 0 ? 0 : (int)Math.Ceiling(_updateToastRemainingSeconds);
        if (wholeSec != _lastToastWholeSecond)
        {
            _lastToastWholeSecond = wholeSec;
            OnPropertyChanged(nameof(UpdateToastCountdownText));
        }

        if (_updateToastRemainingSeconds <= 0.0)
            IsUpdateToastVisible = false;
    }

    /// <summary>
    /// Exponentially smooths install and update progress bars per render frame so discrete steps glide visually.
    /// </summary>
    public bool StepSmoothProgress(double elapsedSeconds)
    {
        var factor = 1.0 - Math.Exp(-14.0 * Math.Clamp(elapsedSeconds, 0.001, 0.1));
        var active = false;

        var installTarget = (double)InstallProgressPercent;
        if (Math.Abs(installTarget - _smoothInstallProgressPercent) >= 0.05)
        {
            var nextInstall = _smoothInstallProgressPercent + (installTarget - _smoothInstallProgressPercent) * factor;
            SmoothInstallProgressPercent = Math.Abs(installTarget - nextInstall) < 0.05 ? installTarget : nextInstall;
            active = true;
        }
        else if (_smoothInstallProgressPercent != installTarget)
        {
            SmoothInstallProgressPercent = installTarget;
        }

        var updateTarget = UpdateDownloadPercent;
        if (Math.Abs(updateTarget - _smoothUpdateDownloadPercent) >= 0.05)
        {
            var nextUpdate = _smoothUpdateDownloadPercent + (updateTarget - _smoothUpdateDownloadPercent) * factor;
            SmoothUpdateDownloadPercent = Math.Abs(updateTarget - nextUpdate) < 0.05 ? updateTarget : nextUpdate;
            active = true;
        }
        else if (_smoothUpdateDownloadPercent != updateTarget)
        {
            SmoothUpdateDownloadPercent = updateTarget;
        }

        return active || IsInstalling || IsUpdatingApp;
    }

    public string UpdateRepo
    {
        get => _config.UpdateRepo;
        set
        {
            if (_config.UpdateRepo != value)
            {
                _config.UpdateRepo = value;
                _configService.Save(_config);
                OnPropertyChanged();
            }
        }
    }

    public bool IsCheckingUpdates
    {
        get => _isCheckingUpdates;
        set
        {
            if (SetProperty(ref _isCheckingUpdates, value))
            {
                CheckUpdatesCommand.RaiseCanExecuteChanged();
                UpdateAppCommand.RaiseCanExecuteChanged();
                CancelUpdateCommand.RaiseCanExecuteChanged();
                SyncConfigFilesCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public bool IsUpdatingApp
    {
        get => _isUpdatingApp;
        set
        {
            if (SetProperty(ref _isUpdatingApp, value))
            {
                CheckUpdatesCommand.RaiseCanExecuteChanged();
                UpdateAppCommand.RaiseCanExecuteChanged();
                CancelUpdateCommand.RaiseCanExecuteChanged();
                SyncConfigFilesCommand.RaiseCanExecuteChanged();
                OnPropertyChanged(nameof(ShowToastUpdateButton));
                OnPropertyChanged(nameof(UpdateToastCountdownText));
            }
        }
    }

    public string DeploymentModeDisplay => UpdateService.IsSingleFileBundle()
        ? "Standalone single-file .exe (silent in-app binary update + live file/config sync)"
        : "Unpacked multi-file bundle (file-only patch updates — no .exe download needed)";

    public string UpdateStatusMessage
    {
        get => _updateStatusMessage;
        set => SetProperty(ref _updateStatusMessage, value);
    }

    public UpdateCheckResult? LastUpdateResult
    {
        get => _lastUpdateResult;
        set
        {
            if (SetProperty(ref _lastUpdateResult, value))
            {
                OnPropertyChanged(nameof(HasAvailableUpdate));
                OnPropertyChanged(nameof(ShowToastUpdateButton));
            }
        }
    }

    public bool HasAvailableUpdate => LastUpdateResult?.UpdateAvailable == true;

    public bool AutoBackupSavesToCloud
    {
        get => _config.CloudBackup.AutoBackupSavesToCloud;
        set
        {
            if (_config.CloudBackup.AutoBackupSavesToCloud != value)
            {
                _config.CloudBackup.AutoBackupSavesToCloud = value;
                _configService.Save(_config);
                OnPropertyChanged();
                OnPropertyChanged(nameof(NeedsCloudProviderSetup));
                if (value && string.IsNullOrWhiteSpace(EffectiveCloudRootDisplayOnly()))
                {
                    CloudStatusMessage = "Select a cloud provider / sync folder below to enable automatic save & achievement backups.";
                }
            }
        }
    }

    public string SelectedCloudProvider
    {
        get => _config.CloudBackup.Provider;
        set
        {
            if (_config.CloudBackup.Provider != value)
            {
                _config.CloudBackup.Provider = value;
                _configService.Save(_config);
                OnPropertyChanged();
                OnPropertyChanged(nameof(EffectiveCloudRootDisplay));
                OnPropertyChanged(nameof(NeedsCloudProviderSetup));
            }
        }
    }

    public bool NeedsCloudProviderSetup =>
        AutoBackupSavesToCloud && string.IsNullOrWhiteSpace(EffectiveCloudRootDisplayOnly()) &&
        string.IsNullOrWhiteSpace(CloudRcloneRemote);

    private string? EffectiveCloudRootDisplayOnly() => _cloudSync.ResolveEffectiveBackupRoot();

    public SortMode SelectedSort
    {
        get => _selectedSort;
        set
        {
            if (SetProperty(ref _selectedSort, value))
            {
                OnPropertyChanged(nameof(IsRandomSort));
                _ = ApplySortOrRefreshAsync();
            }
        }
    }

    public bool IsRandomSort => SelectedSort == SortMode.Random;

    public ViewTabMode ActiveTab
    {
        get => _activeTab;
        set
        {
            if (_activeTab == value)
                return;

            var prev = CaptureNavigationSnapshot();
            if (SetProperty(ref _activeTab, value))
            {
                if (!_isRestoringNavigation)
                    PushBackNavigation(prev);

                if (value != ViewTabMode.Categories)
                    OffloadCategoryPreviews();

                OnPropertyChanged(nameof(IsSearchTab));
                OnPropertyChanged(nameof(IsCategoriesTab));
                OnPropertyChanged(nameof(IsHistoryTab));
                OnPropertyChanged(nameof(IsLoadedTab));
                OnPropertyChanged(nameof(IsSettingsTab));
                OnPropertyChanged(nameof(ShowGlobalChrome));
                OnPropertyChanged(nameof(ShowCloudSyncBar));
                OnPropertyChanged(nameof(ShowResultsGrid));
                OnPropertyChanged(nameof(ArePreviewAnimationsPaused));
                LoadActiveTabView();
            }
        }
    }

    public bool CanNavigateBack => _navBackStack.Count > 0;
    public bool CanNavigateForward => _navForwardStack.Count > 0;

    private NavigationSnapshot CaptureNavigationSnapshot() =>
        new(_activeTab, _activeCategory, ConfirmGame?.Model);

    private void PushBackNavigation(NavigationSnapshot snapshot)
    {
        if (_navBackStack.Count > 0 && Equals(_navBackStack[^1], snapshot))
            return;

        _navBackStack.Add(snapshot);
        if (_navBackStack.Count > 40)
            _navBackStack.RemoveAt(0);
        _navForwardStack.Clear();
    }

    public bool NavigateBack()
    {
        if (_navBackStack.Count == 0 || IsInstalling)
            return false;

        var target = _navBackStack[^1];
        _navBackStack.RemoveAt(_navBackStack.Count - 1);
        _navForwardStack.Add(CaptureNavigationSnapshot());
        RestoreNavigationSnapshot(target);
        return true;
    }

    public bool NavigateForward()
    {
        if (_navForwardStack.Count == 0 || IsInstalling)
            return false;

        var target = _navForwardStack[^1];
        _navForwardStack.RemoveAt(_navForwardStack.Count - 1);
        _navBackStack.Add(CaptureNavigationSnapshot());
        RestoreNavigationSnapshot(target);
        return true;
    }

    private void RestoreNavigationSnapshot(NavigationSnapshot snap)
    {
        _isRestoringNavigation = true;
        try
        {
            if (_activeTab != snap.Tab)
            {
                _activeTab = snap.Tab;
                if (snap.Tab != ViewTabMode.Categories)
                    OffloadCategoryPreviews();

                OnPropertyChanged(nameof(ActiveTab));
                OnPropertyChanged(nameof(IsSearchTab));
                OnPropertyChanged(nameof(IsCategoriesTab));
                OnPropertyChanged(nameof(IsHistoryTab));
                OnPropertyChanged(nameof(IsLoadedTab));
                OnPropertyChanged(nameof(IsSettingsTab));
                OnPropertyChanged(nameof(ShowGlobalChrome));
                OnPropertyChanged(nameof(ShowCloudSyncBar));
                OnPropertyChanged(nameof(ShowResultsGrid));
                OnPropertyChanged(nameof(ArePreviewAnimationsPaused));
                LoadActiveTabView();
            }

            if (snap.ConfirmGameModel is not null)
            {
                var existing = Results.FirstOrDefault(r => r.AppId == snap.ConfirmGameModel.AppId)
                    ?? new GameItemViewModel(snap.ConfirmGameModel, OnPerAppCloudRuleChanged);
                OpenConfirmFor(existing);
            }
            else if (ConfirmGame is not null)
            {
                CloseConfirmPanel();
            }
        }
        finally
        {
            _isRestoringNavigation = false;
        }
    }

    private void OffloadCategoryPreviews()
    {
        foreach (var cat in Categories)
            cat.PreviewImage = null;
    }

    public bool ShowGlobalChrome => ActiveTab != ViewTabMode.Settings;
    public bool ShowCloudSyncBar => IsCloudPanelOpen && ShowGlobalChrome;
    public bool ShowResultsGrid => ActiveTab is ViewTabMode.Search or ViewTabMode.History or ViewTabMode.Loaded;

    public bool IsSearchTab
    {
        get => ActiveTab == ViewTabMode.Search;
        set { if (value) ActiveTab = ViewTabMode.Search; }
    }

    public bool IsCategoriesTab
    {
        get => ActiveTab == ViewTabMode.Categories;
        set { if (value) ActiveTab = ViewTabMode.Categories; }
    }

    public bool IsHistoryTab
    {
        get => ActiveTab == ViewTabMode.History;
        set { if (value) ActiveTab = ViewTabMode.History; }
    }

    public bool IsLoadedTab
    {
        get => ActiveTab == ViewTabMode.Loaded;
        set { if (value) ActiveTab = ViewTabMode.Loaded; }
    }

    public bool IsSettingsTab
    {
        get => ActiveTab == ViewTabMode.Settings;
        set { if (value) ActiveTab = ViewTabMode.Settings; }
    }

    public string SearchQuery
    {
        get => _searchQuery;
        set
        {
            if (SetProperty(ref _searchQuery, value))
            {
                if (ActiveTab != ViewTabMode.Search && !string.IsNullOrWhiteSpace(value))
                {
                    _activeTab = ViewTabMode.Search;
                    OnPropertyChanged(nameof(ActiveTab));
                    OnPropertyChanged(nameof(IsSearchTab));
                    OnPropertyChanged(nameof(IsCategoriesTab));
                    OnPropertyChanged(nameof(IsHistoryTab));
                    OnPropertyChanged(nameof(IsLoadedTab));
                    OnPropertyChanged(nameof(IsSettingsTab));
                    OnPropertyChanged(nameof(ShowResultsGrid));
                }
                ScheduleDebouncedSearch(value);
            }
        }
    }

    public string StatusMessage
    {
        get => _statusMessage;
        set => SetProperty(ref _statusMessage, value);
    }

    public string LoadingMessage
    {
        get => _loadingMessage;
        set => SetProperty(ref _loadingMessage, value);
    }

    public bool IsNetworkOffline
    {
        get => _isNetworkOffline;
        set => SetProperty(ref _isNetworkOffline, value);
    }

    public bool IsSearching
    {
        get => _isSearching;
        set
        {
            if (SetProperty(ref _isSearching, value))
            {
                OnPropertyChanged(nameof(ShowEmptyMessage));
                LoadMoreCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public bool HasResults => Results.Count > 0;
    public bool ShowEmptyMessage => !HasResults && !IsSearching;

    public int SelectedIndex
    {
        get => _selectedIndex;
        set
        {
            if (SetProperty(ref _selectedIndex, value))
            {
                SelectedGame = value >= 0 && value < Results.Count ? Results[value] : null;
            }
        }
    }

    public GameItemViewModel? SelectedGame
    {
        get => _selectedGame;
        set
        {
            if (SetProperty(ref _selectedGame, value))
            {
                OnPropertyChanged(nameof(CloudTargetAppId));
                OnPropertyChanged(nameof(CloudTargetLabel));
                BackupCloudCommand.RaiseCanExecuteChanged();
                RestoreCloudCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public GameItemViewModel? ConfirmGame
    {
        get => _confirmGame;
        set
        {
            if (SetProperty(ref _confirmGame, value))
            {
                OnPropertyChanged(nameof(IsConfirmOpen));
                OnPropertyChanged(nameof(ConfirmLuaTargetPath));
                OnPropertyChanged(nameof(ConfirmManifestTargetDir));
                OnPropertyChanged(nameof(CanInstall));
                OnPropertyChanged(nameof(CanUnload));
                OnPropertyChanged(nameof(CloudTargetAppId));
                OnPropertyChanged(nameof(CloudTargetLabel));
                AddToSteamCommand.RaiseCanExecuteChanged();
                UnloadFromSteamCommand.RaiseCanExecuteChanged();
                BackupCloudCommand.RaiseCanExecuteChanged();
                RestoreCloudCommand.RaiseCanExecuteChanged();
                PrevMediaCommand.RaiseCanExecuteChanged();
                NextMediaCommand.RaiseCanExecuteChanged();
                ToggleMediaExpandedCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public bool IsConfirmOpen => ConfirmGame is not null;

    public string ConfirmLuaTargetPath => ConfirmGame is null
        ? string.Empty
        : Path.Combine(ConfigService.GetStPluginDir(_config.SteamPath), $"{ConfirmGame.AppId}.lua");

    public string ConfirmManifestTargetDir =>
        ConfigService.GetDepotCacheDir(_config.SteamPath);

    public bool IsInstalling
    {
        get => _isInstalling;
        set
        {
            if (SetProperty(ref _isInstalling, value))
            {
                OnPropertyChanged(nameof(CanInstall));
                OnPropertyChanged(nameof(CanUnload));
                AddToSteamCommand.RaiseCanExecuteChanged();
                UnloadFromSteamCommand.RaiseCanExecuteChanged();
                CloseConfirmCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public bool CanInstall => ConfirmGame is not null && !IsInstalling;
    public bool CanUnload => ConfirmGame is not null && ConfirmGame.IsInstalledInSteam && !IsInstalling;

    public int InstallProgressPercent
    {
        get => _installProgressPercent;
        set
        {
            if (SetProperty(ref _installProgressPercent, value) && value == 0)
            {
                _smoothInstallProgressPercent = 0;
                OnPropertyChanged(nameof(SmoothInstallProgressPercent));
            }
        }
    }

    public InstallResult? InstallResult
    {
        get => _installResult;
        set
        {
            if (SetProperty(ref _installResult, value))
            {
                OnPropertyChanged(nameof(HasInstallResult));
                OnPropertyChanged(nameof(InstallSucceeded));
                OnPropertyChanged(nameof(InstallFailed));
                OnPropertyChanged(nameof(InstallBackupSummary));
                OnPropertyChanged(nameof(FilesSectionHeader));
            }
        }
    }

    public bool HasInstallResult => InstallResult is not null;
    public bool InstallSucceeded => InstallResult?.Succeeded == true;
    public bool InstallFailed => InstallResult is not null && !InstallResult.Succeeded;
    public bool HasProcessingLogs => ProcessingLogs.Count > 0;

    public string FilesSectionHeader => InstallResult?.SourceUsed == "Unload"
        ? "Files Unloaded:"
        : "Files Written:";

    public string InstallBackupSummary => InstallResult is null
        ? string.Empty
        : InstallResult.BackedUpFiles.Count > 0
            ? $"{InstallResult.BackupDirectory} ({InstallResult.BackedUpFiles.Count} file(s))"
            : "None (no existing files overwritten)";

    public bool IsTrailerPlaying
    {
        get => _isTrailerPlaying;
        set => SetProperty(ref _isTrailerPlaying, value);
    }

    public bool IsTrailerMuted
    {
        get => _isTrailerMuted;
        set => SetProperty(ref _isTrailerMuted, value);
    }

    public string? TrailerError
    {
        get => _trailerError;
        set => SetProperty(ref _trailerError, value);
    }

    public bool IsMediaExpanded
    {
        get => _isMediaExpanded;
        set => SetProperty(ref _isMediaExpanded, value);
    }

    public bool IsCloudPanelOpen
    {
        get => _isCloudPanelOpen;
        set
        {
            if (SetProperty(ref _isCloudPanelOpen, value))
            {
                OnPropertyChanged(nameof(ShowCloudSyncBar));
                if (value)
                    RefreshDetectedCloudProviders();
            }
        }
    }

    public string CloudSyncFolder
    {
        get => _config.CloudBackup.SyncFolder;
        set
        {
            if (_config.CloudBackup.SyncFolder != value)
            {
                _config.CloudBackup.SyncFolder = value;
                _configService.Save(_config);
                OnPropertyChanged();
                OnPropertyChanged(nameof(EffectiveCloudRootDisplay));
                OnPropertyChanged(nameof(NeedsCloudProviderSetup));
            }
        }
    }

    public string CloudRcloneRemote
    {
        get => _config.CloudBackup.RcloneRemote;
        set
        {
            if (_config.CloudBackup.RcloneRemote != value)
            {
                _config.CloudBackup.RcloneRemote = value;
                _configService.Save(_config);
                OnPropertyChanged();
                OnPropertyChanged(nameof(NeedsCloudProviderSetup));
            }
        }
    }

    public bool CloudIncludeSaves
    {
        get => _config.CloudBackup.IncludeSaves;
        set
        {
            if (_config.CloudBackup.IncludeSaves != value)
            {
                _config.CloudBackup.IncludeSaves = value;
                _configService.Save(_config);
                OnPropertyChanged();
            }
        }
    }

    public bool CloudIncludeAchievements
    {
        get => _config.CloudBackup.IncludeAchievements;
        set
        {
            if (_config.CloudBackup.IncludeAchievements != value)
            {
                _config.CloudBackup.IncludeAchievements = value;
                _configService.Save(_config);
                OnPropertyChanged();
            }
        }
    }

    public bool CloudIncludeLuaScript
    {
        get => _config.CloudBackup.IncludeLuaScript;
        set
        {
            if (_config.CloudBackup.IncludeLuaScript != value)
            {
                _config.CloudBackup.IncludeLuaScript = value;
                _configService.Save(_config);
                OnPropertyChanged();
            }
        }
    }

    public string EffectiveCloudRootDisplay =>
        _cloudSync.ResolveEffectiveBackupRoot() ?? "Not configured (choose OneDrive / Google Drive / folder or rclone)";

    public int CloudTargetAppId => ConfirmGame?.AppId ?? SelectedGame?.AppId ?? 0;
    public string CloudTargetLabel => ConfirmGame is not null
        ? $"{ConfirmGame.Title} (AppID {ConfirmGame.AppId})"
        : SelectedGame is not null
            ? $"{SelectedGame.Title} (AppID {SelectedGame.AppId})"
            : "Select any game in the grid first";

    public bool IsCloudBusy
    {
        get => _isCloudBusy;
        set
        {
            if (SetProperty(ref _isCloudBusy, value))
            {
                BackupCloudCommand.RaiseCanExecuteChanged();
                RestoreCloudCommand.RaiseCanExecuteChanged();
                BackupAllLoadedCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public string CloudStatusMessage
    {
        get => _cloudStatusMessage;
        set => SetProperty(ref _cloudStatusMessage, value);
    }

    public CloudSyncReport? LastCloudReport
    {
        get => _lastCloudReport;
        set => SetProperty(ref _lastCloudReport, value);
    }

    public void SetSteamPath(string newPath)
    {
        if (string.IsNullOrWhiteSpace(newPath) || !Directory.Exists(newPath))
            return;

        _config.SteamPath = ConfigService.NormalizePath(newPath);
        _configService.Save(_config);
        _logger.Info("CONFIG", $"SteamPath updated to {_config.SteamPath}");

        OnPropertyChanged(nameof(SteamPathDisplay));
        OnPropertyChanged(nameof(SteamToolsLoaderStatus));
        OnPropertyChanged(nameof(ConfirmLuaTargetPath));
        OnPropertyChanged(nameof(ConfirmManifestTargetDir));

        foreach (var item in Results)
            item.IsInstalledInSteam = ConfigService.IsAppInstalledInSteam(_config.SteamPath, item.AppId);
    }

    public void SelectDetectedCloudFolder(string folder)
    {
        CloudSyncFolder = folder;
        CloudStatusMessage = $"Cloud folder set to {folder}";
    }

    public void EnableNsfwAndResearch()
    {
        ShowNsfwContent = true;
        if (_pendingNsfwCategory is { } pendingCat)
        {
            _pendingNsfwCategory = null;
            _ = ExecuteCategorySearchAsync(new CategoryItemViewModel(pendingCat));
            return;
        }
        if (!string.IsNullOrWhiteSpace(SearchQuery))
        {
            TriggerImmediateSearch();
        }
    }

    public string? GetOpenableCloudFolder()
    {
        var effective = EffectiveCloudRootDisplayOnly();
        if (string.IsNullOrWhiteSpace(effective))
            return null;

        try
        {
            Directory.CreateDirectory(effective);
            return effective;
        }
        catch
        {
            return null;
        }
    }

    public void TriggerImmediateSearch()
    {
        _searchCts?.Cancel();
        _searchCts?.Dispose();
        var cts = new CancellationTokenSource();
        _searchCts = cts;
        _ = RunSearchPipelineAsync(SearchQuery, delayBeforeSearchMs: 0, cts.Token);
    }

    public void OpenConfirmFor(GameItemViewModel? item)
    {
        if (item is null || IsInstalling) return;

        if (!_isRestoringNavigation && ConfirmGame?.AppId != item.AppId)
            PushBackNavigation(CaptureNavigationSnapshot());

        IsTrailerPlaying = false;
        IsMediaExpanded = false;
        TrailerError = null;
        ConfirmGame = item;
        InstallResult = null;
        InstallProgressPercent = 0;
        ProcessingLogs.Clear();
        OnPropertyChanged(nameof(HasProcessingLogs));
        InitializeSteps(isUnload: false);

        _history.Record(item.Model, item.IsInstalledInSteam ? "Viewed (Loaded)" : "Viewed");

        if (!item.HasLua.HasValue || !item.HasManifest.HasValue)
        {
            _ = ProbeSingleAsync(item, CancellationToken.None);
        }

        _ = LoadConfirmMetadataAsync(item);
    }

    public void CloseConfirmPanel()
    {
        if (IsInstalling) return;
        if (!_isRestoringNavigation && ConfirmGame is not null)
            PushBackNavigation(CaptureNavigationSnapshot());

        IsTrailerPlaying = false;
        IsMediaExpanded = false;
        TrailerError = null;
        _confirmMetaCts?.Cancel();
        ConfirmGame = null;
        InstallResult = null;
        InstallProgressPercent = 0;
        ProcessingLogs.Clear();
        OnPropertyChanged(nameof(HasProcessingLogs));
        InitializeSteps(isUnload: false);
    }

    public void StepMedia(int delta)
    {
        if (ConfirmGame is null || ConfirmGame.MediaItems.Count == 0) return;
        IsTrailerPlaying = false;
        TrailerError = null;
        var count = ConfirmGame.MediaItems.Count;
        var next = (ConfirmGame.SelectedMediaIndex + delta + count) % count;
        ConfirmGame.SelectedMediaIndex = next;
    }

    private void OnPerAppCloudRuleChanged(GameItemViewModel item)
    {
        _config.CloudBackup.PerAppRules[item.AppId] = new LoadedAppCloudRule
        {
            SyncSaves = item.CloudSyncSaves,
            SyncAchievements = item.CloudSyncAchievements,
            SyncFiles = item.CloudSyncFiles
        };
        _configService.Save(_config);
    }

    private void RefreshDetectedCloudProviders()
    {
        DetectedCloudFolders.Clear();
        foreach (var (_, path) in CloudSaveService.DetectLocalCloudFolders())
        {
            DetectedCloudFolders.Add(path);
        }
        OnPropertyChanged(nameof(EffectiveCloudRootDisplay));
        OnPropertyChanged(nameof(NeedsCloudProviderSetup));
    }

    private void InitializeSteps(bool isUnload)
    {
        InstallSteps.Clear();
        string[] names = isUnload
            ? [
                "Locate SteamTools files",
                "Back up before unloading",
                "Unload from Steam directories"
              ]
            : [
                "Resolve Steam directories",
                "Download .lua and .manifest files",
                "Validate downloaded payloads",
                "Back up existing Steam files",
                "Write files & register in Steam"
              ];

        for (var i = 0; i < names.Length; i++)
        {
            InstallSteps.Add(new InstallStepViewModel
            {
                StepIndex = i,
                Name = names[i],
                Status = StepStatus.Pending
            });
        }
    }

    private void LoadInitialCachedView()
    {
        _activeCategory = null;
        CanLoadMore = false;
        var cached = _search.SearchLocalFirst(string.Empty, SelectedSort);
        ApplyResults(cached);
        StatusMessage = cached.Count > 0
            ? $"Showing {cached.Count} cached games. Type to search."
            : "Type a game name or Steam AppID to search.";
    }

    private void LoadActiveTabView()
    {
        switch (ActiveTab)
        {
            case ViewTabMode.Categories:
                StatusMessage = "Select a category to browse matching Steam titles.";
                _ = LoadCategoryPreviewsAsync();
                break;

            case ViewTabMode.History:
            {
                var entries = _history.GetHistory();
                var models = entries.Select(e =>
                {
                    var cat = _cache.TryFindInCatalog(e.AppId);
                    return new GameResult
                    {
                        AppId = e.AppId,
                        Title = e.Title,
                        NormalizedTitle = TitleNormalizer.NormalizeTitle(e.Title),
                        PosterUrl = _config.SourceUrls.PosterPrimary.Replace("{appId}", e.AppId.ToString()),
                        FallbackPosterUrl = _config.SourceUrls.PosterFallback.Replace("{appId}", e.AppId.ToString()),
                        HeaderImageUrl = cat?.HeaderImageUrl,
                        StoreTinyImageUrl = cat?.StoreTinyImageUrl,
                        HasLua = e.HasLua ?? cat?.HasLua,
                        HasManifest = e.HasManifest ?? cat?.HasManifest,
                        IsInstalledInSteam = ConfigService.IsAppInstalledInSteam(_config.SteamPath, e.AppId),
                        IsNsfw = cat?.IsNsfw ?? false,
                        Sources = ["History", e.LastAction],
                        CachedAtUtc = e.VisitedAtUtc
                    };
                }).ToList();

                ApplyResults(models, historyActions: entries.ToDictionary(x => x.AppId, x => x.LastAction));
                StatusMessage = models.Count > 0
                    ? $"History: {models.Count} recently visited game(s)"
                    : "No recently visited games in history yet.";
                break;
            }
            case ViewTabMode.Loaded:
            {
                var loaded = _search.GetLoadedSteamApps();
                ApplyResults(loaded);
                StatusMessage = loaded.Count > 0
                    ? $"Loaded in SteamTools: {loaded.Count} game(s)"
                    : "No .lua scripts currently loaded in config\\stplug-in.";
                break;
            }
            case ViewTabMode.Settings:
                RefreshDetectedCloudProviders();
                RunSteamDiagnostics();
                StatusMessage = "Settings";
                break;
            default:
                if (string.IsNullOrWhiteSpace(SearchQuery))
                    LoadInitialCachedView();
                break;
        }
    }

    private async Task LoadCategoryPreviewsAsync()
    {
        var tasks = Categories.Where(c => !c.IsNsfwCategory && c.PreviewImage is null && c.Model.PreviewAppId > 0).Select(async cat =>
        {
            var dummy = new GameResult
            {
                AppId = cat.Model.PreviewAppId,
                Title = cat.Name,
                PosterUrl = cat.Model.PreviewImageUrl,
                HeaderImageUrl = cat.Model.PreviewImageUrl
            };
            var bmp = await _posters.GetPosterAsync(dummy, decodePixelWidth: 280);
            if (bmp is not null && ActiveTab == ViewTabMode.Categories)
            {
                await Application.Current.Dispatcher.InvokeAsync(() =>
                {
                    if (ActiveTab == ViewTabMode.Categories)
                        cat.PreviewImage = bmp;
                });
            }
        });

        await Task.WhenAll(tasks);
    }

    private async Task ExecuteCategorySearchAsync(CategoryItemViewModel category)
    {
        if (category.IsNsfwCategory && !_config.ShowNsfwContent)
        {
            _pendingNsfwCategory = category.Model;
            NsfwPromptRequested?.Invoke(0, category.Name);
            return;
        }

        _pendingNsfwCategory = null;
        _activeCategory = category.Model;
        _categoryOffset = 0;

        _activeTab = ViewTabMode.Search;
        OnPropertyChanged(nameof(ActiveTab));
        OnPropertyChanged(nameof(IsSearchTab));
        OnPropertyChanged(nameof(IsCategoriesTab));
        OnPropertyChanged(nameof(IsHistoryTab));
        OnPropertyChanged(nameof(IsLoadedTab));
        OnPropertyChanged(nameof(IsSettingsTab));
        OnPropertyChanged(nameof(ShowResultsGrid));

        _searchCts?.Cancel();
        _searchCts?.Dispose();
        var cts = new CancellationTokenSource();
        _searchCts = cts;

        LoadingMessage = $"Looking for matching {category.Name} games...";
        CanLoadMore = false;
        IsSearching = true;

        try
        {
            var outcome = await Task.Run(() => _search.SearchByCategoryAsync(category.Model, SelectedSort, 0, 24, cts.Token), cts.Token);
            if (cts.IsCancellationRequested) return;

            ApplyResults(outcome.Results);
            CanLoadMore = outcome.HasMore;
            IsNetworkOffline = outcome.NetworkOffline;
            StatusMessage = outcome.StatusMessage;
        }
        catch (OperationCanceledException)
        {
            // Cancelled.
        }
        finally
        {
            if (!cts.IsCancellationRequested)
                IsSearching = false;
        }
    }

    private async Task ExecuteLoadMoreAsync()
    {
        if (IsLoadingMore || IsSearching)
            return;

        var category = _activeCategory;
        if (category is null)
            return;

        IsLoadingMore = true;
        var nextOffset = _categoryOffset + 24;
        StatusMessage = $"Loading more {category.Name} games...";

        try
        {
            var ct = _searchCts?.Token ?? CancellationToken.None;
            var outcome = await Task.Run(() => _search.SearchByCategoryAsync(category, SelectedSort, nextOffset, 24, ct), ct);
            if (ct.IsCancellationRequested) return;

            var existingIds = Results.Select(r => r.AppId).ToHashSet();
            var addedItems = new List<GameItemViewModel>();
            foreach (var model in outcome.Results)
            {
                if (!existingIds.Add(model.AppId))
                    continue;

                var vm = new GameItemViewModel(model, OnPerAppCloudRuleChanged);
                if (_config.CloudBackup.PerAppRules.TryGetValue(model.AppId, out var rule))
                    vm.SetCloudRulesSilent(rule.SyncSaves, rule.SyncAchievements, rule.SyncFiles);

                Results.Add(vm);
                addedItems.Add(vm);
            }

            _categoryOffset = nextOffset;
            CanLoadMore = outcome.HasMore && addedItems.Count > 0;
            StatusMessage = $"Category: {category.Name} ({Results.Count} games loaded)";

            if (addedItems.Count > 0)
            {
                var enrichCt = _enrichCts?.Token ?? CancellationToken.None;
                _ = EnrichVisibleItemsAsync(addedItems, enrichCt);
            }
        }
        catch (OperationCanceledException)
        {
            // Ignore.
        }
        finally
        {
            IsLoadingMore = false;
        }
    }

    private void ClearHistory()
    {
        _history.Clear();
        if (ActiveTab == ViewTabMode.History)
            LoadActiveTabView();
        StatusMessage = "Cleared recent game history.";
    }

    private void ReshuffleCurrent()
    {
        if (ActiveTab == ViewTabMode.Search && string.IsNullOrWhiteSpace(TitleNormalizer.CleanSearchQuery(SearchQuery)))
        {
            _ = ApplySortOrRefreshAsync();
            return;
        }

        if (Results.Count <= 1) return;
        var sorted = _search.SortResults(Results.Select(r => r.Model), SortMode.Random);
        ApplyResults(sorted);
        StatusMessage = $"Shuffled {sorted.Count} results.";
    }

    private async Task ApplySortOrRefreshAsync()
    {
        if (ActiveTab == ViewTabMode.History || ActiveTab == ViewTabMode.Loaded)
        {
            CanLoadMore = false;
            var sortedLocal = _search.SortResults(Results.Select(r => r.Model), SelectedSort);
            ApplyResults(sortedLocal);
            return;
        }

        if (ActiveTab is ViewTabMode.Settings or ViewTabMode.Categories)
            return;

        if (_activeCategory is { } activeCat && string.IsNullOrWhiteSpace(TitleNormalizer.CleanSearchQuery(SearchQuery)))
        {
            await ExecuteCategorySearchAsync(new CategoryItemViewModel(activeCat));
            return;
        }

        if (string.IsNullOrWhiteSpace(TitleNormalizer.CleanSearchQuery(SearchQuery)))
        {
            _activeCategory = null;
            CanLoadMore = false;
            LoadingMessage = SelectedSort == SortMode.Random
                ? "Finding random Steam games..."
                : "Looking for matching games...";
            IsSearching = true;
            try
            {
                var outcome = await Task.Run(() => _search.BrowseBySortAsync(SelectedSort));
                ApplyResults(outcome.Results);
                IsNetworkOffline = outcome.NetworkOffline;
                StatusMessage = outcome.StatusMessage;
            }
            finally
            {
                IsSearching = false;
            }
            return;
        }

        if (SelectedSort is SortMode.Top or SortMode.Newest)
        {
            await EnrichSortMetadataForCurrentAsync();
        }

        var sorted = _search.SortResults(Results.Select(r => r.Model), SelectedSort);
        ApplyResults(sorted);
    }

    private async Task EnrichSortMetadataForCurrentAsync()
    {
        var topItems = Results.Take(14).ToList();
        var tasks = topItems.Select(async item =>
        {
            var meta = await _metadata.GetMetadataAsync(item.AppId);
            if (meta is null) return;
            ApplyMetadataToModel(item.Model, meta);
        });

        await Task.WhenAll(tasks);
    }

    private async Task LoadConfirmMetadataAsync(GameItemViewModel item)
    {
        _confirmMetaCts?.Cancel();
        _confirmMetaCts?.Dispose();
        var cts = new CancellationTokenSource();
        _confirmMetaCts = cts;

        try
        {
            var meta = await Task.Run(() => _metadata.GetMetadataAsync(item.AppId, cts.Token), cts.Token);
            if (meta is null || cts.IsCancellationRequested) return;

            ApplyMetadataToModel(item.Model, meta);

            await Application.Current.Dispatcher.InvokeAsync(() =>
            {
                item.ReleaseDateText = meta.ReleaseDateText;
                item.RecommendationsCount = meta.RecommendationsCount;
                item.MetacriticScore = meta.MetacriticScore;
                item.TrailerUrl = meta.TrailerUrl;
                item.TrailerThumbnailUrl = meta.TrailerThumbnailUrl;
                item.TrailerTitle = meta.TrailerTitle;
                item.SetMediaItems(meta.MediaItems);
                PrevMediaCommand.RaiseCanExecuteChanged();
                NextMediaCommand.RaiseCanExecuteChanged();
                ToggleMediaExpandedCommand.RaiseCanExecuteChanged();
            });

            if (item.Poster is null && !string.IsNullOrWhiteSpace(meta.HeaderImageUrl))
            {
                var fallbackBmp = await _posters.GetPosterAsync(item.Model, cts.Token);
                if (fallbackBmp is not null && !cts.IsCancellationRequested)
                {
                    await Application.Current.Dispatcher.InvokeAsync(() => item.Poster = fallbackBmp);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Ignore.
        }
    }

    private static void ApplyMetadataToModel(GameResult model, GameMetadata meta)
    {
        model.ReleaseDateUtc = meta.ReleaseDateUtc;
        model.ReleaseDateText = meta.ReleaseDateText;
        model.RecommendationsCount = meta.RecommendationsCount;
        model.MetacriticScore = meta.MetacriticScore;
        model.IsNsfw = model.IsNsfw || meta.IsNsfw;
        model.HeaderImageUrl ??= meta.HeaderImageUrl;
        model.TrailerUrl = meta.TrailerUrl;
        model.TrailerThumbnailUrl = meta.TrailerThumbnailUrl;
        model.TrailerTitle = meta.TrailerTitle;
        model.MediaItems = meta.MediaItems;
    }

    /// <summary>
    /// Lag-free search scheduler: does NOT rebuild UI cards on every keystroke.
    /// Shows the 'Looking for matching games...' loader immediately, waits until typing pauses,
    /// and executes search + ranking off the UI thread.
    /// </summary>
    private void ScheduleDebouncedSearch(string rawQuery)
    {
        _searchCts?.Cancel();
        _searchCts?.Dispose();
        var cts = new CancellationTokenSource();
        _searchCts = cts;

        var delayMs = Math.Clamp(_config.SearchDebounceMs, 400, 2500);
        _ = RunSearchPipelineAsync(rawQuery, delayMs, cts.Token);
    }

    private async Task RunSearchPipelineAsync(string rawQuery, int delayBeforeSearchMs, CancellationToken ct)
    {
        var cleaned = TitleNormalizer.CleanSearchQuery(rawQuery);
        if (string.IsNullOrWhiteSpace(cleaned))
        {
            IsSearching = false;
            IsNetworkOffline = false;
            if (SelectedSort == SortMode.Relevance && _activeCategory is null)
                LoadInitialCachedView();
            else
                await ApplySortOrRefreshAsync();
            return;
        }

        _activeCategory = null;
        CanLoadMore = false;

        // Cancel pending poster/probe enrichments from prior grid immediately so they stop competing for CPU/network.
        _enrichCts?.Cancel();
        LoadingMessage = $"Looking for matching games for \"{cleaned}\"...";
        IsSearching = true;
        StatusMessage = LoadingMessage;

        try
        {
            if (delayBeforeSearchMs > 0)
                await Task.Delay(delayBeforeSearchMs, ct);

            // Execute local + remote search completely off the UI thread.
            var outcome = await Task.Run(() => _search.SearchAsync(rawQuery, SelectedSort, ct), ct);
            if (ct.IsCancellationRequested) return;

            ApplyResults(outcome.Results);
            IsNetworkOffline = outcome.NetworkOffline;
            StatusMessage = outcome.StatusMessage;

            // Prompt user if NSFW results were hidden and setting is currently off.
            if (!_config.ShowNsfwContent &&
                (outcome.FilteredNsfwCount > 0 || outcome.QueryLooksNsfw) &&
                !string.Equals(_lastNsfwPromptQuery, cleaned, StringComparison.OrdinalIgnoreCase))
            {
                _lastNsfwPromptQuery = cleaned;
                NsfwPromptRequested?.Invoke(outcome.FilteredNsfwCount, rawQuery.Trim());
            }
        }
        catch (OperationCanceledException)
        {
            // Superseded by newer keystroke.
        }
        catch (Exception ex)
        {
            _logger.Error("SEARCH", $"Search UI error: {ex.Message}");
            StatusMessage = $"Search error: {ex.Message}";
        }
        finally
        {
            if (!ct.IsCancellationRequested)
                IsSearching = false;
        }
    }

    private void ApplyResults(List<GameResult> models, Dictionary<int, string>? historyActions = null)
    {
        _enrichCts?.Cancel();
        _enrichCts?.Dispose();
        var enrichCts = new CancellationTokenSource();
        _enrichCts = enrichCts;

        foreach (var existing in Results)
            existing.Poster = null;
        Results.Clear();
        foreach (var m in models)
        {
            var vm = new GameItemViewModel(m, OnPerAppCloudRuleChanged);
            if (_config.CloudBackup.PerAppRules.TryGetValue(m.AppId, out var rule))
            {
                vm.SetCloudRulesSilent(rule.SyncSaves, rule.SyncAchievements, rule.SyncFiles);
            }
            if (historyActions is not null && historyActions.TryGetValue(m.AppId, out var act))
                vm.HistoryActionLabel = act;

            Results.Add(vm);
        }

        OnPropertyChanged(nameof(HasResults));
        OnPropertyChanged(nameof(ShowEmptyMessage));
        SelectedIndex = Results.Count > 0 ? 0 : -1;

        _ = EnrichVisibleItemsAsync([.. Results.Take(16)], enrichCts.Token);
    }

    /// <summary>
    /// Releases off-screen card bitmaps into lightweight skeleton placeholders to keep memory and scroll lag low,
    /// and re-hydrates cards cleanly from disk cache/network when scrolled back into view.
    /// </summary>
    public void UpdateViewportVirtualization(int firstVisibleIndex, int lastVisibleIndex)
    {
        if (Results.Count == 0 || firstVisibleIndex < 0 || lastVisibleIndex < firstVisibleIndex)
            return;

        const int bufferCards = 8;
        var keepStart = Math.Max(0, firstVisibleIndex - bufferCards);
        var keepEnd = Math.Min(Results.Count - 1, lastVisibleIndex + bufferCards);
        var toReload = new List<GameItemViewModel>();

        for (var i = 0; i < Results.Count; i++)
        {
            var item = Results[i];
            if (i < keepStart || i > keepEnd)
            {
                if (item.HasPoster && !ReferenceEquals(item, ConfirmGame) && !ReferenceEquals(item, SelectedGame))
                    item.OffloadPoster();
            }
            else if (item.IsOffloadedSkeleton)
            {
                item.IsOffloadedSkeleton = false;
                if (!item.HasPoster)
                    toReload.Add(item);
            }
        }

        if (toReload.Count > 0)
        {
            var ct = _enrichCts?.Token ?? CancellationToken.None;
            _ = ReloadViewportPostersAsync(toReload, ct);
        }
    }

    private async Task ReloadViewportPostersAsync(List<GameItemViewModel> items, CancellationToken ct)
    {
        var tasks = items.Select(async item =>
        {
            if (ct.IsCancellationRequested || item.IsOffloadedSkeleton || item.HasPoster)
                return;

            var bmp = await _posters.GetPosterAsync(item.Model, ct);
            if (ct.IsCancellationRequested || item.IsOffloadedSkeleton)
                return;

            await Application.Current.Dispatcher.InvokeAsync(() =>
            {
                if (!item.IsOffloadedSkeleton)
                {
                    item.Poster = bmp;
                    item.PosterAttempted = true;
                }
            });
        });

        try
        {
            await Task.WhenAll(tasks);
        }
        catch (OperationCanceledException)
        {
            // Ignore cancelled scroll batch.
        }
    }

    private async Task EnrichVisibleItemsAsync(List<GameItemViewModel> items, CancellationToken ct)
    {
        var posterTasks = items.Select(async item =>
        {
            if (ct.IsCancellationRequested) return;
            var bmp = await _posters.GetPosterAsync(item.Model, ct);
            if (bmp is null && !ct.IsCancellationRequested)
            {
                var meta = await _metadata.GetMetadataAsync(item.AppId, ct);
                if (meta is not null && !string.IsNullOrWhiteSpace(meta.HeaderImageUrl))
                {
                    item.Model.HeaderImageUrl = meta.HeaderImageUrl;
                    bmp = await _posters.GetPosterAsync(item.Model, ct);
                }
            }
            if (ct.IsCancellationRequested) return;

            await Application.Current.Dispatcher.InvokeAsync(() =>
            {
                item.Poster = bmp;
                item.PosterAttempted = true;
            });
        });

        var probeTasks = items.Take(16).Select(item => ProbeSingleAsync(item, ct));

        try
        {
            await Task.WhenAll(posterTasks.Concat(probeTasks));
        }
        catch (OperationCanceledException)
        {
            // Cancelled on next search.
        }
    }

    private async Task ProbeSingleAsync(GameItemViewModel item, CancellationToken ct)
    {
        try
        {
            var probe = await _artifacts.ProbeAvailabilityAsync(item.AppId, ct);
            if (ct.IsCancellationRequested) return;

            await Application.Current.Dispatcher.InvokeAsync(() =>
            {
                item.HasLua = probe.HasLua;
                item.HasManifest = probe.HasManifest;
                item.ArtifactSourceHint = probe.SourceHint;
            });
        }
        catch (OperationCanceledException)
        {
            // Ignore.
        }
    }

    private async Task ExecuteInstallAsync()
    {
        if (ConfirmGame is null || IsInstalling) return;

        var target = ConfirmGame;
        IsInstalling = true;
        InstallResult = null;
        InstallProgressPercent = 5;
        ProcessingLogs.Clear();
        OnPropertyChanged(nameof(HasProcessingLogs));
        InitializeSteps(isUnload: false);

        _installCts?.Cancel();
        _installCts?.Dispose();
        _installCts = new CancellationTokenSource();
        var ct = _installCts.Token;

        var progress = new Progress<InstallStepProgress>(update =>
        {
            if (update.StepIndex >= 0 && update.StepIndex < InstallSteps.Count)
            {
                var step = InstallSteps[update.StepIndex];
                step.Status = update.Status;
                step.Detail = update.Detail;

                var completed = InstallSteps.Count(s => s.Status is StepStatus.Succeeded or StepStatus.Skipped);
                var runningBonus = InstallSteps.Any(s => s.Status == StepStatus.Running) ? 10 : 0;
                InstallProgressPercent = Math.Clamp(completed * 20 + runningBonus, 5, 100);
            }
        });

        var logProgress = new Progress<string>(line => AppendProcessingLog(line));

        try
        {
            var result = await Task.Run(() => _installer.InstallAsync(target.Model, progress, ct, logProgress), ct);
            InstallResult = result;
            InstallProgressPercent = result.Succeeded ? 100 : InstallProgressPercent;

            if (result.Succeeded)
            {
                target.IsInstalledInSteam = true;
                target.HasLua = true;
                if (result.WrittenFiles.Any(f => f.EndsWith(".manifest", StringComparison.OrdinalIgnoreCase)))
                    target.HasManifest = true;

                _history.Record(target.Model, "Loaded");
                StatusMessage = result.Summary;
                UnloadFromSteamCommand.RaiseCanExecuteChanged();

                if (AutoBackupSavesToCloud && !string.IsNullOrWhiteSpace(EffectiveCloudRootDisplayOnly()))
                {
                    AppendProcessingLog($"[{DateTime.Now:HH:mm:ss.fff}] Auto-syncing saves/achievements to cloud...");
                    var syncReport = await _cloudSync.BackupAppAsync(target.AppId, target.Title, ct);
                    AppendProcessingLog($"[{DateTime.Now:HH:mm:ss.fff}] Cloud sync: {syncReport.Summary}");
                }
            }
            else
            {
                StatusMessage = $"Failed to add {target.Title} ({target.AppId}): {result.ErrorMessage}";
            }
        }
        catch (Exception ex)
        {
            _logger.Error("INSTALL", $"Unhandled install failure: {ex.Message}");
            AppendProcessingLog($"[{DateTime.Now:HH:mm:ss.fff}] FATAL: {ex.Message}");
            InstallResult = new InstallResult
            {
                Succeeded = false,
                AppId = target.AppId,
                Title = target.Title,
                Summary = "Installation failed.",
                ErrorMessage = ex.Message,
                LogFilePath = _logger.CurrentLogFilePath
            };
        }
        finally
        {
            IsInstalling = false;
        }
    }

    private async Task ExecuteUnloadAsync()
    {
        if (ConfirmGame is null || IsInstalling) return;

        var target = ConfirmGame;
        IsInstalling = true;
        InstallResult = null;
        InstallProgressPercent = 10;
        ProcessingLogs.Clear();
        OnPropertyChanged(nameof(HasProcessingLogs));
        InitializeSteps(isUnload: true);

        _installCts?.Cancel();
        _installCts?.Dispose();
        _installCts = new CancellationTokenSource();
        var ct = _installCts.Token;

        var progress = new Progress<InstallStepProgress>(update =>
        {
            if (update.StepIndex >= 0 && update.StepIndex < InstallSteps.Count)
            {
                var step = InstallSteps[update.StepIndex];
                step.Status = update.Status;
                step.Detail = update.Detail;

                var completed = InstallSteps.Count(s => s.Status is StepStatus.Succeeded or StepStatus.Skipped);
                InstallProgressPercent = Math.Clamp(completed * 33 + 10, 10, 100);
            }
        });

        var logProgress = new Progress<string>(line => AppendProcessingLog(line));

        try
        {
            if (AutoBackupSavesToCloud && !string.IsNullOrWhiteSpace(EffectiveCloudRootDisplayOnly()))
            {
                AppendProcessingLog($"[{DateTime.Now:HH:mm:ss.fff}] Auto-backing up saves/achievements before unload...");
                await _cloudSync.BackupAppAsync(target.AppId, target.Title, ct);
            }

            var result = await Task.Run(() => _installer.UnloadAsync(target.Model, progress, ct, logProgress), ct);
            InstallResult = result;
            InstallProgressPercent = result.Succeeded ? 100 : InstallProgressPercent;

            if (result.Succeeded)
            {
                target.IsInstalledInSteam = false;
                _history.Record(target.Model, "Unloaded");
                StatusMessage = result.Summary;

                if (ActiveTab == ViewTabMode.Loaded)
                    LoadActiveTabView();
            }
            else
            {
                StatusMessage = $"Unload failed for {target.Title} ({target.AppId}): {result.ErrorMessage}";
            }
        }
        catch (Exception ex)
        {
            _logger.Error("UNLOAD", $"Unhandled unload failure: {ex.Message}");
            AppendProcessingLog($"[{DateTime.Now:HH:mm:ss.fff}] FATAL: {ex.Message}");
            InstallResult = new InstallResult
            {
                Succeeded = false,
                AppId = target.AppId,
                Title = target.Title,
                Summary = "Unload failed.",
                ErrorMessage = ex.Message,
                LogFilePath = _logger.CurrentLogFilePath
            };
        }
        finally
        {
            IsInstalling = false;
        }
    }

    private void AppendProcessingLog(string line)
    {
        var disp = Application.Current?.Dispatcher;
        if (disp is not null && !disp.CheckAccess())
        {
            _ = disp.InvokeAsync(() => AppendProcessingLog(line));
            return;
        }

        ProcessingLogs.Add(line);
        OnPropertyChanged(nameof(HasProcessingLogs));
    }

    private async Task ExecuteCloudBackupAsync(GameItemViewModel? item = null)
    {
        var appId = item?.AppId ?? CloudTargetAppId;
        if (appId <= 0 || IsCloudBusy) return;

        var title = item?.Title ?? ConfirmGame?.Title ?? SelectedGame?.Title;
        IsCloudBusy = true;
        CloudStatusMessage = $"Backing up saves and achievements for AppID {appId}...";
        try
        {
            var report = await _cloudSync.BackupAppAsync(appId, title);
            LastCloudReport = report;
            CloudStatusMessage = report.Succeeded
                ? $"{report.Summary} ({report.ArchivePath})"
                : $"{report.Summary} {report.ErrorMessage}";
            StatusMessage = CloudStatusMessage;
        }
        finally
        {
            IsCloudBusy = false;
        }
    }

    private async Task ExecuteCloudRestoreAsync(GameItemViewModel? item = null)
    {
        var appId = item?.AppId ?? CloudTargetAppId;
        if (appId <= 0 || IsCloudBusy) return;

        IsCloudBusy = true;
        CloudStatusMessage = $"Restoring saves and achievements for AppID {appId}...";
        try
        {
            var report = await _cloudSync.RestoreAppAsync(appId);
            LastCloudReport = report;
            CloudStatusMessage = report.Succeeded
                ? report.Summary
                : $"{report.Summary} {report.ErrorMessage}";
            StatusMessage = CloudStatusMessage;
        }
        finally
        {
            IsCloudBusy = false;
        }
    }

    private async Task ExecuteBackupAllLoadedAsync()
    {
        var loaded = _search.GetLoadedSteamApps();
        if (loaded.Count == 0)
        {
            StatusMessage = "No loaded games found in config\\stplug-in.";
            return;
        }

        IsCloudBusy = true;
        var ok = 0;
        try
        {
            foreach (var g in loaded)
            {
                var rep = await _cloudSync.BackupAppAsync(g.AppId, g.Title);
                if (rep.Succeeded) ok++;
            }
            CloudStatusMessage = $"Synced {ok}/{loaded.Count} loaded game(s) to cloud backup.";
            StatusMessage = CloudStatusMessage;
        }
        finally
        {
            IsCloudBusy = false;
        }
    }

    private void RunSteamDiagnostics(bool updateStatusMessage = true)
    {
        DiagnosticChecks.Clear();
        var checks = _repair.Diagnose();
        foreach (var c in checks)
            DiagnosticChecks.Add(c);

        if (updateStatusMessage)
        {
            var issues = checks.Count(c => !c.Healthy);
            var critical = checks.Count(c => !c.Healthy && c.Severity == DiagnosticSeverity.Critical);
            if (issues == 0)
            {
                RepairStatusMessage = "Everything looks healthy. Steam files passed all checks.";
            }
            else if (checks.Any(c => !c.Healthy && c.Name == "System DLL Overrides"))
            {
                RepairStatusMessage = $"{issues} issue(s) found — blocking DLL detected in your Steam folder. Click 'Disable Blocking DLLs' or 'Fix Startup'.";
            }
            else if (checks.Any(c => !c.Healthy && c.Name == "Compatibility Mode Flags"))
            {
                RepairStatusMessage = $"{issues} issue(s) found — Steam has old Windows compatibility settings. Click 'Reset Compatibility' or 'Fix Startup'.";
            }
            else
            {
                RepairStatusMessage = critical > 0
                    ? $"{issues} issue(s) found ({critical} urgent). Click 'Auto-Fix Common Issues' to repair safely."
                    : $"{issues} minor issue(s) found. Click 'Auto-Fix Common Issues' to clean them up.";
            }
        }
    }

    private async Task RunRepairAsync(Func<Task<RepairActionResult>> action)
    {
        if (IsRepairBusy) return;
        IsRepairBusy = true;
        RepairLogs.Clear();
        OnPropertyChanged(nameof(HasRepairLogs));
        RepairStatusMessage = "Running repair...";
        try
        {
            var res = await Task.Run(action);
            RepairStatusMessage = res.Summary;
            foreach (var d in res.Details)
                RepairLogs.Add(d);
            OnPropertyChanged(nameof(HasRepairLogs));
            RunSteamDiagnostics(updateStatusMessage: false);
        }
        catch (Exception ex)
        {
            RepairStatusMessage = $"Repair failed: {ex.Message}";
        }
        finally
        {
            IsRepairBusy = false;
        }
    }

    private Task RunError54FixAsync()
    {
        var appId = TitleNormalizer.TryExtractAppId(Error54AppIdInput) ?? CloudTargetAppId;
        return RunRepairAsync(() => _repair.FixGameError54Async(appId));
    }

    private async Task CheckForUpdatesAsync(bool userInitiated = true)
    {
        if (IsCheckingUpdates || IsUpdatingApp) return;
        IsCheckingUpdates = true;
        UpdateStatusMessage = "Checking GitHub releases...";
        try
        {
            var res = await _updater.CheckForUpdatesAsync(_lifetimeCts.Token);
            LastUpdateResult = res;
            UpdateStatusMessage = res.Message;

            if (res.UpdateAvailable && (userInitiated || ShowUpdateToastNotifications))
            {
                TriggerUpdateToast("NEW UPDATE AVAILABLE", res.Message, durationSeconds: 10.0, autoDismiss: true);
            }
            else if (userInitiated)
            {
                var title = res.Succeeded ? "UP TO DATE" : "UPDATE CHECK FAILED";
                TriggerUpdateToast(title, res.Message, durationSeconds: 6.5, autoDismiss: true);
            }
        }
        finally
        {
            IsCheckingUpdates = false;
        }
    }

    private async Task ExecuteSilentUpdateAsync()
    {
        if (IsUpdatingApp || IsCheckingUpdates) return;
        _updateCts?.Cancel();
        _updateCts?.Dispose();
        _updateCts = CancellationTokenSource.CreateLinkedTokenSource(_lifetimeCts.Token);
        var ct = _updateCts.Token;

        IsUpdatingApp = true;
        UpdateDownloadPercent = 0;
        TriggerUpdateToast("UPDATING STLOADER", "Preparing in-app update...", durationSeconds: 9.0, autoDismiss: false);
        try
        {
            var check = LastUpdateResult;
            if (check is null || !check.Succeeded || !check.UpdateAvailable)
            {
                UpdateStatusMessage = "Checking GitHub releases...";
                check = await _updater.CheckForUpdatesAsync(ct);
                LastUpdateResult = check;
                UpdateStatusMessage = check.Message;
                if (!check.UpdateAvailable)
                {
                    var title = check.Succeeded ? "UP TO DATE" : "UPDATE CHECK FAILED";
                    TriggerUpdateToast(title, check.Message, durationSeconds: 6.5, autoDismiss: true);
                    return;
                }
            }

            var progress = new Progress<string>(msg => UpdateStatusMessage = msg);
            var pctProgress = new Progress<double>(pct => UpdateDownloadPercent = pct);
            var res = await _updater.ApplySilentUpdateAsync(check, progress, percentProgress: pctProgress, ct: ct);
            UpdateStatusMessage = res.Message;
            StatusMessage = res.Message;

            if (res.Succeeded)
            {
                UpdateDownloadPercent = 100;
                TriggerUpdateToast("RESTARTING STLOADER", res.Message, durationSeconds: 3.0, autoDismiss: true);
                if (res.RestartTriggered)
                {
                    await Task.Delay(350);
                    System.Windows.Application.Current?.Dispatcher?.Invoke(() =>
                        System.Windows.Application.Current.Shutdown(0));
                }
            }
            else if (ct.IsCancellationRequested || res.Message.Contains("cancelled", StringComparison.OrdinalIgnoreCase))
            {
                TriggerUpdateToast("UPDATE CANCELLED", "Download cancelled.", durationSeconds: 5.0, autoDismiss: true);
            }
            else
            {
                TriggerUpdateToast("UPDATE FAILED", res.Message, durationSeconds: 10.0, autoDismiss: true);
            }
        }
        catch (OperationCanceledException)
        {
            TriggerUpdateToast("UPDATE CANCELLED", "Download cancelled.", durationSeconds: 5.0, autoDismiss: true);
        }
        finally
        {
            _updateCts?.Dispose();
            _updateCts = null;
            IsUpdatingApp = false;
        }
    }

    private async Task ExecuteSyncConfigFilesAsync()
    {
        if (IsUpdatingApp || IsCheckingUpdates) return;
        IsUpdatingApp = true;
        UpdateDownloadPercent = 0;
        UpdateStatusMessage = "Syncing latest source & config files...";
        try
        {
            var (ok, msg) = await _updater.SyncConfigFilesAsync(_configService, _lifetimeCts.Token);
            UpdateStatusMessage = msg;
            StatusMessage = msg;
            TriggerUpdateToast(ok ? "CONFIG FILES SYNCED" : "CONFIG SYNC FAILED", msg, durationSeconds: 6.5, autoDismiss: true);
        }
        finally
        {
            IsUpdatingApp = false;
        }
    }

    private void ExecuteClearLocalCache()
    {
        var count = _cache.ClearVolatileCaches();
        StatusMessage = $"Cleared {count} cached search/poster/metadata file(s).";
    }

    public void Dispose()
    {
        if (_disposed)
            return;

        _disposed = true;
        try { _lifetimeCts.Cancel(); } catch { }
        try { _updateCts?.Cancel(); } catch { }
        try { _searchCts?.Cancel(); } catch { }
        try { _enrichCts?.Cancel(); } catch { }
        try { _installCts?.Cancel(); } catch { }
        try { _confirmMetaCts?.Cancel(); } catch { }
        try { _lifetimeCts.Dispose(); } catch { }
        try { _updateCts?.Dispose(); } catch { }
        try { _searchCts?.Dispose(); } catch { }
        try { _enrichCts?.Dispose(); } catch { }
        try { _installCts?.Dispose(); } catch { }
        try { _confirmMetaCts?.Dispose(); } catch { }
        try { _http.Dispose(); } catch { }
    }
}
