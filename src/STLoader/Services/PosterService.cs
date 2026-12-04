using System.IO;
using System.Windows.Media.Imaging;
using STLoader.Models;

namespace STLoader.Services;

/// <summary>
/// Loads and disk-caches Steam game artwork without blocking the UI thread.
/// Tries vertical 2:3 library posters first, then hashed/header/tiny fallbacks so games
/// without legacy library_600x900 assets still render artwork cleanly.
/// </summary>
public sealed class PosterService
{
    private readonly AppConfig _config;
    private readonly CacheService _cache;
    private readonly ResilientHttpClient _http;
    private readonly SemaphoreSlim _concurrency = new(4, 4);

    public PosterService(AppConfig config, CacheService cache, ResilientHttpClient http)
    {
        _config = config;
        _cache = cache;
        _http = http;
    }

    public async Task<BitmapImage?> GetPosterAsync(GameResult game, CancellationToken ct = default, int decodePixelWidth = 180)
    {
        var cached = _cache.TryReadPoster(game.AppId);
        if (cached is not null)
        {
            return DecodeBitmap(cached, decodePixelWidth);
        }

        await _concurrency.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            cached = _cache.TryReadPoster(game.AppId);
            if (cached is not null)
                return DecodeBitmap(cached, decodePixelWidth);

            var candidates = new List<string?>
            {
                string.IsNullOrWhiteSpace(game.PosterUrl)
                    ? _config.SourceUrls.PosterPrimary.Replace("{appId}", game.AppId.ToString())
                    : game.PosterUrl,
                game.FallbackPosterUrl ?? _config.SourceUrls.PosterFallback.Replace("{appId}", game.AppId.ToString()),
                game.HeaderImageUrl,
                $"https://shared.fastly.steamstatic.com/store_item_assets/steam/apps/{game.AppId}/header.jpg",
                game.StoreTinyImageUrl
            };

            foreach (var url in candidates.Where(u => !string.IsNullOrWhiteSpace(u)).Distinct(StringComparer.OrdinalIgnoreCase))
            {
                ct.ThrowIfCancellationRequested();
                var res = await _http.GetAsync(url!, ct).ConfigureAwait(false);
                if (!res.Success || res.Bytes is null || res.Bytes.Length < 256)
                    continue;

                var bmp = DecodeBitmap(res.Bytes, decodePixelWidth);
                if (bmp is not null)
                {
                    _cache.SavePoster(game.AppId, res.Bytes);
                    return bmp;
                }
            }

            return null;
        }
        catch
        {
            return null;
        }
        finally
        {
            _concurrency.Release();
        }
    }

    private static BitmapImage? DecodeBitmap(byte[] bytes, int decodePixelWidth)
    {
        try
        {
            using var ms = new MemoryStream(bytes, writable: false);
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
            if (decodePixelWidth > 0)
                bitmap.DecodePixelWidth = decodePixelWidth;
            bitmap.StreamSource = ms;
            bitmap.EndInit();
            bitmap.Freeze();
            return bitmap;
        }
        catch
        {
            return null;
        }
    }
}
