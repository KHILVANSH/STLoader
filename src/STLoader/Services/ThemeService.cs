using System.Windows;
using System.Windows.Media;
using Microsoft.Win32;
using STLoader.Models;

namespace STLoader.Services;

/// <summary>
/// Manages Dark / Light / SystemDefault themes and updates dynamic resource brushes,
/// including the Image 4 Dark Mode neon palette and Image 3 layered wave gradients.
/// </summary>
public static class ThemeService
{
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
}
