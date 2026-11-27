using System.IO;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using STLoader.Models;

namespace STLoader.Services;

public sealed record FeedbackSubmissionResult(bool Succeeded, string Message, string? IssueUrl = null);

/// <summary>
/// Builds sanitized diagnostic reports and submits user feedback/bug reports
/// to a configured serverless proxy endpoint (no GitHub PAT ever embedded in the client).
/// </summary>
public sealed class FeedbackService
{
    private readonly AppConfig _config;
    private readonly AppLogger _logger;
    private readonly HttpClient _http;

    public FeedbackService(AppConfig config, AppLogger logger, HttpMessageHandler? customHandler = null)
    {
        _config = config;
        _logger = logger;
        _http = customHandler is null ? new HttpClient() : new HttpClient(customHandler);
        _http.Timeout = TimeSpan.FromSeconds(15);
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

    public async Task<FeedbackSubmissionResult> SubmitAsync(
        string kind,
        string title,
        string details,
        bool includeDiagnostics,
        CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(title) || string.IsNullOrWhiteSpace(details))
            return new FeedbackSubmissionResult(false, "Please enter both a short summary title and details.");

        var endpoint = _config.FeedbackEndpointUrl?.Trim();
        if (string.IsNullOrWhiteSpace(endpoint))
        {
            return new FeedbackSubmissionResult(false,
                "FeedbackEndpointUrl is not configured yet. Deploy the serverless feedback worker (docs/feedback-worker/) or use 'Open GitHub Issues' below.");
        }

        var payload = new
        {
            type = kind,
            title = title.Trim(),
            body = details.Trim(),
            version = UpdateService.GetCurrentVersionString(),
            diagnostics = includeDiagnostics ? BuildSanitizedDiagnostics() : string.Empty
        };

        try
        {
            var json = JsonSerializer.Serialize(payload);
            using var content = new StringContent(json, Encoding.UTF8, "application/json");
            using var resp = await _http.PostAsync(endpoint, content, ct).ConfigureAwait(false);
            var respText = await resp.Content.ReadAsStringAsync(ct).ConfigureAwait(false);

            if (!resp.IsSuccessStatusCode)
            {
                _logger.Warn("FEEDBACK", $"Endpoint returned HTTP {(int)resp.StatusCode}: {respText}");
                return new FeedbackSubmissionResult(false, $"Server returned HTTP {(int)resp.StatusCode}.");
            }

            string? issueUrl = null;
            try
            {
                using var doc = JsonDocument.Parse(respText);
                if (doc.RootElement.TryGetProperty("html_url", out var uProp))
                    issueUrl = uProp.GetString();
                else if (doc.RootElement.TryGetProperty("url", out var uProp2))
                    issueUrl = uProp2.GetString();
            }
            catch
            {
                // Ignore optional response JSON fields.
            }

            _logger.Info("FEEDBACK", $"Submitted feedback ({kind}): {title}");
            return new FeedbackSubmissionResult(true, "Feedback submitted! Thank you.", issueUrl);
        }
        catch (Exception ex)
        {
            _logger.Warn("FEEDBACK", $"Submission failed: {ex.Message}");
            return new FeedbackSubmissionResult(false, $"Could not reach feedback server ({ex.Message}).");
        }
    }
}
