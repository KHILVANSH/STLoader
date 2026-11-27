using System.Collections.ObjectModel;
using System.Windows.Media.Imaging;
using STLoader.Models;

namespace STLoader.ViewModels;

/// <summary>
/// Presentation wrapper for one Steam game card in the poster grid, Loaded list, and confirm panel.
/// </summary>
public sealed class GameItemViewModel : ObservableObject
{
    private BitmapImage? _poster;
    private bool _posterAttempted;
    private bool _isOffloadedSkeleton;
    private bool? _hasLua;
    private bool? _hasManifest;
    private bool _isInstalledInSteam;
    private string _artifactSourceHint = string.Empty;
    private string? _releaseDateText;
    private int _recommendationsCount;
    private int _metacriticScore;
    private string? _trailerUrl;
    private string? _trailerThumbnailUrl;
    private string? _trailerTitle;
    private string? _historyActionLabel;
    private int _selectedMediaIndex = -1;
    private bool _cloudSyncSaves = true;
    private bool _cloudSyncAchievements = true;
    private bool _cloudSyncFiles = true;
    private Action<GameItemViewModel>? _onCloudRuleChanged;

    public GameItemViewModel(GameResult model, Action<GameItemViewModel>? onCloudRuleChanged = null)
    {
        Model = model;
        _onCloudRuleChanged = onCloudRuleChanged;
        _hasLua = model.HasLua;
        _hasManifest = model.HasManifest;
        _isInstalledInSteam = model.IsInstalledInSteam;
        _releaseDateText = model.ReleaseDateText;
        _recommendationsCount = model.RecommendationsCount;
        _metacriticScore = model.MetacriticScore;
        _trailerUrl = model.TrailerUrl;
        _trailerThumbnailUrl = model.TrailerThumbnailUrl;
        _trailerTitle = model.TrailerTitle;

        SetMediaItems(model.MediaItems);
    }

    public GameResult Model { get; }
    public ObservableCollection<GameMediaItem> MediaItems { get; } = [];

    public int AppId => Model.AppId;
    public string Title => Model.Title;
    public string AppIdLabel => $"AppID {Model.AppId}";
    public string SourcesLabel => Model.Sources.Count > 0 ? string.Join(" / ", Model.Sources) : "Unknown";

    public string MatchLabel => Model.MatchKind switch
    {
        MatchKind.ExactAppId => "EXACT APPID",
        MatchKind.ExactTitle => "EXACT TITLE",
        MatchKind.PrefixTitle => "TITLE MATCH",
        MatchKind.SubstringTitle => "MATCH",
        _ => "SUGGESTION"
    };

    public BitmapImage? Poster
    {
        get => _poster;
        set
        {
            if (SetProperty(ref _poster, value))
            {
                if (value is not null && _isOffloadedSkeleton)
                {
                    _isOffloadedSkeleton = false;
                    OnPropertyChanged(nameof(IsOffloadedSkeleton));
                }
                OnPropertyChanged(nameof(HasPoster));
                OnPropertyChanged(nameof(ShowPlaceholder));
                OnPropertyChanged(nameof(ShowTextPlaceholder));
            }
        }
    }

    public bool PosterAttempted
    {
        get => _posterAttempted;
        set
        {
            if (SetProperty(ref _posterAttempted, value))
            {
                OnPropertyChanged(nameof(ShowPlaceholder));
                OnPropertyChanged(nameof(ShowTextPlaceholder));
            }
        }
    }

    public bool IsOffloadedSkeleton
    {
        get => _isOffloadedSkeleton;
        set
        {
            if (SetProperty(ref _isOffloadedSkeleton, value))
            {
                OnPropertyChanged(nameof(ShowPlaceholder));
                OnPropertyChanged(nameof(ShowTextPlaceholder));
            }
        }
    }

    public bool HasPoster => Poster is not null;
    public bool ShowPlaceholder => Poster is null && !IsOffloadedSkeleton;
    public bool ShowTextPlaceholder => Poster is null && !IsOffloadedSkeleton;

    public void OffloadPoster()
    {
        if (Poster is null && IsOffloadedSkeleton)
            return;

        Poster = null;
        IsOffloadedSkeleton = true;
    }

    public bool? HasLua
    {
        get => _hasLua;
        set
        {
            if (SetProperty(ref _hasLua, value))
            {
                Model.HasLua = value;
                OnPropertyChanged(nameof(LuaBadgeText));
            }
        }
    }

    public bool? HasManifest
    {
        get => _hasManifest;
        set
        {
            if (SetProperty(ref _hasManifest, value))
            {
                Model.HasManifest = value;
                OnPropertyChanged(nameof(ManifestBadgeText));
            }
        }
    }

    public bool IsInstalledInSteam
    {
        get => _isInstalledInSteam;
        set
        {
            if (SetProperty(ref _isInstalledInSteam, value))
            {
                Model.IsInstalledInSteam = value;
                OnPropertyChanged(nameof(LuaTargetHint));
                OnPropertyChanged(nameof(PrimaryActionLabel));
            }
        }
    }

    public string PrimaryActionLabel => IsInstalledInSteam ? "Reload to Steam" : "Add to Steam";

    public string ArtifactSourceHint
    {
        get => _artifactSourceHint;
        set => SetProperty(ref _artifactSourceHint, value);
    }

    public string? ReleaseDateText
    {
        get => _releaseDateText;
        set
        {
            if (SetProperty(ref _releaseDateText, value))
                OnPropertyChanged(nameof(MetadataSummary));
        }
    }

    public int RecommendationsCount
    {
        get => _recommendationsCount;
        set
        {
            if (SetProperty(ref _recommendationsCount, value))
                OnPropertyChanged(nameof(MetadataSummary));
        }
    }

    public int MetacriticScore
    {
        get => _metacriticScore;
        set
        {
            if (SetProperty(ref _metacriticScore, value))
                OnPropertyChanged(nameof(MetadataSummary));
        }
    }

    public string? TrailerUrl
    {
        get => _trailerUrl;
        set
        {
            if (SetProperty(ref _trailerUrl, value))
                OnPropertyChanged(nameof(HasTrailer));
        }
    }

    public string? TrailerThumbnailUrl
    {
        get => _trailerThumbnailUrl;
        set => SetProperty(ref _trailerThumbnailUrl, value);
    }

    public string? TrailerTitle
    {
        get => _trailerTitle;
        set => SetProperty(ref _trailerTitle, value);
    }

    public bool HasTrailer => !string.IsNullOrWhiteSpace(TrailerUrl);

    public int SelectedMediaIndex
    {
        get => _selectedMediaIndex;
        set
        {
            if (SetProperty(ref _selectedMediaIndex, value))
            {
                OnPropertyChanged(nameof(ActiveMediaItem));
                OnPropertyChanged(nameof(IsActiveMediaVideo));
                OnPropertyChanged(nameof(IsActiveMediaScreenshot));
                OnPropertyChanged(nameof(MediaCounterText));
            }
        }
    }

    public GameMediaItem? ActiveMediaItem =>
        SelectedMediaIndex >= 0 && SelectedMediaIndex < MediaItems.Count
            ? MediaItems[SelectedMediaIndex]
            : null;

    public string MediaCounterText =>
        SelectedMediaIndex >= 0 && MediaItems.Count > 0
            ? $"{SelectedMediaIndex + 1} / {MediaItems.Count}"
            : string.Empty;

    public bool HasMediaItems => MediaItems.Count > 0;
    public bool IsActiveMediaVideo => ActiveMediaItem?.IsVideo == true;
    public bool IsActiveMediaScreenshot => ActiveMediaItem is not null && !ActiveMediaItem.IsVideo;

    public void SetMediaItems(IEnumerable<GameMediaItem>? items)
    {
        MediaItems.Clear();
        if (items is not null)
        {
            foreach (var it in items)
                MediaItems.Add(it);
        }

        OnPropertyChanged(nameof(HasMediaItems));
        SelectedMediaIndex = MediaItems.Count > 0 ? 0 : -1;
        OnPropertyChanged(nameof(ActiveMediaItem));
        OnPropertyChanged(nameof(IsActiveMediaVideo));
        OnPropertyChanged(nameof(IsActiveMediaScreenshot));
        OnPropertyChanged(nameof(MediaCounterText));
    }

    public string? HistoryActionLabel
    {
        get => _historyActionLabel;
        set => SetProperty(ref _historyActionLabel, value);
    }

    // Per-loaded-game cloud backup toggles
    public bool CloudSyncSaves
    {
        get => _cloudSyncSaves;
        set
        {
            if (SetProperty(ref _cloudSyncSaves, value))
                _onCloudRuleChanged?.Invoke(this);
        }
    }

    public bool CloudSyncAchievements
    {
        get => _cloudSyncAchievements;
        set
        {
            if (SetProperty(ref _cloudSyncAchievements, value))
                _onCloudRuleChanged?.Invoke(this);
        }
    }

    public bool CloudSyncFiles
    {
        get => _cloudSyncFiles;
        set
        {
            if (SetProperty(ref _cloudSyncFiles, value))
                _onCloudRuleChanged?.Invoke(this);
        }
    }

    public void SetCloudRulesSilent(bool saves, bool achievements, bool files)
    {
        _cloudSyncSaves = saves;
        _cloudSyncAchievements = achievements;
        _cloudSyncFiles = files;
        OnPropertyChanged(nameof(CloudSyncSaves));
        OnPropertyChanged(nameof(CloudSyncAchievements));
        OnPropertyChanged(nameof(CloudSyncFiles));
    }

    public string MetadataSummary
    {
        get
        {
            var parts = new List<string>();
            if (!string.IsNullOrWhiteSpace(ReleaseDateText)) parts.Add(ReleaseDateText);
            if (RecommendationsCount > 0) parts.Add($"{RecommendationsCount:N0} reviews");
            if (MetacriticScore > 0) parts.Add($"MC {MetacriticScore}");
            return parts.Count > 0 ? string.Join("  |  ", parts) : string.Empty;
        }
    }

    public string LuaBadgeText => HasLua switch
    {
        true => "lua",
        false => "no lua",
        null => "lua ?"
    };

    public string ManifestBadgeText => HasManifest switch
    {
        true => "manifest",
        false => "no manifest",
        null => "manifest ?"
    };

    public string LuaTargetHint => IsInstalledInSteam
        ? $"Loaded in SteamTools ({AppId}.lua will be backed up if reloaded)"
        : "Not currently loaded in stplug-in";
}
