using System.Text;
using System.Text.RegularExpressions;
using STLoader.Models;

namespace STLoader.Services;

/// <summary>
/// Strips query junk, normalizes game titles, extracts AppIDs, and scores exact vs fuzzy matches.
/// </summary>
public static partial class TitleNormalizer
{
    private static readonly HashSet<string> NoiseTokens = new(StringComparer.OrdinalIgnoreCase)
    {
        "goty", "edition", "complete", "definitive", "enhanced", "remastered",
        "deluxe", "ultimate", "standard", "directors", "cut", "hd", "remake",
        "steam", "game", "the", "a", "an", "and", "of"
    };

    [GeneratedRegex(@"https?://(?:store\.steampowered\.com|steamdb\.info)/app/(\d+)", RegexOptions.IgnoreCase)]
    private static partial Regex SteamAppUrlRegex();

    [GeneratedRegex(@"^\s*(?:app\s*id\s*[:#]?\s*)?(\d{2,8})\s*$", RegexOptions.IgnoreCase)]
    private static partial Regex PureAppIdRegex();

    [GeneratedRegex(@"[™®©℠]+")]
    private static partial Regex TrademarkRegex();

    [GeneratedRegex(@"[^a-zA-Z0-9\s]")]
    private static partial Regex NonAlnumRegex();

    [GeneratedRegex(@"\s+")]
    private static partial Regex MultiSpaceRegex();

    /// <summary>
    /// Extracts an explicit Steam AppID if the query is a numeric ID or a Steam/SteamDB URL.
    /// </summary>
    public static int? TryExtractAppId(string? query)
    {
        if (string.IsNullOrWhiteSpace(query))
            return null;

        var urlMatch = SteamAppUrlRegex().Match(query);
        if (urlMatch.Success && int.TryParse(urlMatch.Groups[1].Value, out var urlAppId) && urlAppId > 0)
            return urlAppId;

        var pureMatch = PureAppIdRegex().Match(query);
        if (pureMatch.Success && int.TryParse(pureMatch.Groups[1].Value, out var pureAppId) && pureAppId > 0)
            return pureAppId;

        return null;
    }

    /// <summary>
    /// Cleans user input by removing URL wrappers, trademark symbols, stray punctuation, and excess whitespace.
    /// </summary>
    public static string CleanSearchQuery(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
            return string.Empty;

        var appId = TryExtractAppId(raw);
        if (appId.HasValue)
            return appId.Value.ToString();

        var cleaned = TrademarkRegex().Replace(raw, " ");
        cleaned = cleaned.Replace(':', ' ').Replace('-', ' ').Replace('_', ' ');
        cleaned = NonAlnumRegex().Replace(cleaned, " ");
        cleaned = MultiSpaceRegex().Replace(cleaned, " ").Trim();
        return cleaned;
    }

    /// <summary>
    /// Produces a normalized title suitable for matching and deduplication.
    /// </summary>
    public static string NormalizeTitle(string? title)
    {
        if (string.IsNullOrWhiteSpace(title))
            return string.Empty;

        var s = TrademarkRegex().Replace(title, " ").Normalize(NormalizationForm.FormKD);
        var sb = new StringBuilder(s.Length);
        foreach (var ch in s)
        {
            var cat = System.Globalization.CharUnicodeInfo.GetUnicodeCategory(ch);
            if (cat == System.Globalization.UnicodeCategory.NonSpacingMark)
                continue;

            sb.Append(char.IsLetterOrDigit(ch) ? char.ToLowerInvariant(ch) : ' ');
        }

        return MultiSpaceRegex().Replace(sb.ToString(), " ").Trim();
    }

    /// <summary>
    /// Computes match classification and ranking score (exact AppID > exact title > prefix > substring > fuzzy).
    /// </summary>
    public static (MatchKind Kind, int Score) ScoreMatch(string rawQuery, int candidateAppId, string candidateTitle)
    {
        var queryAppId = TryExtractAppId(rawQuery);
        if (queryAppId.HasValue)
        {
            if (queryAppId.Value == candidateAppId)
                return (MatchKind.ExactAppId, 10000);

            if (candidateAppId.ToString().StartsWith(queryAppId.Value.ToString(), StringComparison.Ordinal))
                return (MatchKind.Fuzzy, 400);
        }

        var normQuery = NormalizeTitle(CleanSearchQuery(rawQuery));
        var normTitle = NormalizeTitle(candidateTitle);

        if (string.IsNullOrEmpty(normQuery) || string.IsNullOrEmpty(normTitle))
            return (MatchKind.Fuzzy, 0);

        if (normTitle == normQuery)
            return (MatchKind.ExactTitle, 9000);

        if (normTitle.StartsWith(normQuery, StringComparison.Ordinal))
            return (MatchKind.PrefixTitle, 7500 - Math.Min(500, normTitle.Length - normQuery.Length));

        if (normTitle.Contains(normQuery, StringComparison.Ordinal))
            return (MatchKind.SubstringTitle, 6000 - Math.Min(500, normTitle.IndexOf(normQuery, StringComparison.Ordinal) * 10));

        var queryTokens = TokenizeSignificant(normQuery);
        var titleTokens = TokenizeSignificant(normTitle);

        if (queryTokens.Count > 0 && titleTokens.Count > 0)
        {
            var overlap = queryTokens.Count(qt => titleTokens.Any(tt =>
                tt.Equals(qt, StringComparison.Ordinal) ||
                tt.StartsWith(qt, StringComparison.Ordinal) ||
                LevenshteinDistance(qt, tt) <= (qt.Length >= 5 ? 2 : 1)));

            if (overlap > 0)
            {
                var ratio = (double)overlap / queryTokens.Count;
                var score = (int)(ratio * 4000) + overlap * 100 - Math.Abs(titleTokens.Count - queryTokens.Count) * 15;
                return (MatchKind.Fuzzy, Math.Max(100, score));
            }
        }

        var dist = LevenshteinDistance(normQuery, normTitle);
        var maxLen = Math.Max(normQuery.Length, normTitle.Length);
        var similarity = 1.0 - (double)dist / maxLen;
        return (MatchKind.Fuzzy, Math.Max(0, (int)(similarity * 2000)));
    }

    private static List<string> TokenizeSignificant(string normalized)
    {
        var parts = normalized.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        var significant = parts.Where(p => !NoiseTokens.Contains(p)).ToList();
        return significant.Count > 0 ? significant : [.. parts];
    }

    public static int LevenshteinDistance(string a, string b)
    {
        if (a.Length == 0) return b.Length;
        if (b.Length == 0) return a.Length;

        var prev = new int[b.Length + 1];
        var curr = new int[b.Length + 1];
        for (var j = 0; j <= b.Length; j++) prev[j] = j;

        for (var i = 1; i <= a.Length; i++)
        {
            curr[0] = i;
            for (var j = 1; j <= b.Length; j++)
            {
                var cost = a[i - 1] == b[j - 1] ? 0 : 1;
                curr[j] = Math.Min(Math.Min(curr[j - 1] + 1, prev[j] + 1), prev[j - 1] + cost);
            }
            (prev, curr) = (curr, prev);
        }

        return prev[b.Length];
    }
}
