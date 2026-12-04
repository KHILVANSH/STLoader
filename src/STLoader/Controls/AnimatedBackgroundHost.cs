using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media.Animation;
using STLoader.Services;

namespace STLoader.Controls;

/// <summary>
/// Hosts the active animated background scene or preview tile using transform and opacity composition.
/// Automatically pauses when unfocused, minimized, hidden, or when reduced motion is enabled.
/// </summary>
public sealed class AnimatedBackgroundHost : Grid
{
    private Storyboard? _activeStoryboard;
    private FrameworkElement? _activeRoot;
    private bool _hasBegun;
    private bool _isPlaying;

    public static readonly DependencyProperty ThemeKeyProperty =
        DependencyProperty.Register(
            nameof(ThemeKey),
            typeof(string),
            typeof(AnimatedBackgroundHost),
            new PropertyMetadata("Waves", OnThemeOrStateChanged));

    public static readonly DependencyProperty IsPreviewProperty =
        DependencyProperty.Register(
            nameof(IsPreview),
            typeof(bool),
            typeof(AnimatedBackgroundHost),
            new PropertyMetadata(false, OnThemeOrStateChanged));

    public static readonly DependencyProperty IsPausedProperty =
        DependencyProperty.Register(
            nameof(IsPaused),
            typeof(bool),
            typeof(AnimatedBackgroundHost),
            new PropertyMetadata(false, OnPauseChanged));

    public static readonly DependencyProperty ForceReducedMotionOverrideProperty =
        DependencyProperty.Register(
            nameof(ForceReducedMotionOverride),
            typeof(bool?),
            typeof(AnimatedBackgroundHost),
            new PropertyMetadata(null, OnPauseChanged));

    public AnimatedBackgroundHost()
    {
        IsHitTestVisible = false;
        ClipToBounds = true;
        Loaded += (_, _) =>
        {
            ApplyEffectiveFrameRate();
            UpdatePlaybackState();
        };
        Unloaded += (_, _) => StopActiveStoryboard();
        IsVisibleChanged += (_, _) => UpdatePlaybackState();
    }

    public string ThemeKey
    {
        get => (string)GetValue(ThemeKeyProperty);
        set => SetValue(ThemeKeyProperty, value);
    }

    public bool IsPreview
    {
        get => (bool)GetValue(IsPreviewProperty);
        set => SetValue(IsPreviewProperty, value);
    }

    public bool IsPaused
    {
        get => (bool)GetValue(IsPausedProperty);
        set => SetValue(IsPausedProperty, value);
    }

    /// <summary>
    /// Optional override for deterministic reduced-motion verification in automated tests.
    /// When null, respects Windows <see cref="SystemParameters.ClientAreaAnimation"/>.
    /// </summary>
    public bool? ForceReducedMotionOverride
    {
        get => (bool?)GetValue(ForceReducedMotionOverrideProperty);
        set => SetValue(ForceReducedMotionOverrideProperty, value);
    }

    public bool IsAnimationActive => _isPlaying;
    public int ActiveStoryboardCount => _activeStoryboard is null ? 0 : 1;

    private bool EffectiveReducedMotion =>
        ForceReducedMotionOverride ?? !SystemParameters.ClientAreaAnimation;

    private static void OnThemeOrStateChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is AnimatedBackgroundHost host)
            host.RebuildScene();
    }

    private static void OnPauseChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is AnimatedBackgroundHost host)
            host.UpdatePlaybackState();
    }

    public void RebuildScene()
    {
        StopActiveStoryboard();
        Children.Clear();
        _activeRoot = null;
        _activeStoryboard = null;

        var key = Models.BackgroundThemeCatalog.NormalizeKey(ThemeKey);
        var targetFps = ResolveTargetFrameRate();
        var built = BackgroundSceneBuilder.Build(key, IsPreview, targetFps);
        _activeRoot = built.Root;
        _activeStoryboard = built.Storyboard;
        Children.Add(_activeRoot);

        UpdatePlaybackState();
    }

    public void RefreshFrameRate()
    {
        if (_activeStoryboard is null)
            return;

        var fps = ResolveTargetFrameRate();
        Timeline.SetDesiredFrameRate(_activeStoryboard, fps);
    }

    private void ApplyEffectiveFrameRate()
    {
        if (_activeStoryboard is not null)
            Timeline.SetDesiredFrameRate(_activeStoryboard, ResolveTargetFrameRate());
    }

    private int ResolveTargetFrameRate()
    {
        var hwnd = PresentationSource.FromVisual(this) is HwndSource hs ? hs.Handle : IntPtr.Zero;
        return ThemeService.GetDisplayRefreshRateCapped(hwnd);
    }

    public void UpdatePlaybackState()
    {
        if (_activeRoot is null)
            RebuildScene();

        if (_activeStoryboard is null)
        {
            _isPlaying = false;
            return;
        }

        if (!IsLoaded)
            return;

        var shouldPause = IsPaused || !IsVisible || EffectiveReducedMotion;
        if (shouldPause)
        {
            try
            {
                if (!_hasBegun)
                {
                    _activeStoryboard.Begin(this, isControllable: true);
                    _hasBegun = true;
                    // Hold on a composed mid-cycle static frame under reduced motion so geometry remains visible.
                    _activeStoryboard.Seek(this, TimeSpan.FromSeconds(1.2), TimeSeekOrigin.BeginTime);
                }
                _activeStoryboard.Pause(this);
            }
            catch
            {
                // Ignore if tearing down.
            }
            _isPlaying = false;
        }
        else
        {
            try
            {
                if (!_hasBegun)
                {
                    _activeStoryboard.Begin(this, isControllable: true);
                    _hasBegun = true;
                }
                else
                {
                    _activeStoryboard.Resume(this);
                }
                _isPlaying = true;
            }
            catch
            {
                _isPlaying = false;
            }
        }
    }

    private void StopActiveStoryboard()
    {
        _isPlaying = false;
        var wasBegun = _hasBegun;
        _hasBegun = false;
        if (_activeStoryboard is null || !wasBegun)
            return;

        try
        {
            _activeStoryboard.Stop(this);
        }
        catch
        {
            // Ignore errors while unloading.
        }
    }
}
