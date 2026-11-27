using System.Globalization;
using System.Text.Json;
using STLoader.Models;

namespace STLoader.Services;

/// <summary>
/// Fetches and disk-caches Steam app metadata (release dates, recommendations, Metacritic,
/// and trailer video URLs) from Steam appdetails.
/// </summary>
public sealed class MetadataService
{
    private readonly AppConfig _config;
    private readonly CacheService _cache;
    private readonly ResilientHttpClient _http;
    private readonly AppLogger _logger;

    public MetadataService(AppConfig config, CacheService cache, ResilientHttpClient http, AppLogger logger)
    {
        _config = config;
        _cache = cache;
        _http = http;
        _logger = logger;
    }

    public async Task<GameMetadata?> GetMetadataAsync(int appId, CancellationToken ct = default)
    {
        var cached = _cache.TryGetMetadata(appId, _config.MetadataCacheTtlMinutes);
        if (cached is not null)
            return cached;

        var url = _config.SourceUrls.SteamAppDetails.Replace("{appId}", appId.ToString());
        var res = await _http.GetAsync(url, ct).ConfigureAwait(false);
        if (!res.Success || res.Bytes is null)
        {
            return _cache.TryGetMetadata(appId, _config.MetadataCacheTtlMinutes, allowStale: true);
        }

        try
        {
            var meta = ParseAppDetailsMetadata(appId, res.Bytes);
            if (meta is not null)
            {
                _cache.SaveMetadata(meta);
                return meta;
            }
        }
        catch (Exception ex)
        {
            _logger.Warn("METADATA", $"Failed parsing appdetails for {appId}: {ex.Message}");
        }

        return _cache.TryGetMetadata(appId, _config.MetadataCacheTtlMinutes, allowStale: true);
    }

    public static GameMetadata? ParseAppDetailsMetadata(int appId, byte[] jsonBytes)
    {
        using var doc = JsonDocument.Parse(jsonBytes);
        if (!doc.RootElement.TryGetProperty(appId.ToString(), out var appNode))
            return null;

        if (!appNode.TryGetProperty("success", out var successProp) || !successProp.GetBoolean())
            return null;

        if (!appNode.TryGetProperty("data", out var data))
            return null;

        var meta = new GameMetadata
        {
            AppId = appId,
            Title = data.TryGetProperty("name", out var nameProp) ? nameProp.GetString() : null,
            FetchedAtUtc = DateTimeOffset.UtcNow
        };

        if (data.TryGetProperty("recommendations", out var recs) &&
            recs.TryGetProperty("total", out var recTotal) &&
            recTotal.TryGetInt32(out var recCount))
        {
            meta.RecommendationsCount = recCount;
        }

        if (data.TryGetProperty("metacritic", out var mc) &&
            mc.TryGetProperty("score", out var mcScore) &&
            mcScore.TryGetInt32(out var score))
        {
            meta.MetacriticScore = score;
        }

        if (data.TryGetProperty("release_date", out var rd) &&
            rd.TryGetProperty("date", out var rdTextProp))
        {
            var rdText = rdTextProp.GetString();
            meta.ReleaseDateText = rdText;
            meta.ReleaseDateUtc = TryParseSteamDate(rdText);
        }

        if (data.TryGetProperty("movies", out var movies) && movies.ValueKind == JsonValueKind.Array)
        {
            foreach (var movie in movies.EnumerateArray())
            {
                var trailerUrl = ExtractTrailerStreamUrl(movie);
                if (string.IsNullOrWhiteSpace(trailerUrl))
                    continue;

                meta.TrailerUrl = trailerUrl;
                meta.TrailerTitle = movie.TryGetProperty("name", out var mt) ? mt.GetString() : null;
                meta.TrailerThumbnailUrl = movie.TryGetProperty("thumbnail", out var thumb) ? thumb.GetString() : null;
                break;
            }
        }

        return meta;
    }

    private static string? ExtractTrailerStreamUrl(JsonElement movie)
    {
        // Prefer direct MP4 if Steam returns legacy mp4 object, then HLS H264 (.m3u8) supported by MediaElement on Windows.
        if (movie.TryGetProperty("mp4", out var mp4) && mp4.ValueKind == JsonValueKind.Object)
        {
            if (mp4.TryGetProperty("480", out var p480) && !string.IsNullOrWhiteSpace(p480.GetString()))
                return p480.GetString();
            if (mp4.TryGetProperty("max", out var pMax) && !string.IsNullOrWhiteSpace(pMax.GetString()))
                return pMax.GetString();
        }

        if (movie.TryGetProperty("hls_h264", out var hls) && !string.IsNullOrWhiteSpace(hls.GetString()))
            return hls.GetString();

        if (movie.TryGetProperty("webm", out var webm) && webm.ValueKind == JsonValueKind.Object)
        {
            if (webm.TryGetProperty("480", out var w480) && !string.IsNullOrWhiteSpace(w480.GetString()))
                return w480.GetString();
        }

        return null;
    }

    public static DateTimeOffset? TryParseSteamDate(string? dateText)
    {
        if (string.IsNullOrWhiteSpace(dateText))
            return null;

        string[] formats =
        [
            "d MMM, yyyy",
            "dd MMM, yyyy",
            "MMM d, yyyy",
            "MMM dd, yyyy",
            "d MMMM, yyyy",
            "MMMM d, yyyy",
            "MMM yyyy",
            "yyyy"
        ];

        if (DateTimeOffset.TryParseExact(
            dateText.Trim(),
            formats,
            CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AllowWhiteSpaces,
            out var exact))
        {
            return exact;
        }

        return DateTimeOffset.TryParse(dateText, CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal, out var parsed)
            ? parsed
            : null;
    }
}
