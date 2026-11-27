using System.Text.RegularExpressions;
using STLoader.Models;

namespace STLoader.Services;

/// <summary>
/// Identifies adult-only / explicit NSFW games via Steam content descriptors (3, 4),
/// descriptor notes, age ratings, and explicit adult title/query markers.
/// </summary>
public static partial class NsfwFilterService
{
    [GeneratedRegex(@"\b(nsfw|hentai|porn|erotic|erotica|ecchi|18\+|adult\s*only|uncensored|lewd|succubus|milf|waifu|sex\s*with|furry\s*hitler|stripper|brothel|nudity)\b",
        RegexOptions.IgnoreCase)]
    private static partial Regex ExplicitKeywordRegex();

    [GeneratedRegex(@"\b(sexual\s+content|sexual\s+scenes|sexual\s+dialog|sexual\s+interactions|frequent\s+nudity|female\s+nudity|male\s+genitalia|adult\s+content|adult\s+entertainment|erotic\s+dialogue|nsfw|hentai|pornographic)\b",
        RegexOptions.IgnoreCase)]
    private static partial Regex DescriptorNotesNsfwRegex();

    public static bool IsQueryExplicitlyNsfw(string? rawQuery) =>
        !string.IsNullOrWhiteSpace(rawQuery) && ExplicitKeywordRegex().IsMatch(rawQuery);

    public static bool IsGameNsfw(GameResult game, GameMetadata? meta = null)
    {
        if (game.IsNsfw) return true;
        if (meta is not null && IsMetadataNsfw(meta)) return true;
        return ExplicitKeywordRegex().IsMatch(game.Title);
    }

    public static bool IsMetadataNsfw(GameMetadata meta)
    {
        if (meta.IsNsfw) return true;
        if (IsDescriptorNsfw(meta.ContentDescriptorIds)) return true;
        if (!string.IsNullOrWhiteSpace(meta.ContentDescriptorNotes) &&
            DescriptorNotesNsfwRegex().IsMatch(meta.ContentDescriptorNotes))
            return true;

        return false;
    }

    public static bool IsDescriptorNsfw(IEnumerable<int>? descriptorIds)
    {
        if (descriptorIds is null) return false;
        // Steam content descriptor 3 = Adult Only Sexual Content, 4 = Frequent Nudity or Sexual Content
        return descriptorIds.Any(id => id is 3 or 4);
    }
}
