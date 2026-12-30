using System.Globalization;
using System.Text.RegularExpressions;

namespace ManagerProfile.Core.Phones;

public sealed record DockerPullProgressSnapshot(
    double Percentage,
    long DownloadedBytes,
    long TotalBytes,
    int CompletedLayers,
    int TotalLayers,
    string Message,
    string Detail);

/// <summary>
/// Parses streaming <c>docker pull</c> stdout/stderr lines across multiple image layers
/// into a smooth overall percentage in [0, 100] with aggregated byte counts.
/// Thread-safe for concurrent stdout/stderr callbacks.
/// </summary>
public sealed partial class DockerPullProgressParser
{
    private const double DownloadPhaseWeight = 0.75;
    private const double ExtractPhaseWeight = 0.25;

    private readonly object _sync = new();
    private readonly Dictionary<string, LayerState> _layers = new(StringComparer.OrdinalIgnoreCase);

    public bool TryParseLine(string? rawLine, out DockerPullProgressSnapshot snapshot)
    {
        snapshot = default!;
        if (string.IsNullOrWhiteSpace(rawLine))
        {
            return false;
        }

        var clean = AnsiEscapeRegex().Replace(rawLine, string.Empty).Trim();
        if (string.IsNullOrWhiteSpace(clean))
        {
            return false;
        }

        lock (_sync)
        {
            if (clean.StartsWith("Status: Image is up to date", StringComparison.OrdinalIgnoreCase) ||
                clean.StartsWith("Status: Downloaded newer image", StringComparison.OrdinalIgnoreCase))
            {
                snapshot = BuildSnapshot(clean, forceComplete: true);
                return true;
            }

            var match = LayerLineRegex().Match(clean);
            if (!match.Success)
            {
                return false;
            }

            var layerId = match.Groups["id"].Value;
            var payload = match.Groups["payload"].Value.Trim();

            if (!_layers.TryGetValue(layerId, out var state))
            {
                state = new LayerState(layerId);
                _layers[layerId] = state;
            }

            var matchedStatus = ApplyPayload(state, payload);
            if (!matchedStatus)
            {
                return false;
            }

            var detail = FormatLayerDetail(state, payload);
            snapshot = BuildSnapshot(detail, forceComplete: false);
            return true;
        }
    }

    public DockerPullProgressSnapshot GetSnapshot()
    {
        lock (_sync)
        {
            return BuildSnapshot(string.Empty, forceComplete: false);
        }
    }

    public static long? ParseSizeToBytes(string? rawSize)
    {
        if (string.IsNullOrWhiteSpace(rawSize))
        {
            return null;
        }

        var match = ByteSizeRegex().Match(rawSize.Trim());
        if (!match.Success)
        {
            return null;
        }

        if (!double.TryParse(match.Groups["num"].Value, NumberStyles.Float, CultureInfo.InvariantCulture, out var value) ||
            double.IsNaN(value) || double.IsInfinity(value) || value < 0)
        {
            return null;
        }

        var unit = match.Groups["unit"].Value.ToUpperInvariant();
        var multiplier = unit switch
        {
            "B" => 1d,
            "KB" => 1_000d,
            "KIB" => 1_024d,
            "MB" => 1_000_000d,
            "MIB" => 1_048_576d,
            "GB" => 1_000_000_000d,
            "GIB" => 1_073_741_824d,
            "TB" => 1_000_000_000_000d,
            "TIB" => 1_099_511_627_776d,
            _ => -1d,
        };

        if (multiplier < 0)
        {
            return null;
        }

        var bytes = value * multiplier;
        if (bytes >= long.MaxValue)
        {
            return long.MaxValue;
        }

        return (long)Math.Round(bytes);
    }

    private static bool ApplyPayload(LayerState state, string payload)
    {
        if (state.IsComplete)
        {
            return true;
        }

        if (payload.Equals("Pulling fs layer", StringComparison.OrdinalIgnoreCase))
        {
            if (state.Phase < LayerPhase.PullingFsLayer)
            {
                state.Phase = LayerPhase.PullingFsLayer;
            }
            return true;
        }

        if (payload.Equals("Waiting", StringComparison.OrdinalIgnoreCase))
        {
            if (state.Phase < LayerPhase.Waiting)
            {
                state.Phase = LayerPhase.Waiting;
            }
            return true;
        }

        if (payload.StartsWith("Downloading", StringComparison.OrdinalIgnoreCase))
        {
            state.Phase = LayerPhase.Downloading;
            var ratioMatch = SizeRatioRegex().Match(payload);
            if (ratioMatch.Success)
            {
                var current = ParseSizeToBytes(ratioMatch.Groups["cur"].Value);
                var total = ParseSizeToBytes(ratioMatch.Groups["tot"].Value);
                if (total is > 0)
                {
                    state.DownloadTotalBytes = Math.Max(state.DownloadTotalBytes, total.Value);
                }

                if (current is >= 0)
                {
                    state.DownloadCurrentBytes = state.DownloadTotalBytes > 0
                        ? Math.Min(current.Value, state.DownloadTotalBytes)
                        : current.Value;
                }
            }
            else
            {
                var singleMatch = SingleSizeRegex().Match(payload);
                if (singleMatch.Success)
                {
                    var current = ParseSizeToBytes(singleMatch.Groups["cur"].Value);
                    if (current is >= 0)
                    {
                        state.DownloadCurrentBytes = Math.Max(state.DownloadCurrentBytes, current.Value);
                    }
                }
            }
            return true;
        }

        if (payload.Equals("Verifying Checksum", StringComparison.OrdinalIgnoreCase))
        {
            if (state.Phase < LayerPhase.VerifyingChecksum)
            {
                state.Phase = LayerPhase.VerifyingChecksum;
            }
            if (state.DownloadTotalBytes > 0)
            {
                state.DownloadCurrentBytes = state.DownloadTotalBytes;
            }
            return true;
        }

        if (payload.Equals("Download complete", StringComparison.OrdinalIgnoreCase))
        {
            if (state.Phase < LayerPhase.DownloadComplete)
            {
                state.Phase = LayerPhase.DownloadComplete;
            }
            if (state.DownloadTotalBytes > 0)
            {
                state.DownloadCurrentBytes = state.DownloadTotalBytes;
            }
            return true;
        }

        if (payload.StartsWith("Extracting", StringComparison.OrdinalIgnoreCase))
        {
            state.Phase = LayerPhase.Extracting;
            if (state.DownloadTotalBytes > 0)
            {
                state.DownloadCurrentBytes = state.DownloadTotalBytes;
            }

            var ratioMatch = SizeRatioRegex().Match(payload);
            if (ratioMatch.Success)
            {
                var current = ParseSizeToBytes(ratioMatch.Groups["cur"].Value);
                var total = ParseSizeToBytes(ratioMatch.Groups["tot"].Value);
                if (total is > 0)
                {
                    state.ExtractTotalBytes = Math.Max(state.ExtractTotalBytes, total.Value);
                }

                if (current is >= 0)
                {
                    state.ExtractCurrentBytes = state.ExtractTotalBytes > 0
                        ? Math.Min(current.Value, state.ExtractTotalBytes)
                        : current.Value;
                }
            }
            return true;
        }

        if (payload.Equals("Pull complete", StringComparison.OrdinalIgnoreCase))
        {
            state.Phase = LayerPhase.PullComplete;
            if (state.DownloadTotalBytes > 0)
            {
                state.DownloadCurrentBytes = state.DownloadTotalBytes;
            }
            if (state.ExtractTotalBytes > 0)
            {
                state.ExtractCurrentBytes = state.ExtractTotalBytes;
            }
            return true;
        }

        if (payload.Equals("Already exists", StringComparison.OrdinalIgnoreCase))
        {
            state.Phase = LayerPhase.AlreadyExists;
            return true;
        }

        return false;
    }

    private DockerPullProgressSnapshot BuildSnapshot(string detail, bool forceComplete)
    {
        var totalLayers = _layers.Count;
        if (totalLayers == 0)
        {
            return new DockerPullProgressSnapshot(
                Percentage: forceComplete ? 100d : 0d,
                DownloadedBytes: 0,
                TotalBytes: 0,
                CompletedLayers: 0,
                TotalLayers: 0,
                Message: forceComplete ? "Image Android đã sẵn sàng." : "Đang chuẩn bị tải hệ điều hành Android...",
                Detail: detail);
        }

        var completedLayers = 0;
        var anyDownloading = false;
        var anyExtracting = false;
        var anyVerifying = false;
        long downloadedBytes = 0;
        long totalBytes = 0;

        double knownTotalSum = 0;
        var knownTotalCount = 0;
        foreach (var layer in _layers.Values)
        {
            var effectiveTotal = layer.EffectiveTotalBytes;
            if (effectiveTotal > 0)
            {
                knownTotalSum += effectiveTotal;
                knownTotalCount++;
            }
        }

        var fallbackWeight = knownTotalCount > 0 ? Math.Max(1d, knownTotalSum / knownTotalCount) : 1d;
        double weightedProgressSum = 0;
        double totalWeight = 0;

        foreach (var layer in _layers.Values)
        {
            if (layer.IsComplete)
            {
                completedLayers++;
            }
            else if (layer.Phase == LayerPhase.Downloading)
            {
                anyDownloading = true;
            }
            else if (layer.Phase == LayerPhase.Extracting)
            {
                anyExtracting = true;
            }
            else if (layer.Phase == LayerPhase.VerifyingChecksum)
            {
                anyVerifying = true;
            }

            if (layer.DownloadTotalBytes > 0)
            {
                totalBytes += layer.DownloadTotalBytes;
                downloadedBytes += layer.Phase >= LayerPhase.VerifyingChecksum
                    ? layer.DownloadTotalBytes
                    : Math.Clamp(layer.DownloadCurrentBytes, 0, layer.DownloadTotalBytes);
            }
            else if (layer.DownloadCurrentBytes > 0)
            {
                downloadedBytes += layer.DownloadCurrentBytes;
            }

            var weight = layer.EffectiveTotalBytes > 0 ? layer.EffectiveTotalBytes : fallbackWeight;
            var layerFraction = forceComplete ? 1d : ComputeLayerFraction(layer);
            weightedProgressSum += layerFraction * weight;
            totalWeight += weight;
        }

        var pct = totalWeight > 0 ? Math.Clamp((weightedProgressSum / totalWeight) * 100d, 0d, 100d) : 0d;
        if (forceComplete || completedLayers == totalLayers)
        {
            pct = 100d;
        }

        var message = forceComplete || completedLayers == totalLayers
            ? $"Đã tải xong hệ điều hành Android ({completedLayers}/{totalLayers} layer)."
            : anyDownloading
                ? $"Đang tải hệ điều hành Android ({completedLayers}/{totalLayers} layer hoàn tất)..."
                : anyExtracting
                    ? $"Đang giải nén hệ điều hành Android ({completedLayers}/{totalLayers} layer hoàn tất)..."
                    : anyVerifying
                        ? $"Đang xác minh layer Android ({completedLayers}/{totalLayers} layer hoàn tất)..."
                        : $"Đang chuẩn bị các layer Android ({completedLayers}/{totalLayers})...";

        return new DockerPullProgressSnapshot(
            Percentage: Math.Round(pct, 1),
            DownloadedBytes: Math.Max(0, downloadedBytes),
            TotalBytes: Math.Max(0, totalBytes),
            CompletedLayers: completedLayers,
            TotalLayers: totalLayers,
            Message: message,
            Detail: detail);
    }

    private static double ComputeLayerFraction(LayerState layer) => layer.Phase switch
    {
        LayerPhase.Waiting or LayerPhase.PullingFsLayer => 0d,
        LayerPhase.Downloading => layer.DownloadTotalBytes > 0
            ? DownloadPhaseWeight * Math.Clamp(layer.DownloadCurrentBytes / (double)layer.DownloadTotalBytes, 0d, 1d)
            : 0.15d,
        LayerPhase.VerifyingChecksum or LayerPhase.DownloadComplete => DownloadPhaseWeight,
        LayerPhase.Extracting => layer.ExtractTotalBytes > 0
            ? DownloadPhaseWeight + (ExtractPhaseWeight * Math.Clamp(layer.ExtractCurrentBytes / (double)layer.ExtractTotalBytes, 0d, 1d))
            : DownloadPhaseWeight + 0.10d,
        LayerPhase.PullComplete or LayerPhase.AlreadyExists => 1d,
        _ => 0d,
    };

    private static string FormatLayerDetail(LayerState state, string payload)
    {
        var shortId = state.LayerId.Length > 12 ? state.LayerId[..12] : state.LayerId;
        var label = state.Phase switch
        {
            LayerPhase.Waiting => "Đang chờ",
            LayerPhase.PullingFsLayer => "Đang khởi tạo layer",
            LayerPhase.Downloading when state.DownloadTotalBytes > 0 =>
                $"Đang tải ({FormatMegabytes(state.DownloadCurrentBytes)} / {FormatMegabytes(state.DownloadTotalBytes)} MB)",
            LayerPhase.Downloading when state.DownloadCurrentBytes > 0 =>
                $"Đang tải ({FormatMegabytes(state.DownloadCurrentBytes)} MB)",
            LayerPhase.Downloading => "Đang tải",
            LayerPhase.VerifyingChecksum => "Đang kiểm tra checksum",
            LayerPhase.DownloadComplete => "Đã tải xong layer",
            LayerPhase.Extracting when state.ExtractTotalBytes > 0 =>
                $"Đang giải nén ({FormatMegabytes(state.ExtractCurrentBytes)} / {FormatMegabytes(state.ExtractTotalBytes)} MB)",
            LayerPhase.Extracting => "Đang giải nén",
            LayerPhase.PullComplete => "Hoàn tất",
            LayerPhase.AlreadyExists => "Đã có sẵn",
            _ => payload,
        };
        return $"Layer {shortId}: {label}";
    }

    private static string FormatMegabytes(long bytes) =>
        (bytes / 1_048_576d).ToString("0.0", CultureInfo.InvariantCulture);

    private enum LayerPhase
    {
        Unknown = 0,
        Waiting = 1,
        PullingFsLayer = 2,
        Downloading = 3,
        VerifyingChecksum = 4,
        DownloadComplete = 5,
        Extracting = 6,
        PullComplete = 7,
        AlreadyExists = 8,
    }

    private sealed class LayerState(string layerId)
    {
        public string LayerId { get; } = layerId;
        public LayerPhase Phase { get; set; }
        public long DownloadCurrentBytes { get; set; }
        public long DownloadTotalBytes { get; set; }
        public long ExtractCurrentBytes { get; set; }
        public long ExtractTotalBytes { get; set; }
        public bool IsComplete => Phase is LayerPhase.PullComplete or LayerPhase.AlreadyExists;
        public long EffectiveTotalBytes => DownloadTotalBytes > 0 ? DownloadTotalBytes : ExtractTotalBytes;
    }

    [GeneratedRegex(@"\x1B\[[0-9;?]*[ -/]*[@-~]")]
    private static partial Regex AnsiEscapeRegex();

    [GeneratedRegex(@"^(?<id>[0-9a-fA-F]{6,64}):\s+(?<payload>.+)$")]
    private static partial Regex LayerLineRegex();

    [GeneratedRegex(@"(?<cur>[0-9]+(?:\.[0-9]+)?\s*[A-Za-z]+)\s*/\s*(?<tot>[0-9]+(?:\.[0-9]+)?\s*[A-Za-z]+)")]
    private static partial Regex SizeRatioRegex();

    [GeneratedRegex(@"(?:Downloading|Extracting)\s+(?:\[[^\]]*\]\s*)?(?<cur>[0-9]+(?:\.[0-9]+)?\s*[A-Za-z]+)", RegexOptions.IgnoreCase)]
    private static partial Regex SingleSizeRegex();

    [GeneratedRegex(@"^(?<num>[0-9]+(?:\.[0-9]+)?)\s*(?<unit>TiB|GiB|MiB|KiB|TB|GB|MB|kB|KB|B)$", RegexOptions.IgnoreCase)]
    private static partial Regex ByteSizeRegex();
}
