using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using STLoader.Models;

namespace STLoader.Services;

public sealed record FeedbackSubmissionResult(bool Succeeded, string Message, string? IssueUrl = null, bool QueuedOffline = false);

public sealed record QueuedFeedbackItem(
    string Type,
    string Title,
    string Body,
    string Version,
    string Diagnostics,
    DateTimeOffset QueuedAtUtc);

/// <summary>
/// Builds sanitized diagnostic reports, retries transient errors with exponential backoff + jitter,
/// surfaces detailed server errors, caps payload sizes, and queues failed submissions offline.
/// </summary>
public sealed class FeedbackService
{
    public const int MaxTitleChars = 120;
    public const int MaxBodyChars = 4000;
    public const int MaxDiagnosticsChars = 3000;
    private const int MaxQueueItems = 20;

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };

    private readonly AppConfig _config;
    private readonly AppLogger _logger;
    private readonly HttpClient _http;
    private readonly string _queueFilePath;
    private readonly Func<int, CancellationToken, Task> _delayAsync;

    public FeedbackService(
        AppConfig config,
        AppLogger logger,
        HttpMessageHandler? customHandler = null,
        string? queueDirectory = null,
        Func<int, CancellationToken, Task>? delayAsync = null)
    {
        _config = config;
        _logger = logger;
        _http = customHandler is null ? new HttpClient() : new HttpClient(customHandler);
        _http.Timeout = TimeSpan.FromSeconds(15);

        var dir = string.IsNullOrWhiteSpace(queueDirectory)
            ? Path.GetDirectoryName(logger.CurrentLogFilePath) ?? AppContext.BaseDirectory
            : queueDirectory;
        _queueFilePath = Path.Combine(dir, "feedback-queue.json");
        _delayAsync = delayAsync ?? ((ms, ct) => Task.Delay(ms, ct));
    }

    public string BuildSanitizedDiagnostics()
    {
        var sb = new StringBuilder();
        sb.AppendLine($"AppVersion: {UpdateService.GetCurrentVersionString()}");
        sb.AppendLine($"OS: {Environment.OSVersion}");
        sb.AppendLine($"Runtime: {System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription}");
        sb.AppendLine($"SteamDetected: {Directory.Exists(_config.SteamPath)}");
        sb.AppendLine($"SteamToolsDetected: {ConfigService.IsSteamToolsLoaderPresent(_config.SteamPath)}");
        sb.AppendLine($"Theme: {_config.Theme}");

        try
        {
            var logFile = _logger.CurrentLogFilePath;
            if (File.Exists(logFile))
            {
                var tail = File.ReadAllLines(logFile).TakeLast(15);
                sb.AppendLine("--- Recent Log Tail ---");
                foreach (var line in tail)
                {
                    sb.AppendLine(SanitizePaths(line));
                }
            }
        }
        catch
        {
            // Ignore unreadable log.
        }

        return sb.ToString().TrimEnd();
    }

    public static string SanitizePaths(string text)
    {
        if (string.IsNullOrEmpty(text)) return string.Empty;
        return Regex.Replace(text, @"([A-Za-z]:\\Users\\)[^\\/\s]+", "$1<USER>", RegexOptions.IgnoreCase);
    }

    public Task<FeedbackSubmissionResult> SubmitAsync(
        string kind,
        string title,
        string details,
        bool includeDiagnostics,
        CancellationToken ct = default)
    {
        var cappedTitle = CapText(title.Trim(), MaxTitleChars);
        var cappedBody = CapText(details.Trim(), MaxBodyChars);
        var cappedDiag = includeDiagnostics ? CapText(BuildSanitizedDiagnostics(), MaxDiagnosticsChars) : string.Empty;

        return SubmitPreparedAsync(kind, cappedTitle, cappedBody, cappedDiag, enqueueOnFailure: true, ct);
    }

    public int GetPendingQueueCount()
    {
        try
        {
            if (!File.Exists(_queueFilePath)) return 0;
            var list = JsonSerializer.Deserialize<List<QueuedFeedbackItem>>(File.ReadAllText(_queueFilePath), JsonOptions);
            return list?.Count ?? 0;
        }
        catch
        {
            return 0;
        }
    }

    public async Task<(int Sent, int Remaining, string Summary)> FlushQueueAsync(CancellationToken ct = default)
    {
        List<QueuedFeedbackItem> items;
        try
        {
            if (!File.Exists(_queueFilePath)) return (0, 0, "No queued feedback items.");
            items = JsonSerializer.Deserialize<List<QueuedFeedbackItem>>(File.ReadAllText(_queueFilePath), JsonOptions) ?? [];
        }
        catch
        {
            return (0, 0, "Could not read queued feedback file.");
        }

        if (items.Count == 0)
            return (0, 0, "No queued feedback items.");

        var sent = 0;
        var remaining = new List<QueuedFeedbackItem>();
        string? lastError = null;

        foreach (var item in items)
        {
            var res = await SubmitPreparedAsync(item.Type, item.Title, item.Body, item.Diagnostics, enqueueOnFailure: false, ct)
                .ConfigureAwait(false);
            if (res.Succeeded)
            {
                sent++;
            }
            else
            {
                remaining.Add(item);
                lastError = res.Message;
            }
        }

        SaveQueue(remaining);
        var msg = remaining.Count == 0
            ? $"Sent {sent} queued feedback submission(s)."
            : $"Sent {sent}, {remaining.Count} still queued. Last error: {lastError}";
        return (sent, remaining.Count, msg);
    }

    private async Task<FeedbackSubmissionResult> SubmitPreparedAsync(
        string kind,
        string title,
        string details,
        string diagnostics,
        bool enqueueOnFailure,
        CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(title) || string.IsNullOrWhiteSpace(details))
            return new FeedbackSubmissionResult(false, "Please enter both a short summary title and details.");

        var endpoint = _config.FeedbackEndpointUrl?.Trim();
        if (string.IsNullOrWhiteSpace(endpoint))
        {
            return new FeedbackSubmissionResult(false,
                "Feedback endpoint URL is empty. Use 'Open GitHub Issues' below.");
        }

        var payload = new
        {
            type = kind,
            title,
            body = details,
            version = UpdateService.GetCurrentVersionString(),
            diagnostics
        };

        var json = JsonSerializer.Serialize(payload);
        const int maxAttempts = 3;
        var lastFailure = "Unknown error";

        for (var attempt = 0; attempt < maxAttempts; attempt++)
        {
            try
            {
                using var content = new StringContent(json, Encoding.UTF8, "application/json");
                using var resp = await _http.PostAsync(endpoint, content, ct).ConfigureAwait(false);
                var respText = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);

                if (resp.IsSuccessStatusCode)
                {
                    var issueUrl = TryExtractIssueUrl(respText);
                    _logger.Info("FEEDBACK", $"Submitted feedback ({kind}): {title}");
                    return new FeedbackSubmissionResult(true, "Feedback submitted! Thank you.", issueUrl);
                }

                var code = (int)resp.StatusCode;
                var detail = ExtractServerErrorDetail(respText);
                lastFailure = string.IsNullOrWhiteSpace(detail)
                    ? $"Server returned HTTP {code}."
                    : $"Server returned HTTP {code}: {detail}";

                _logger.Warn("FEEDBACK", $"Attempt {attempt + 1}/{maxAttempts} failed -> {lastFailure}");

                var isTransient = code is 408 or 429 or 500 or 502 or 503 or 504;
                if (!isTransient || attempt == maxAttempts - 1)
                    break;
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                return new FeedbackSubmissionResult(false, "Submission cancelled.");
            }
            catch (Exception ex)
            {
                lastFailure = $"Could not reach feedback server ({SanitizePaths(ex.Message)}).";
                _logger.Warn("FEEDBACK", $"Attempt {attempt + 1}/{maxAttempts} exception -> {lastFailure}");
                if (attempt == maxAttempts - 1)
                    break;
            }

            var backoffMs = (int)(250 * Math.Pow(2, attempt)) + Random.Shared.Next(40, 160);
            await _delayAsync(backoffMs, ct).ConfigureAwait(false);
        }

        if (enqueueOnFailure)
        {
            EnqueueOffline(new QueuedFeedbackItem(kind, title, details, UpdateService.GetCurrentVersionString(), diagnostics, DateTimeOffset.UtcNow));
            var count = GetPendingQueueCount();
            return new FeedbackSubmissionResult(
                false,
                $"{lastFailure} Saved offline ({count} queued) — retry later or use 'Open GitHub Issues'.",
                QueuedOffline: true);
        }

        return new FeedbackSubmissionResult(false, lastFailure);
    }

    private void EnqueueOffline(QueuedFeedbackItem item)
    {
        try
        {
            var list = File.Exists(_queueFilePath)
                ? JsonSerializer.Deserialize<List<QueuedFeedbackItem>>(File.ReadAllText(_queueFilePath), JsonOptions) ?? []
                : [];
            list.Add(item);
            if (list.Count > MaxQueueItems)
                list = list.Skip(list.Count - MaxQueueItems).ToList();
            SaveQueue(list);
        }
        catch
        {
            // Ignore queue persistence failure.
        }
    }

    private void SaveQueue(List<QueuedFeedbackItem> items)
    {
        try
        {
            var dir = Path.GetDirectoryName(_queueFilePath);
            if (!string.IsNullOrWhiteSpace(dir))
                Directory.CreateDirectory(dir);
            if (items.Count == 0 && File.Exists(_queueFilePath))
                File.Delete(_queueFilePath);
            else if (items.Count > 0)
                File.WriteAllText(_queueFilePath, JsonSerializer.Serialize(items, JsonOptions));
        }
        catch
        {
            // Ignore queue save failure.
        }
    }

    private static string CapText(string value, int maxLen) =>
        value.Length <= maxLen ? value : value[..maxLen];

    private static string? TryExtractIssueUrl(string respText)
    {
        try
        {
            using var doc = JsonDocument.Parse(respText);
            if (doc.RootElement.TryGetProperty("html_url", out var uProp))
                return uProp.GetString();
            if (doc.RootElement.TryGetProperty("url", out var uProp2))
                return uProp2.GetString();
        }
        catch
        {
            // Ignore non-JSON body.
        }
        return null;
    }

    private static string ExtractServerErrorDetail(string respText)
    {
        if (string.IsNullOrWhiteSpace(respText))
            return string.Empty;

        var trimmed = respText.Trim();
        try
        {
            using var doc = JsonDocument.Parse(trimmed);
            if (doc.RootElement.TryGetProperty("error", out var eProp) && eProp.ValueKind == JsonValueKind.String)
                trimmed = eProp.GetString() ?? trimmed;
            else if (doc.RootElement.TryGetProperty("message", out var mProp) && mProp.ValueKind == JsonValueKind.String)
                trimmed = mProp.GetString() ?? trimmed;
        }
        catch
        {
            // Plain text response.
        }

        trimmed = SanitizePaths(trimmed.Replace('\r', ' ').Replace('\n', ' ').Trim());
        return trimmed.Length <= 220 ? trimmed : trimmed[..220] + "...";
    }
}
