using System.IO;
using Microsoft.Win32;

namespace STLoader.Services;

public sealed record PrerequisiteItem(
    string Name,
    bool IsInstalled,
    bool IsRequired,
    string Detail,
    string OfficialDownloadUrl);

/// <summary>
/// Checks required and recommended runtime/environment prerequisites at startup.
/// </summary>
public static class PrerequisiteService
{
    public static List<PrerequisiteItem> CheckAll(string? configuredSteamPath)
    {
        var steamPath = !string.IsNullOrWhiteSpace(configuredSteamPath) && Directory.Exists(configuredSteamPath)
            ? ConfigService.NormalizePath(configuredSteamPath)
            : ConfigService.DetectSteamPath();

        return
        [
            CheckDotNet8DesktopRuntime(),
            CheckSteamClient(steamPath),
            CheckSteamTools(steamPath),
            CheckWebView2Runtime()
        ];
    }

    public static bool HasMissingPrerequisites(IEnumerable<PrerequisiteItem> items) =>
        items.Any(i => !i.IsInstalled);

    private static PrerequisiteItem CheckDotNet8DesktopRuntime()
    {
        var foundVersions = new List<string>();

        var sharedDir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
            "dotnet", "shared", "Microsoft.WindowsDesktop.App");

        if (Directory.Exists(sharedDir))
        {
            foreach (var dir in Directory.GetDirectories(sharedDir))
            {
                var name = Path.GetFileName(dir);
                if (name.StartsWith("8.", StringComparison.Ordinal))
                    foundVersions.Add(name);
            }
        }

        if (foundVersions.Count == 0 && OperatingSystem.IsWindows())
        {
            try
            {
                using var key = Registry.LocalMachine.OpenSubKey(
                    @"SOFTWARE\dotnet\Setup\InstalledVersions\x64\sharedfx\Microsoft.WindowsDesktop.App");
                if (key is not null)
                {
                    foreach (var v in key.GetValueNames())
                    {
                        if (v.StartsWith("8.", StringComparison.Ordinal))
                            foundVersions.Add(v);
                    }
                }
            }
            catch
            {
                // Ignore registry access error.
            }
        }

        var installed = foundVersions.Count > 0;
        return new PrerequisiteItem(
            Name: ".NET 8.0 Desktop Runtime (x64)",
            IsInstalled: installed,
            IsRequired: true,
            Detail: installed
                ? $"Detected version(s): {string.Join(", ", foundVersions)}"
                : "System .NET 8.0 Desktop Runtime not found in Program Files\\dotnet.",
            OfficialDownloadUrl: "https://dotnet.microsoft.com/en-us/download/dotnet/8.0");
    }

    private static PrerequisiteItem CheckSteamClient(string? steamPath)
    {
        var exeExists = !string.IsNullOrWhiteSpace(steamPath) &&
                        File.Exists(Path.Combine(steamPath, "steam.exe"));
        return new PrerequisiteItem(
            Name: "Steam Client",
            IsInstalled: exeExists,
            IsRequired: true,
            Detail: exeExists
                ? $"Detected at {steamPath}"
                : "steam.exe not detected via Registry or standard Program Files paths.",
            OfficialDownloadUrl: "https://store.steampowered.com/about/");
    }

    private static PrerequisiteItem CheckSteamTools(string? steamPath)
    {
        var present = !string.IsNullOrWhiteSpace(steamPath) &&
                      ConfigService.IsSteamToolsLoaderPresent(steamPath);
        return new PrerequisiteItem(
            Name: "SteamTools (hid.dll / stplug-in)",
            IsInstalled: present,
            IsRequired: true,
            Detail: present
                ? $"Detected in {steamPath}"
                : "SteamTools loader (hid.dll / config\\stplug-in) not detected inside Steam folder.",
            OfficialDownloadUrl: "https://www.steamtools.net/");
    }

    private static PrerequisiteItem CheckWebView2Runtime()
    {
        string? version = null;
        if (OperatingSystem.IsWindows())
        {
            string[] keys =
            [
                @"SOFTWARE\WOW6432Node\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}",
                @"SOFTWARE\Microsoft\EdgeUpdate\Clients\{F3017226-FE2A-4295-8BDF-00C3A9A7E4C5}"
            ];

            foreach (var sub in keys)
            {
                try
                {
                    using var hkcu = Registry.CurrentUser.OpenSubKey(sub);
                    version ??= hkcu?.GetValue("pv") as string;
                    using var hklm = Registry.LocalMachine.OpenSubKey(sub);
                    version ??= hklm?.GetValue("pv") as string;
                }
                catch
                {
                    // Continue.
                }
            }
        }

        var installed = !string.IsNullOrWhiteSpace(version) && version != "0.0.0.0";
        return new PrerequisiteItem(
            Name: "Microsoft Edge WebView2 Runtime",
            IsInstalled: installed,
            IsRequired: false,
            Detail: installed
                ? $"Detected version {version} (enables inline trailer video)"
                : "WebView2 Runtime not detected (trailers will open in browser fallback).",
            OfficialDownloadUrl: "https://developer.microsoft.com/en-us/microsoft-edge/webview2/");
    }
}
