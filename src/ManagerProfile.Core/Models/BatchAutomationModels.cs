using System.Text;

namespace ManagerProfile.Core.Models;

public enum BatchProfileRunStatus
{
    Queued = 0,
    StartingBrowser = 1,
    RunningScript = 2,
    Succeeded = 3,
    Failed = 4,
    TimedOut = 5,
    Cancelled = 6,
}

public sealed class BatchAutomationRequest
{
    public const int MinConcurrency = 1;
    public const int MaxAllowedConcurrency = 20;
    public const int DefaultConcurrency = 3;
    public const int MinTimeoutSeconds = 5;
    public const int MaxTimeoutSeconds = 86400;
    public const int DefaultTimeoutSeconds = 300;
    public const int DefaultMaxLogLines = 2000;

    public IReadOnlyList<Guid> ProfileIds { get; init; } = [];
    public string ExecutablePath { get; init; } = string.Empty;
    public string ArgumentsTemplate { get; init; } = string.Empty;
    public string? WorkingDirectory { get; init; }
    public int MaxConcurrency { get; init; } = DefaultConcurrency;
    public int TimeoutPerProfileSeconds { get; init; } = DefaultTimeoutSeconds;
    public bool AutoStartAndStopProfile { get; init; } = true;
    public bool Headless { get; init; }
    public string? ApiUrl { get; init; }
    public string? ApiKey { get; init; }
    public int MaxLogLines { get; init; } = DefaultMaxLogLines;
}

public sealed record BatchProfileProgress(
    Guid ProfileId,
    string ProfileName,
    BatchProfileRunStatus Status,
    int? ExitCode,
    TimeSpan Elapsed,
    string? ErrorMessage,
    DateTimeOffset UpdatedAtUtc);

public sealed record BatchLogEntry(
    DateTimeOffset TimestampUtc,
    Guid ProfileId,
    string ProfileName,
    bool IsError,
    string Line);

public sealed record BatchAutomationSummary(
    int TotalCount,
    int SucceededCount,
    int FailedCount,
    int TimedOutCount,
    int CancelledCount,
    TimeSpan TotalDuration,
    IReadOnlyList<BatchProfileProgress> Profiles);

public static class BatchArgumentsTemplateHelper
{
    public static string Expand(
        string? template,
        Guid profileId,
        string profileName,
        int? debugPort,
        string? wsEndpoint,
        string? apiUrl)
    {
        if (string.IsNullOrEmpty(template))
        {
            return string.Empty;
        }

        return template
            .Replace("{profile_id}", profileId.ToString("D"), StringComparison.OrdinalIgnoreCase)
            .Replace("{profile_name}", profileName ?? string.Empty, StringComparison.OrdinalIgnoreCase)
            .Replace("{debug_port}", debugPort?.ToString() ?? string.Empty, StringComparison.OrdinalIgnoreCase)
            .Replace("{ws_endpoint}", wsEndpoint ?? string.Empty, StringComparison.OrdinalIgnoreCase)
            .Replace("{api_url}", apiUrl ?? string.Empty, StringComparison.OrdinalIgnoreCase);
    }

    public static IReadOnlyList<string> ExpandAndTokenize(
        string? template,
        Guid profileId,
        string profileName,
        int? debugPort,
        string? wsEndpoint,
        string? apiUrl)
    {
        if (string.IsNullOrWhiteSpace(template))
        {
            return [];
        }

        var tokens = Tokenize(template);
        var expanded = new List<string>(tokens.Count);
        foreach (var token in tokens)
        {
            expanded.Add(Expand(token, profileId, profileName, debugPort, wsEndpoint, apiUrl));
        }

        return expanded;
    }

    public static IReadOnlyList<string> Tokenize(string? arguments)
    {
        var result = new List<string>();
        if (string.IsNullOrWhiteSpace(arguments))
        {
            return result;
        }

        var sb = new StringBuilder();
        var inSingleQuote = false;
        var inDoubleQuote = false;
        var tokenStarted = false;

        for (var i = 0; i < arguments.Length; i++)
        {
            var ch = arguments[i];

            if (ch == '\\' && inDoubleQuote && i + 1 < arguments.Length)
            {
                var next = arguments[i + 1];
                if (next is '"' or '\\')
                {
                    sb.Append(next);
                    tokenStarted = true;
                    i++;
                    continue;
                }
            }

            if (ch == '"' && !inSingleQuote)
            {
                inDoubleQuote = !inDoubleQuote;
                tokenStarted = true;
                continue;
            }

            if (ch == '\'' && !inDoubleQuote)
            {
                inSingleQuote = !inSingleQuote;
                tokenStarted = true;
                continue;
            }

            if (char.IsWhiteSpace(ch) && !inSingleQuote && !inDoubleQuote)
            {
                if (tokenStarted)
                {
                    result.Add(sb.ToString());
                    sb.Clear();
                    tokenStarted = false;
                }

                continue;
            }

            sb.Append(ch);
            tokenStarted = true;
        }

        if (tokenStarted)
        {
            result.Add(sb.ToString());
        }

        return result;
    }
}
