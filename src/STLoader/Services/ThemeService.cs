using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Win32;
using STLoader.Models;

namespace STLoader.Services;

/// <summary>
/// Manages Dark / Light / SystemDefault themes and updates dynamic resource brushes,
/// including the Image 4 Dark Mode neon palette, Image 3 layered wave gradients, and DWM title bars.
/// </summary>
public static class ThemeService
{
    private const int DwmwaUseImmutableDarkMode = 20;
    private const int DwmwaUseImmutableDarkModeLegacy = 19;
    private const int DwmwaBorderColor = 34;
    private const int DwmwaCaptionColor = 35;
    private const int DwmwaTextColor = 36;
    private const int EnumCurrentSettings = -1;
    private const uint MonitorDefaultToNearest = 2;

    private static bool _titleBarHookRegistered;
    private static bool _currentIsLight;

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int attrValue, int attrSize);

    [DllImport("user32.dll")]
    private static extern IntPtr MonitorFromWindow(IntPtr hwnd, uint dwFlags);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool GetMonitorInfo(IntPtr hMonitor, ref MONITORINFOEX lpmi);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern bool EnumDisplaySettings(string? lpszDeviceName, int iModeNum, ref DEVMODE lpDevMode);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct MONITORINFOEX
    {
        public int cbSize;
        public RECT rcMonitor;
        public RECT rcWork;
        public uint dwFlags;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string szDevice;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct RECT
    {
        public int Left, Top, Right, Bottom;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct DEVMODE
    {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string dmDeviceName;
        public short dmSpecVersion;
        public short dmDriverVersion;
        public short dmSize;
        public short dmDriverExtra;
        public int dmFields;
        public int dmPositionX;
        public int dmPositionY;
        public int dmDisplayOrientation;
        public int dmDisplayFixedOutput;
        public short dmColor;
        public short dmDuplex;
        public short dmYResolution;
        public short dmTTOption;
        public short dmCollate;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)]
        public string dmFormName;
        public short dmLogPixels;
        public int dmBitsPerPel;
        public int dmPelsWidth;
        public int dmPelsHeight;
        public int dmDisplayFlags;
        public int dmDisplayFrequency;
    }

    /// <summary>
    /// Returns the active monitor refresh rate capped at 90 (e.g. 60 on 60 Hz displays, 90 on 120/144 Hz displays).
    /// </summary>
    public static int GetDisplayRefreshRateCapped(IntPtr hwnd = default)
    {
        if (!OperatingSystem.IsWindows())
            return 60;

        try
        {
            string? deviceName = null;
            if (hwnd != IntPtr.Zero)
            {
                var hMon = MonitorFromWindow(hwnd, MonitorDefaultToNearest);
                if (hMon != IntPtr.Zero)
                {
                    var mi = new MONITORINFOEX { cbSize = Marshal.SizeOf<MONITORINFOEX>() };
                    if (GetMonitorInfo(hMon, ref mi))
                        deviceName = mi.szDevice;
                }
            }

            var dm = new DEVMODE { dmSize = (short)Marshal.SizeOf<DEVMODE>() };
            if (EnumDisplaySettings(deviceName, EnumCurrentSettings, ref dm) && dm.dmDisplayFrequency > 1)
                return Math.Clamp(dm.dmDisplayFrequency, 30, 90);
        }
        catch
        {
            // Fall back to standard 60 Hz if display metadata is unavailable.
        }

        return 60;
    }

    public static bool IsSystemLightTheme()
    {
        if (!OperatingSystem.IsWindows())
            return false;

        try
        {
            using var key = Registry.CurrentUser.OpenSubKey(
                @"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
            var val = key?.GetValue("AppsUseLightTheme");
            if (val is int i)
                return i == 1;
        }
        catch
        {
            // Default to dark if registry key is unavailable.
        }

        return false;
    }

    public static bool ResolveIsLight(ThemePreference preference) => preference switch
    {
        ThemePreference.Light => true,
        ThemePreference.Dark => false,
        _ => IsSystemLightTheme()
    };

    public static void ApplyTheme(ThemePreference preference)
    {
        var app = Application.Current;
        if (app is null) return;

        var isLight = ResolveIsLight(preference);
        var res = app.Resources;

        if (isLight)
        {
            // Crisp Light palette with Image 3 icy-blue translucent wave ribbons.
            SetBrush(res, "BgWindow", "#F4F7FB");
            SetBrush(res, "BgPanel", "#EAFFFFFF");
            SetBrush(res, "BgCard", "#F2FFFFFF");
            SetBrush(res, "BgHover", "#E6F1FD");
            SetBrush(res, "BgBadge", "#E9F0F8");
            SetBrush(res, "BorderDefault", "#CBD5E1");
            SetBrush(res, "BorderSubtle", "#DCE4EE");
            SetBrush(res, "TextPrimary", "#0F172A");
            SetBrush(res, "TextSecondary", "#334155");
            SetBrush(res, "TextMuted", "#64748B");
            SetBrush(res, "AccentBrush", "#1E90FF");
            SetBrush(res, "AccentHoverBrush", "#0D7CE8");
            SetBrush(res, "NeonGreenBrush", "#059669");
            SetBrush(res, "HoverAccentBrush", "#1E90FF");
            SetBrush(res, "ComboDropdownBg", "#FFFFFF");

            res["WaveBrush1"] = CreateWaveBrush("#1860A5FA", "#301E90FF");
            res["WaveBrush2"] = CreateWaveBrush("#2293C5FD", "#3C38BDF8");
            res["WaveBrush3"] = CreateWaveBrush("#28BAE6FD", "#241E90FF");
            res["WaveBrush4"] = CreateWaveBrush("#140EA5E9", "#282563EB");
            res["InkBloomBrush"] = CreateRadialBrush("#441E3A8A", "#2C0284C7", "#00F4F7FB");
            res["VignetteBrush"] = CreateRadialBrush("#00F4F7FB", "#00F4F7FB", "#300F172A");
        }
        else
        {
            // Dark palette matching Image 4 (#0D0D0D, #FFFFFF, #00FF85, #1E90FF, #FF0099).
            SetBrush(res, "BgWindow", "#0D0D0D");
            SetBrush(res, "BgPanel", "#DC121318");
            SetBrush(res, "BgCard", "#E0171920");
            SetBrush(res, "BgHover", "#EB20242E");
            SetBrush(res, "BgBadge", "#1C1E26");
            SetBrush(res, "BorderDefault", "#2A2E3A");
            SetBrush(res, "BorderSubtle", "#1E222B");
            SetBrush(res, "TextPrimary", "#FFFFFF");
            SetBrush(res, "TextSecondary", "#B8C2D0");
            SetBrush(res, "TextMuted", "#7C8594");
            SetBrush(res, "AccentBrush", "#1E90FF");
            SetBrush(res, "AccentHoverBrush", "#3AA0FF");
            SetBrush(res, "NeonGreenBrush", "#00FF85");
            SetBrush(res, "HoverAccentBrush", "#FF0099");
            SetBrush(res, "ComboDropdownBg", "#161820");

            res["WaveBrush1"] = CreateWaveBrush("#221E90FF", "#1600FF85");
            res["WaveBrush2"] = CreateWaveBrush("#18FF0099", "#241E90FF");
            res["WaveBrush3"] = CreateWaveBrush("#1600FF85", "#1C1E90FF");
            res["WaveBrush4"] = CreateWaveBrush("#141E90FF", "#1AFF0099");
            res["InkBloomBrush"] = CreateRadialBrush("#381E90FF", "#2200FF85", "#000D0D0D");
            res["VignetteBrush"] = CreateRadialBrush("#00000000", "#10000000", "#66000000");
        }

        _currentIsLight = isLight;
        EnsureTitleBarClassHook();

        foreach (Window win in app.Windows)
            ApplyWindowTitleBar(win, isLight);
    }

    /// <summary>
    /// Ensures every newly created Window gets the matching Dark (#0D0D0D black) or Light Windows title bar.
    /// </summary>
    private static void EnsureTitleBarClassHook()
    {
        if (_titleBarHookRegistered)
            return;

        _titleBarHookRegistered = true;
        EventManager.RegisterClassHandler(
            typeof(Window),
            FrameworkElement.LoadedEvent,
            new RoutedEventHandler((s, _) =>
            {
                if (s is Window w)
                    ApplyWindowTitleBar(w, _currentIsLight);
            }));
    }

    public static void HookTitleBarOnSourceInitialized(Window window)
    {
        window.SourceInitialized += (_, _) => ApplyWindowTitleBar(window, _currentIsLight);
    }

    public static void ApplyWindowTitleBar(Window window, bool isLight)
    {
        if (!OperatingSystem.IsWindows())
            return;

        try
        {
            var hwnd = new WindowInteropHelper(window).Handle;
            if (hwnd == IntPtr.Zero)
                return;

            var useDark = isLight ? 0 : 1;
            _ = DwmSetWindowAttribute(hwnd, DwmwaUseImmutableDarkMode, ref useDark, sizeof(int));
            _ = DwmSetWindowAttribute(hwnd, DwmwaUseImmutableDarkModeLegacy, ref useDark, sizeof(int));

            // COLORREF format is 0x00BBGGRR: Dark caption #0D0D0D (black), Light caption #F4F7FB.
            var captionColor = isLight ? 0x00FBF7F4 : 0x000D0D0D;
            var textColor = isLight ? 0x002A170F : 0x00FFFFFF;
            var borderColor = isLight ? 0x00E1D5CB : 0x002B221E;

            _ = DwmSetWindowAttribute(hwnd, DwmwaCaptionColor, ref captionColor, sizeof(int));
            _ = DwmSetWindowAttribute(hwnd, DwmwaTextColor, ref textColor, sizeof(int));
            _ = DwmSetWindowAttribute(hwnd, DwmwaBorderColor, ref borderColor, sizeof(int));
        }
        catch
        {
            // Older Windows 10 builds may not support caption/border color DWM attributes.
        }
    }

    private static void SetBrush(ResourceDictionary res, string key, string hex)
    {
        var color = (Color)ColorConverter.ConvertFromString(hex);
        res[key] = new SolidColorBrush(color);
    }

    private static LinearGradientBrush CreateWaveBrush(string startHex, string endHex)
    {
        var c1 = (Color)ColorConverter.ConvertFromString(startHex);
        var c2 = (Color)ColorConverter.ConvertFromString(endHex);
        var brush = new LinearGradientBrush(c1, c2, new Point(0, 0), new Point(1, 0.7));
        brush.Freeze();
        return brush;
    }

    private static RadialGradientBrush CreateRadialBrush(string innerHex, string midHex, string outerHex)
    {
        var c1 = (Color)ColorConverter.ConvertFromString(innerHex);
        var c2 = (Color)ColorConverter.ConvertFromString(midHex);
        var c3 = (Color)ColorConverter.ConvertFromString(outerHex);
        var brush = new RadialGradientBrush
        {
            GradientStops =
            [
                new GradientStop(c1, 0.0),
                new GradientStop(c2, 0.55),
                new GradientStop(c3, 1.0)
            ]
        };
        brush.Freeze();
        return brush;
    }
}
