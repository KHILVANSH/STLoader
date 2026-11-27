using System.IO;
using System.IO.Compression;
using System.Text;
using STLoader.Models;

namespace STLoader.Services;

/// <summary>
/// Validates downloaded artifacts before caching or writing to Steam directories.
/// Checks non-zero size, expected extension, and format/header sanity.
/// </summary>
public static class ArtifactValidator
{
    // Steam depot manifest protobuf payload magic: 0x71F617D0 (little-endian: D0 17 F6 71)
    private static readonly byte[] SteamManifestMagic = [0xD0, 0x17, 0xF6, 0x71];
    // Legacy Steam manifest magic: 0x16349781 (little-endian: 81 97 34 16)
    private static readonly byte[] LegacyManifestMagic = [0x81, 0x97, 0x34, 0x16];
    // ZIP local file header magic: PK\x03\x04
    private static readonly byte[] ZipMagic = [0x50, 0x4B, 0x03, 0x04];

    public static ArtifactKind? ClassifyExtension(string fileName)
    {
        var ext = Path.GetExtension(fileName).ToLowerInvariant();
        return ext switch
        {
            ".lua" => ArtifactKind.Lua,
            ".manifest" => ArtifactKind.Manifest,
            ".vdf" => ArtifactKind.KeyVdf,
            ".acf" => ArtifactKind.Acf,
            _ => null
        };
    }

    public static ValidationResult Validate(string fileName, byte[]? data)
    {
        if (data is null || data.Length == 0)
            return new ValidationResult(false, $"{fileName}: empty payload (0 bytes).");

        var ext = Path.GetExtension(fileName).ToLowerInvariant();
        return ext switch
        {
            ".lua" => ValidateLua(fileName, data),
            ".manifest" => ValidateManifest(fileName, data),
            ".zip" => ValidateZip(fileName, data),
            ".vdf" => ValidateVdfOrAcf(fileName, data, isAcf: false),
            ".acf" => ValidateVdfOrAcf(fileName, data, isAcf: true),
            _ => new ValidationResult(false, $"{fileName}: unsupported extension '{ext}'.")
        };
    }

    private static ValidationResult ValidateLua(string fileName, byte[] data)
    {
        if (data.Length < 10)
            return new ValidationResult(false, $"{fileName}: lua payload too small ({data.Length} bytes).");

        if (ContainsNullBytes(data))
            return new ValidationResult(false, $"{fileName}: binary null bytes detected in lua file.");

        var text = Encoding.UTF8.GetString(data).TrimStart('\uFEFF', ' ', '\t', '\r', '\n');
        if (LooksLikeHtmlOrJsonError(text))
            return new ValidationResult(false, $"{fileName}: response looks like HTML/JSON error instead of Lua.");

        var lower = text.ToLowerInvariant();
        if (!lower.Contains("addappid(") && !lower.Contains("setmanifestid(") && !lower.Contains("addtoken("))
            return new ValidationResult(false, $"{fileName}: missing SteamTools directives (addappid/setManifestid).");

        return new ValidationResult(true, "Valid SteamTools Lua script.");
    }

    private static ValidationResult ValidateManifest(string fileName, byte[] data)
    {
        if (data.Length < 16)
            return new ValidationResult(false, $"{fileName}: manifest payload too small ({data.Length} bytes).");

        // Reject HTML/JSON/text error pages masquerading as .manifest.
        var headText = Encoding.UTF8.GetString(data, 0, Math.Min(64, data.Length)).TrimStart();
        if (LooksLikeHtmlOrJsonError(headText))
            return new ValidationResult(false, $"{fileName}: response is HTML/JSON error instead of binary manifest.");

        if (StartsWith(data, ZipMagic))
            return new ValidationResult(false, $"{fileName}: payload is a ZIP archive, not an unpacked .manifest.");

        if (StartsWith(data, SteamManifestMagic) || StartsWith(data, LegacyManifestMagic))
            return new ValidationResult(true, "Valid Steam depot manifest header.");

        return new ValidationResult(false,
            $"{fileName}: invalid manifest magic header (got 0x{Convert.ToHexString(data, 0, Math.Min(4, data.Length))}, expected D017F671).");
    }

    private static ValidationResult ValidateZip(string fileName, byte[] data)
    {
        if (data.Length < 22 || !StartsWith(data, ZipMagic))
            return new ValidationResult(false, $"{fileName}: missing ZIP PK header.");

        try
        {
            using var ms = new MemoryStream(data, writable: false);
            using var archive = new ZipArchive(ms, ZipArchiveMode.Read);
            var hasArtifact = archive.Entries.Any(e =>
                e.Length > 0 &&
                (e.FullName.EndsWith(".lua", StringComparison.OrdinalIgnoreCase) ||
                 e.FullName.EndsWith(".manifest", StringComparison.OrdinalIgnoreCase)));

            return hasArtifact
                ? new ValidationResult(true, $"Valid ZIP archive ({archive.Entries.Count} entries).")
                : new ValidationResult(false, $"{fileName}: ZIP contains no .lua or .manifest artifacts.");
        }
        catch (Exception ex)
        {
            return new ValidationResult(false, $"{fileName}: corrupt ZIP archive ({ex.Message}).");
        }
    }

    private static ValidationResult ValidateVdfOrAcf(string fileName, byte[] data, bool isAcf)
    {
        if (data.Length < 10)
            return new ValidationResult(false, $"{fileName}: file too small ({data.Length} bytes).");

        var text = Encoding.UTF8.GetString(data).TrimStart();
        if (LooksLikeHtmlOrJsonError(text))
            return new ValidationResult(false, $"{fileName}: response looks like HTML/JSON error.");

        if (isAcf && !text.Contains("AppState", StringComparison.OrdinalIgnoreCase))
            return new ValidationResult(false, $"{fileName}: ACF missing AppState header.");

        if (!isAcf && !text.Contains('{'))
            return new ValidationResult(false, $"{fileName}: VDF missing brace block.");

        return new ValidationResult(true, "Valid VDF/ACF file.");
    }

    private static bool StartsWith(byte[] data, byte[] prefix)
    {
        if (data.Length < prefix.Length) return false;
        for (var i = 0; i < prefix.Length; i++)
        {
            if (data[i] != prefix[i]) return false;
        }
        return true;
    }

    private static bool ContainsNullBytes(byte[] data) =>
        Array.IndexOf(data, (byte)0) >= 0;

    private static bool LooksLikeHtmlOrJsonError(string text)
    {
        var t = text.TrimStart();
        return t.StartsWith("<!DOCTYPE", StringComparison.OrdinalIgnoreCase)
            || t.StartsWith("<html", StringComparison.OrdinalIgnoreCase)
            || t.StartsWith("<head", StringComparison.OrdinalIgnoreCase)
            || t.StartsWith("{", StringComparison.Ordinal);
    }
}
