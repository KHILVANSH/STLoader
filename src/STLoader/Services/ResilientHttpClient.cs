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
        _handler = customHandler ?? CreateSocketsHandler(
            connectTimeout: TimeSpan.FromSeconds(Math.Clamp(config.ConnectTimeoutSeconds, 5, 60)),
            decompression: DecompressionMethods.GZip | DecompressionMethods.Deflate | DecompressionMethods.Brotli,
            pooledLifetime: TimeSpan.FromMinutes(2));

        _http = new HttpClient(_handler, disposeHandler: false)
        {
            Timeout = TimeSpan.FromSeconds(Math.Clamp(config.RequestTimeoutSeconds, 5, 120))
        };

        if (!string.IsNullOrWhiteSpace(config.UserAgent))
        {
            _http.DefaultRequestHeaders.UserAgent.ParseAdd(config.UserAgent);
        }
    }

    private static SocketsHttpHandler CreateSocketsHandler(
        TimeSpan connectTimeout,
        DecompressionMethods decompression,
        TimeSpan pooledLifetime) =>
        new()
        {
            ConnectTimeout = connectTimeout,
            AutomaticDecompression = decompression,
            PooledConnectionLifetime = pooledLifetime,
            AllowAutoRedirect = true,
            MaxAutomaticRedirections = 10,
            ConnectCallback = ConnectHappyEyeballsAsync
        };

    /// <summary>
    /// Connects using staggered parallel IP racing (RFC 8305 style, IPv4-preferred) so a single
    /// blackholed CDN IP or broken IPv6 route never stalls requests until ConnectTimeout expires.
    /// </summary>
    private static async ValueTask<Stream> ConnectHappyEyeballsAsync(
        SocketsHttpConnectionContext context,
        CancellationToken ct)
    {
        var host = context.DnsEndPoint.Host;
        var port = context.DnsEndPoint.Port;

        IPAddress[] addresses;
        try
        {
            var v4 = await Dns.GetHostAddressesAsync(host, AddressFamily.InterNetwork, ct).ConfigureAwait(false);
            addresses = v4.Length > 0
                ? v4
                : await Dns.GetHostAddressesAsync(host, ct).ConfigureAwait(false);
        }
        catch (Exception) when (!ct.IsCancellationRequested)
        {
            addresses = await Dns.GetHostAddressesAsync(host, ct).ConfigureAwait(false);
        }

        if (addresses.Length == 0)
            throw new SocketException((int)SocketError.HostNotFound);

        if (addresses.Length == 1)
        {
            var single = new Socket(addresses[0].AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            try
            {
                await single.ConnectAsync(addresses[0], port, ct).ConfigureAwait(false);
                return new NetworkStream(single, ownsSocket: true);
            }
            catch
            {
                single.Dispose();
                throw;
            }
        }

        const int staggerMs = 180;
        using var raceCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var pending = new List<Task<Socket>>();
        Exception? lastErr = null;
        Socket? winner = null;
        var nextIdx = 0;

        static async Task<Socket> TryConnectOneAsync(IPAddress addr, int port, CancellationToken token)
        {
            var sock = new Socket(addr.AddressFamily, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            try
            {
                await sock.ConnectAsync(addr, port, token).ConfigureAwait(false);
                return sock;
            }
            catch
            {
                sock.Dispose();
                throw;
            }
        }

        try
        {
            pending.Add(TryConnectOneAsync(addresses[nextIdx++], port, raceCts.Token));

            while (pending.Count > 0)
            {
                Task<Socket> finished;
                if (nextIdx < addresses.Length)
                {
                    var delayTask = Task.Delay(staggerMs, raceCts.Token);
                    var anyTask = await Task.WhenAny([.. pending, delayTask]).ConfigureAwait(false);
                    if (anyTask == delayTask)
                    {
                        if (raceCts.IsCancellationRequested)
                            break;
                        pending.Add(TryConnectOneAsync(addresses[nextIdx++], port, raceCts.Token));
                        continue;
                    }
                    finished = (Task<Socket>)anyTask;
                }
                else
                {
                    finished = await Task.WhenAny(pending).ConfigureAwait(false);
                }

                pending.Remove(finished);
                if (finished.IsCompletedSuccessfully)
                {
                    winner = finished.Result;
                    raceCts.Cancel();
                    break;
                }

                if (finished.Exception is not null)
                    lastErr = finished.Exception.InnerException ?? finished.Exception;

                if (pending.Count == 0 && nextIdx < addresses.Length && !ct.IsCancellationRequested)
                    pending.Add(TryConnectOneAsync(addresses[nextIdx++], port, raceCts.Token));
            }
        }
        finally
        {
            if (winner is null)
                raceCts.Cancel();

            if (pending.Count > 0)
            {
                _ = Task.WhenAll(pending.Select(async t =>
                {
                    try
                    {
                        var extra = await t.ConfigureAwait(false);
                        extra.Dispose();
                    }
                    catch
                    {
                        // Losing sockets are expected to fail or cancel.
                    }
                }));
            }
        }

        if (winner is not null)
            return new NetworkStream(winner, ownsSocket: true);

        ct.ThrowIfCancellationRequested();
        throw lastErr ?? new SocketException((int)SocketError.HostUnreachable);
    }

    /// <summary>
    /// Streams a large file (such as an app release asset or patch archive) directly to disk
    /// with IPv4-first connections, per-chunk inactivity timeouts (45s), HTTP Range resume
    /// on transient disconnects, and live downloaded/total byte progress reporting.
    /// </summary>
    public async Task<(bool Succeeded, int StatusCode, long BytesWritten, string? ErrorMessage)> DownloadToFileAsync(
        string url,
        string destinationPath,
        IProgress<(long DownloadedBytes, long? TotalBytes)>? progress = null,
        CancellationToken ct = default)
    {
        var maxRetries = Math.Clamp(_config.MaxRetries + 1, 1, 5);
        var baseDelay = Math.Clamp(_config.RetryBaseDelayMs, 50, 5000);
        const int stallTimeoutSeconds = 45;

        HttpMessageHandler downloadHandler = _ownsHandler
            ? CreateSocketsHandler(
                connectTimeout: TimeSpan.FromSeconds(25),
                decompression: DecompressionMethods.None,
                pooledLifetime: TimeSpan.FromMinutes(10))
            : _handler;

        using var streamClient = new HttpClient(downloadHandler, disposeHandler: _ownsHandler)
        {
            Timeout = Timeout.InfiniteTimeSpan
        };
        if (!string.IsNullOrWhiteSpace(_config.UserAgent))
            streamClient.DefaultRequestHeaders.UserAgent.ParseAdd(_config.UserAgent);

        var destDir = Path.GetDirectoryName(destinationPath);
        if (!string.IsNullOrEmpty(destDir))
            Directory.CreateDirectory(destDir);

        var partPath = destinationPath + ".part";

        for (var attempt = 0; attempt <= maxRetries; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                var existingBytes = File.Exists(partPath) ? new FileInfo(partPath).Length : 0L;
                using var req = new HttpRequestMessage(HttpMethod.Get, url);
                if (existingBytes > 0)
                    req.Headers.Range = new System.Net.Http.Headers.RangeHeaderValue(existingBytes, null);

                using var connectCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                connectCts.CancelAfter(TimeSpan.FromSeconds(30));

                using var resp = await streamClient.SendAsync(req, HttpCompletionOption.ResponseHeadersRead, connectCts.Token).ConfigureAwait(false);
                var status = (int)resp.StatusCode;

                if (status == 416 && existingBytes > 0)
                {
                    // Range already satisfied (full file is already in .part).
                    File.Move(partPath, destinationPath, overwrite: true);
                    progress?.Report((existingBytes, existingBytes));
                    _logger.Download(url, "HTTP 416 (complete)", existingBytes);
                    return (true, 200, existingBytes, null);
                }

                if (resp.IsSuccessStatusCode)
                {
                    var isResume = resp.StatusCode == HttpStatusCode.PartialContent && existingBytes > 0;
                    var offset = isResume ? existingBytes : 0L;
                    long? totalBytes = null;
                    if (isResume && resp.Content.Headers.ContentRange?.Length is > 0)
                        totalBytes = resp.Content.Headers.ContentRange.Length;
                    else if (resp.Content.Headers.ContentLength is > 0)
                        totalBytes = offset + resp.Content.Headers.ContentLength.Value;

                    long written = offset;
                    await using (var src = await resp.Content.ReadAsStreamAsync(ct).ConfigureAwait(false))
                    await using (var dst = new FileStream(
                        partPath,
                        isResume ? FileMode.Append : FileMode.Create,
                        FileAccess.Write,
                        FileShare.None,
                        32768,
                        useAsync: true))
                    {
                        var buffer = new byte[32768];
                        var lastReportTicks = Stopwatch.GetTimestamp();
                        using var readTimeoutCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
                        while (true)
                        {
                            readTimeoutCts.CancelAfter(TimeSpan.FromSeconds(stallTimeoutSeconds));
                            var read = await src.ReadAsync(buffer, readTimeoutCts.Token).ConfigureAwait(false);
                            if (read == 0)
                                break;

                            await dst.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
                            written += read;
                            if (Stopwatch.GetElapsedTime(lastReportTicks).TotalMilliseconds >= 32.0 ||
                                (totalBytes.HasValue && written >= totalBytes.Value))
                            {
                                lastReportTicks = Stopwatch.GetTimestamp();
                                progress?.Report((written, totalBytes));
                            }
                        }
                    }

                    progress?.Report((written, totalBytes));
                    File.Move(partPath, destinationPath, overwrite: true);
                    _logger.Download(url, $"HTTP {status}{(isResume ? " resumed" : "")}", written);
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
                    return (false, 0, 0, "Download stalled or timed out while connecting to GitHub CDN.");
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

            var delayMs = (int)(baseDelay * Math.Pow(2, attempt)) + Random.Shared.Next(40, 140);
            try
            {
                await Task.Delay(delayMs, ct).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return (false, 0, 0, "Download cancelled.");
            }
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
