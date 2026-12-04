using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using STLoader.Models;

namespace STLoader.Services;

public enum NetworkFailureKind
{
    None,
    Cancelled,
    Timeout,
    OfflineOrBlocked,
    HttpError
}

public sealed record HttpFetchResult(
    bool Success,
    int StatusCode,
    byte[]? Bytes,
    string? ContentType,
    NetworkFailureKind FailureKind,
    string? ErrorMessage)
{
    public string AsUtf8String() =>
        Bytes is null ? string.Empty : System.Text.Encoding.UTF8.GetString(Bytes);
}

/// <summary>
/// HTTP client wrapper with configurable timeouts, exponential backoff retries,
/// and graceful offline/firewall error reporting.
/// </summary>
public sealed class ResilientHttpClient : IDisposable
{
    private readonly HttpClient _http;
    private readonly HttpMessageHandler _handler;
    private readonly bool _ownsHandler;
    private readonly AppConfig _config;
    private readonly AppLogger _logger;

    public ResilientHttpClient(AppConfig config, AppLogger logger, HttpMessageHandler? customHandler = null)
    {
        _config = config;
        _logger = logger;

        _ownsHandler = customHandler is null;
        _handler = customHandler ?? new SocketsHttpHandler
        {
            ConnectTimeout = TimeSpan.FromSeconds(Math.Clamp(config.ConnectTimeoutSeconds, 1, 60)),
            AutomaticDecompression = DecompressionMethods.GZip | DecompressionMethods.Deflate | DecompressionMethods.Brotli,
            PooledConnectionLifetime = TimeSpan.FromMinutes(2)
        };

        _http = new HttpClient(_handler, disposeHandler: false)
        {
            Timeout = TimeSpan.FromSeconds(Math.Clamp(config.RequestTimeoutSeconds, 2, 120))
        };

        if (!string.IsNullOrWhiteSpace(config.UserAgent))
        {
            _http.DefaultRequestHeaders.UserAgent.ParseAdd(config.UserAgent);
        }
    }

    /// <summary>
    /// Streams a large file (such as an app release asset or patch archive) directly to disk
    /// using an extended transfer timeout and reporting downloaded/total byte progress.
    /// </summary>
    public async Task<(bool Succeeded, int StatusCode, long BytesWritten, string? ErrorMessage)> DownloadToFileAsync(
        string url,
        string destinationPath,
        IProgress<(long DownloadedBytes, long? TotalBytes)>? progress = null,
        CancellationToken ct = default)
    {
        var maxRetries = Math.Clamp(_config.MaxRetries, 0, 5);
        var baseDelay = Math.Clamp(_config.RetryBaseDelayMs, 50, 5000);

        using var streamClient = new HttpClient(_handler, disposeHandler: false)
        {
            Timeout = TimeSpan.FromMinutes(10)
        };
        if (!string.IsNullOrWhiteSpace(_config.UserAgent))
            streamClient.DefaultRequestHeaders.UserAgent.ParseAdd(_config.UserAgent);

        for (var attempt = 0; attempt <= maxRetries; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                using var req = new HttpRequestMessage(HttpMethod.Get, url);
                using var resp = await streamClient.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
                var status = (int)resp.StatusCode;

                if (resp.IsSuccessStatusCode)
                {
                    var totalBytes = resp.Content.Headers.ContentLength;
                    var destDir = Path.GetDirectoryName(destinationPath);
                    if (!string.IsNullOrEmpty(destDir))
                        Directory.CreateDirectory(destDir);

                    var partPath = destinationPath + ".part";
                    long written = 0;
                    await using (var src = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false))
                    await using (var dst = new FileStream(partPath, FileMode.Create, FileAccess.Write, FileShare.None, 32768, useAsync: true))
                    {
                        var buffer = new byte[32768];
                        var lastReportTicks = Stopwatch.GetTimestamp();
                        int read;
                        while ((read = await src.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
                        {
                            await dst.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                            written += read;
                            if (Stopwatch.GetElapsedTime(lastReportTicks).TotalMilliseconds >= 16.0 ||
                                (totalBytes.HasValue && written >= totalBytes.Value))
                            {
                                lastReportTicks = Stopwatch.GetTimestamp();
                                progress?.Report((written, totalBytes));
                            }
                        }
                    }

                    progress?.Report((written, totalBytes));
                    File.Move(partPath, destinationPath, overwrite: true);
                    _logger.Download(url, $"HTTP {status}", written);
                    return (true, status, written, null);
                }

                var shouldRetry = status is 408 or 429 or >= 500;
                if (!shouldRetry || attempt == maxRetries)
                {
                    _logger.Download(url, $"HTTP {status}", 0);
                    return (false, status, 0, $"HTTP {status} ({resp.ReasonPhrase})");
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return (false, 0, 0, "Download cancelled.");
            }
            catch (OperationCanceledException ex)
            {
                if (attempt == maxRetries)
                {
                    _logger.Warn("HTTP", $"Stream timeout for {url}: {ex.Message}");
                    return (false, 0, 0, "Download timed out.");
                }
            }
            catch (HttpRequestException ex)
            {
                var failureKind = IsBlockedOrOffline(ex)
                    ? NetworkFailureKind.OfflineOrBlocked
                    : NetworkFailureKind.HttpError;
                if (attempt == maxRetries)
                {
                    _logger.Warn("HTTP", $"{failureKind} stream for {url}: {ex.Message}");
                    return (false, 0, 0, ex.Message);
                }
            }
            catch (Exception ex)
            {
                _logger.Error("HTTP", $"Unexpected stream download error for {url}: {ex.Message}");
                return (false, 0, 0, ex.Message);
            }

            var delayMs = (int)(baseDelay * Math.Pow(2, attempt)) + Random.Shared.Next(30, 120);
            await Task.Delay(delayMs, ct).ConfigureAwait(false);
        }

        return (false, 0, 0, "All download retry attempts exhausted.");
    }

    public Task<HttpFetchResult> GetAsync(string url, CancellationToken ct = default) =>
        SendWithRetryAsync(() => new HttpRequestMessage(HttpMethod.Get, url), url, logTransfer: true, ct);

    public Task<HttpFetchResult> HeadAsync(string url, CancellationToken ct = default) =>
        SendWithRetryAsync(() => new HttpRequestMessage(HttpMethod.Head, url), url, logTransfer: false, ct);

    public Task<HttpFetchResult> PostFormAsync(string url, Dictionary<string, string> formFields, CancellationToken ct = default) =>
        SendWithRetryAsync(() => new HttpRequestMessage(HttpMethod.Post, url)
        {
            Content = new FormUrlEncodedContent(formFields)
        }, url, logTransfer: true, ct);

    private async Task<HttpFetchResult> SendWithRetryAsync(
        Func<HttpRequestMessage> requestFactory,
        string url,
        bool logTransfer,
        CancellationToken ct)
    {
        var maxRetries = Math.Clamp(_config.MaxRetries, 0, 5);
        var baseDelay = Math.Clamp(_config.RetryBaseDelayMs, 50, 5000);

        for (var attempt = 0; attempt <= maxRetries; attempt++)
        {
            ct.ThrowIfCancellationRequested();

            try
            {
                using var req = requestFactory();
                if (req.RequestUri?.Host.EndsWith("steampowered.com", StringComparison.OrdinalIgnoreCase) == true &&
                    !req.Headers.Contains("Cookie"))
                {
                    req.Headers.TryAddWithoutValidation("Cookie",
                        "wants_mature_content=1; birthtime=631152001; lastagecheckage=1-0-1990; mature_content=1");
                }
                using var resp = await _http.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, ct).ConfigureAwait(false);
                var status = (int)resp.StatusCode;
                var contentType = resp.Content.Headers.ContentType?.MediaType;

                if (resp.IsSuccessStatusCode)
                {
                    var bytes = req.Method == HttpMethod.Head
                        ? []
                        : await resp.Content.ReadAsByteArrayAsync(ct).ConfigureAwait(false);

                    if (logTransfer)
                        _logger.Download(url, $"HTTP {status}", bytes.Length);

                    return new HttpFetchResult(true, status, bytes, contentType, NetworkFailureKind.None, null);
                }

                var shouldRetry = status is 408 or 429 or >= 500;
                if (!shouldRetry || attempt == maxRetries)
                {
                    if (logTransfer)
                        _logger.Download(url, $"HTTP {status}", 0);

                    return new HttpFetchResult(
                        false,
                        status,
                        null,
                        contentType,
                        NetworkFailureKind.HttpError,
                        $"HTTP {status} ({resp.ReasonPhrase})");
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return new HttpFetchResult(false, 0, null, null, NetworkFailureKind.Cancelled, "Request cancelled.");
            }
            catch (OperationCanceledException ex)
            {
                if (attempt == maxRetries)
                {
                    _logger.Warn("HTTP", $"Timeout for {url}: {ex.Message}");
                    return new HttpFetchResult(false, 0, null, null, NetworkFailureKind.Timeout, "Connection timed out.");
                }
            }
            catch (HttpRequestException ex)
            {
                var failureKind = IsBlockedOrOffline(ex)
                    ? NetworkFailureKind.OfflineOrBlocked
                    : NetworkFailureKind.HttpError;

                if (attempt == maxRetries)
                {
                    _logger.Warn("HTTP", $"{failureKind} for {url}: {ex.Message}");
                    var friendly = failureKind == NetworkFailureKind.OfflineOrBlocked
                        ? $"Network unreachable or firewall blocked ({ex.Message})"
                        : ex.Message;

                    return new HttpFetchResult(false, 0, null, null, failureKind, friendly);
                }
            }
            catch (Exception ex)
            {
                _logger.Error("HTTP", $"Unexpected HTTP error for {url}: {ex.Message}");
                return new HttpFetchResult(false, 0, null, null, NetworkFailureKind.OfflineOrBlocked, ex.Message);
            }

            // Exponential backoff with small deterministic jitter.
            var delayMs = (int)(baseDelay * Math.Pow(2, attempt)) + Random.Shared.Next(30, 120);
            try
            {
                await Task.Delay(delayMs, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return new HttpFetchResult(false, 0, null, null, NetworkFailureKind.Cancelled, "Request cancelled.");
            }
        }

        return new HttpFetchResult(false, 0, null, null, NetworkFailureKind.OfflineOrBlocked, "All retry attempts exhausted.");
    }

    private static bool IsBlockedOrOffline(HttpRequestException ex)
    {
        if (ex.InnerException is SocketException sock)
        {
            return sock.SocketErrorCode is
                SocketError.AccessDenied or
                SocketError.ConnectionRefused or
                SocketError.HostNotFound or
                SocketError.HostUnreachable or
                SocketError.NetworkDown or
                SocketError.NetworkUnreachable or
                SocketError.TimedOut or
                SocketError.TryAgain;
        }

        return true;
    }

    public void Dispose()
    {
        _http.Dispose();
        if (_ownsHandler)
            _handler.Dispose();
    }
}
