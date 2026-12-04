using System.Text.RegularExpressions;

namespace STLoader.Services;

public sealed record ParsedLuaAppEntry(int AppId, int? Flags, string? DecryptionKeyHex);
public sealed record ParsedLuaManifestEntry(int DepotId, string ManifestId);

public sealed record ParsedLuaScript(
    List<ParsedLuaAppEntry> Apps,
    List<ParsedLuaManifestEntry> Manifests);

/// <summary>
/// Parses SteamTools-style Lua scripts (addappid and setManifestid directives)
/// without executing untrusted Lua bytecode or loading external native plugins.
/// </summary>
public static partial class LuaScriptParser
{
    [GeneratedRegex(@"addappid\s*\(\s*(\d+)(?:\s*,\s*(\d+)(?:\s*,\s*[""']([0-9a-fA-F]+)[""'])?)?\s*\)",
        RegexOptions.IgnoreCase)]
    private static partial Regex AddAppIdRegex();

    [GeneratedRegex(@"setManifestid\s*\(\s*(\d+)\s*,\s*[""'](\d+)[""'](?:\s*,\s*\d+)?\s*\)",
        RegexOptions.IgnoreCase)]
    private static partial Regex SetManifestIdRegex();

    public static ParsedLuaScript Parse(string luaText)
    {
        var apps = new List<ParsedLuaAppEntry>();
        var manifests = new List<ParsedLuaManifestEntry>();

        if (string.IsNullOrWhiteSpace(luaText))
            return new ParsedLuaScript(apps, manifests);

        foreach (Match m in AddAppIdRegex().Matches(luaText))
        {
            if (!int.TryParse(m.Groups[1].Value, out var appId) || appId <= 0)
                continue;

            int? flags = m.Groups[2].Success && int.TryParse(m.Groups[2].Value, out var f) ? f : null;
            var key = m.Groups[3].Success ? m.Groups[3].Value.ToLowerInvariant() : null;
            apps.Add(new ParsedLuaAppEntry(appId, flags, key));
        }

        foreach (Match m in SetManifestIdRegex().Matches(luaText))
        {
            if (!int.TryParse(m.Groups[1].Value, out var depotId) || depotId <= 0)
                continue;

            var manifestId = m.Groups[2].Value;
            if (!string.IsNullOrWhiteSpace(manifestId))
                manifests.Add(new ParsedLuaManifestEntry(depotId, manifestId));
        }

        return new ParsedLuaScript(apps, manifests);
    }
}
