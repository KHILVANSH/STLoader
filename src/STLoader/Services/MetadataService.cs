using System.Globalization;
using System.Text.Json;
using STLoader.Models;

namespace STLoader.Services;

/// <summary>
/// Fetches and disk-caches Steam app metadata (release dates, recommendations, Metacritic,
/// header art, trailers, and screenshots) from Steam appdetails.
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
            HeaderImageUrl = data.TryGetProperty("header_image", out var hdrProp) ? hdrProp.GetString() : null,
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

        if (data.TryGetProperty("required_age", out var ageProp))
        {
            if (ageProp.ValueKind == JsonValueKind.Number && ageProp.TryGetInt32(out var ageNum))
                meta.RequiredAge = ageNum;
            else if (ageProp.ValueKind == JsonValueKind.String && int.TryParse(ageProp.GetString(), out var ageStr))
                meta.RequiredAge = ageStr;
        }

        if (data.TryGetProperty("content_descriptors", out var cd))
        {
            if (cd.TryGetProperty("ids", out var cdIds) && cdIds.ValueKind == JsonValueKind.Array)
            {
                foreach (var idElem in cdIds.EnumerateArray())
                {
                    if (idElem.TryGetInt32(out var cid))
                        meta.ContentDescriptorIds.Add(cid);
                }
            }
            if (cd.TryGetProperty("notes", out var notesProp) && notesProp.ValueKind == JsonValueKind.String)
            {
                meta.ContentDescriptorNotes = notesProp.GetString();
            }
        }

        // Check ESRB AO rating if present.
        if (data.TryGetProperty("ratings", out var ratings) && ratings.ValueKind == JsonValueKind.Object &&
            ratings.TryGetProperty("esrb", out var esrb) &&
            esrb.TryGetProperty("rating", out var esrbRating) &&
            string.Equals(esrbRating.GetString(), "ao", StringComparison.OrdinalIgnoreCase))
        {
            meta.IsNsfw = true;
        }

        meta.IsNsfw = NsfwFilterService.IsMetadataNsfw(meta);

        if (data.TryGetProperty("movies", out var movies) && movies.ValueKind == JsonValueKind.Array)
        {
            foreach (var movie in movies.EnumerateArray())
            {
                var trailerUrl = ExtractTrailerStreamUrl(movie);
                if (string.IsNullOrWhiteSpace(trailerUrl))
                    continue;

                var title = movie.TryGetProperty("name", out var mt) ? mt.GetString() ?? "Trailer" : "Trailer";
                var thumb = movie.TryGetProperty("thumbnail", out var th) ? th.GetString() ?? string.Empty : string.Empty;

                meta.MediaItems.Add(new GameMediaItem
                {
                    Kind = MediaItemKind.Video,
                    Title = title,
                    ThumbnailUrl = thumb,
                    MediaUrl = trailerUrl
                });

                if (string.IsNullOrWhiteSpace(meta.TrailerUrl))
                {
                    meta.TrailerUrl = trailerUrl;
                    meta.TrailerTitle = title;
                    meta.TrailerThumbnailUrl = thumb;
                }
            }
        }

        if (data.TryGetProperty("screenshots", out var shots) && shots.ValueKind == JsonValueKind.Array)
        {
            var idx = 1;
            foreach (var shot in shots.EnumerateArray())
            {
                var thumb = shot.TryGetProperty("path_thumbnail", out var tp) ? tp.GetString() : null;
                var full = shot.TryGetProperty("path_full", out var fp) ? fp.GetString() : thumb;
                if (string.IsNullOrWhiteSpace(full)) continue;

                meta.MediaItems.Add(new GameMediaItem
                {
                    Kind = MediaItemKind.Screenshot,
                    Title = $"Screenshot {idx++}",
                    ThumbnailUrl = thumb ?? full,
                    MediaUrl = full
                });
            }
        }

        return meta;
    }

    private static string? ExtractTrailerStreamUrl(JsonElement movie)
    {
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
