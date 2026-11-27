using System.IO;
using System.Windows.Media.Imaging;
using STLoader.Models;

namespace STLoader.Services;

/// <summary>
/// Loads and disk-caches 2:3 Steam vertical poster images without blocking the UI thread.
/// Returns null gracefully if missing or offline so the UI renders its neutral placeholder.
/// </summary>
public sealed class PosterService
{
    private readonly AppConfig _config;
    private readonly CacheService _cache;
    private readonly ResilientHttpClient _http;
    private readonly SemaphoreSlim _concurrency = new(6, 6);

    public PosterService(AppConfig config, CacheService cache, ResilientHttpClient http)
    {
        _config = config;
        _cache = cache;
        _http = http;
    }

    public async Task<BitmapImage?> GetPosterAsync(int appId, CancellationToken ct = default)
    {
        var cached = _cache.TryReadPoster(appId);
        if (cached is not null)
        {
            return DecodeBitmap(cached);
        }

        await _concurrency.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            // Re-check after semaphore wait.
            cached = _cache.TryReadPoster(appId);
            if (cached is not null)
                return DecodeBitmap(cached);

            var primaryUrl = _config.SourceUrls.PosterPrimary.Replace("{appId}", appId.ToString());
            var res = await _http.GetAsync(primaryUrl, ct).ConfigureAwait(false);

            if (!res.Success || res.Bytes is null || res.Bytes.Length < 256)
            {
                var fallbackUrl = _config.SourceUrls.PosterFallback.Replace("{appId}", appId.ToString());
                res = await _http.GetAsync(fallbackUrl, ct).ConfigureAwait(false);
            }

            if (!res.Success || res.Bytes is null || res.Bytes.Length < 256)
                return null;

            var bmp = DecodeBitmap(res.Bytes);
            if (bmp is not null)
            {
                _cache.SavePoster(appId, res.Bytes);
            }
            return bmp;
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

    private static BitmapImage? DecodeBitmap(byte[] bytes)
    {
        try
        {
            using var ms = new MemoryStream(bytes, writable: false);
            var bitmap = new BitmapImage();
            bitmap.BeginInit();
            bitmap.CacheOption = BitmapCacheOption.OnLoad;
            bitmap.CreateOptions = BitmapCreateOptions.IgnoreColorProfile;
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
