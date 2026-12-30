using System.Globalization;
using System.Text.Json;

namespace ManagerProfile.Core.Phones;

public sealed record DockerApiPullProgressSnapshot(
    double Percentage,
    long DownloadedBytes,
    long TotalBytes,
    double? SpeedBytesPerSecond,
    int CompletedLayers,
    int TotalLayers,
    bool IsIndeterminate,
    string Message,
    string Detail,
    string? ErrorMessage = null)
{
    public bool HasError => !string.IsNullOrWhiteSpace(ErrorMessage);
}

/// <summary>
/// Parses streaming NDJSON lines from Docker Engine API <c>POST /images/create</c>
/// into per-byte download progress (0–85%), extraction progress (85–100%), and EMA speed.
/// Thread-safe and strictly .NET BCL (no external packages).
/// </summary>
public sealed class DockerApiPullProgressParser
{
    private const double DownloadPhaseWeight = 0.85;
    private const double ExtractPhaseWeight = 0.15;
    private const double MinSpeedSampleSeconds = 0.25;
    private const double SpeedEmaAlpha = 0.35;

    private readonly object _sync = new();
    private readonly Dictionary<string, LayerState> _layers = new(StringComparer.OrdinalIgnoreCase);
    private readonly Func<DateTimeOffset> _utcNow;

    private DateTimeOffset? _anchorTimeUtc;
    private long _anchorBytes;
    private double? _smoothedSpeedBps;

    public DockerApiPullProgressParser(Func<DateTimeOffset>? utcNowProvider = null)
    {
        _utcNow = utcNowProvider ?? (() => DateTimeOffset.UtcNow);
    }

    public static (string FromImage, string Tag) SplitImageReference(string imageName)
    {
        if (string.IsNullOrWhiteSpace(imageName))
        {
            throw new ArgumentException("Docker image name cannot be empty.", nameof(imageName));
        }

        var trimmed = imageName.Trim();
        if (trimmed.Contains('@', StringComparison.Ordinal))
        {
            return (trimmed, string.Empty);
        }

        var lastColon = trimmed.LastIndexOf(':');
        var lastSlash = trimmed.LastIndexOf('/');
        if (lastColon > lastSlash)
        {
            var repo = trimmed[..lastColon];
            var tag = trimmed[(lastColon + 1)..];
            return (repo, string.IsNullOrWhiteSpace(tag) ? "latest" : tag);
        }

        return (trimmed, "latest");
    }

    public static Uri BuildCreateImageUri(string imageName)
    {
        var (fromImage, tag) = SplitImageReference(imageName);
        var query = string.IsNullOrEmpty(tag)
            ? $"fromImage={Uri.EscapeDataString(fromImage)}"
            : $"fromImage={Uri.EscapeDataString(fromImage)}&tag={Uri.EscapeDataString(tag)}";
        return new Uri($"http://localhost/images/create?{query}");
    }

    public bool TryParseLine(string? jsonLine, out DockerApiPullProgressSnapshot snapshot)
    {
        snapshot = default!;
        if (string.IsNullOrWhiteSpace(jsonLine))
        {
            return false;
        }

        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(jsonLine);
        }
        catch (JsonException)
        {
            return false;
        }

        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                return false;
            }

            var error = ReadString(root, "error");
            if (string.IsNullOrWhiteSpace(error) &&
                root.TryGetProperty("errorDetail", out var errDetail) &&
                errDetail.ValueKind == JsonValueKind.Object)
            {
                error = ReadString(errDetail, "message");
            }

            if (!string.IsNullOrWhiteSpace(error))
            {
                snapshot = new DockerApiPullProgressSnapshot(
                    Percentage: 0d,
                    DownloadedBytes: 0,
                    TotalBytes: 0,
                    SpeedBytesPerSecond: null,
                    CompletedLayers: 0,
                    TotalLayers: 0,
                    IsIndeterminate: true,
                    Message: $"Lỗi từ Docker Engine API khi tải image: {error.Trim()}",
                    Detail: error.Trim(),
                    ErrorMessage: error.Trim());
                return true;
            }

            var status = ReadString(root, "status")?.Trim() ?? string.Empty;
            if (string.IsNullOrEmpty(status))
            {
                return false;
            }

            if (status.StartsWith("Status: Downloaded newer image", StringComparison.OrdinalIgnoreCase) ||
                status.StartsWith("Status: Image is up to date", StringComparison.OrdinalIgnoreCase))
            {
                lock (_sync)
                {
                    snapshot = BuildSnapshot(status, forceComplete: true);
                    return true;
                }
            }

            var phase = MapLayerPhase(status);
            if (phase == LayerPhase.Unknown)
            {
                // Ignore non-layer metadata lines such as "Pulling from repo" or "Digest: sha256:..."
                // so tag strings in `id` are never miscounted as image layers.
                return false;
            }

            var layerId = ReadString(root, "id")?.Trim();
            if (string.IsNullOrEmpty(layerId))
            {
                return false;
            }

            long? current = null;
            long? total = null;
            if (root.TryGetProperty("progressDetail", out var pd) && pd.ValueKind == JsonValueKind.Object)
            {
                current = ReadInt64(pd, "current");
                total = ReadInt64(pd, "total");
            }

            lock (_sync)
            {
                if (!_layers.TryGetValue(layerId, out var state))
                {
                    state = new LayerState(layerId);
                    _layers[layerId] = state;
                }

                ApplyLayerUpdate(state, phase, current, total);
                var detail = FormatLayerDetail(state);
                snapshot = BuildSnapshot(detail, forceComplete: false);
                return true;
            }
        }
    }

    public DockerApiPullProgressSnapshot GetSnapshot()
    {
        lock (_sync)
        {
            return BuildSnapshot(string.Empty, forceComplete: false);
        }
    }

    private static LayerPhase MapLayerPhase(string status)
    {
        if (status.Equals("Pulling fs layer", StringComparison.OrdinalIgnoreCase)) return LayerPhase.PullingFsLayer;
        if (status.Equals("Waiting", StringComparison.OrdinalIgnoreCase)) return LayerPhase.Waiting;
        if (status.Equals("Downloading", StringComparison.OrdinalIgnoreCase)) return LayerPhase.Downloading;
        if (status.Equals("Verifying Checksum", StringComparison.OrdinalIgnoreCase)) return LayerPhase.VerifyingChecksum;
        if (status.Equals("Download complete", StringComparison.OrdinalIgnoreCase)) return LayerPhase.DownloadComplete;
        if (status.Equals("Extracting", StringComparison.OrdinalIgnoreCase)) return LayerPhase.Extracting;
        if (status.Equals("Pull complete", StringComparison.OrdinalIgnoreCase)) return LayerPhase.PullComplete;
        if (status.Equals("Already exists", StringComparison.OrdinalIgnoreCase)) return LayerPhase.AlreadyExists;
        return LayerPhase.Unknown;
    }

    private static void ApplyLayerUpdate(LayerState state, LayerPhase phase, long? current, long? total)
    {
        if (state.IsComplete)
        {
            return;
        }

        if (phase > state.Phase)
        {
            state.Phase = phase;
        }

        switch (phase)
        {
            case LayerPhase.Downloading:
                if (total is > 0)
                {
                    state.DownloadTotalBytes = Math.Max(state.DownloadTotalBytes, total.Value);
                }

                if (current is >= 0)
                {
                    state.DownloadCurrentBytes = state.DownloadTotalBytes > 0
                        ? Math.Clamp(Math.Max(state.DownloadCurrentBytes, current.Value), 0, state.DownloadTotalBytes)
                        : Math.Max(state.DownloadCurrentBytes, current.Value);
                }
                break;

            case LayerPhase.VerifyingChecksum:
            case LayerPhase.DownloadComplete:
                if (state.DownloadTotalBytes > 0)
                {
                    state.DownloadCurrentBytes = state.DownloadTotalBytes;
                }
                break;

            case LayerPhase.Extracting:
                if (state.DownloadTotalBytes > 0)
                {
                    state.DownloadCurrentBytes = state.DownloadTotalBytes;
                }

                if (total is > 0)
                {
                    state.ExtractTotalBytes = Math.Max(state.ExtractTotalBytes, total.Value);
                }

                if (current is >= 0)
                {
                    state.ExtractCurrentBytes = state.ExtractTotalBytes > 0
                        ? Math.Clamp(Math.Max(state.ExtractCurrentBytes, current.Value), 0, state.ExtractTotalBytes)
                        : Math.Max(state.ExtractCurrentBytes, current.Value);
                }
                break;

            case LayerPhase.PullComplete:
                if (state.DownloadTotalBytes > 0)
                {
                    state.DownloadCurrentBytes = state.DownloadTotalBytes;
                }

                if (state.ExtractTotalBytes > 0)
                {
                    state.ExtractCurrentBytes = state.ExtractTotalBytes;
                }
                break;
        }
    }

    private DockerApiPullProgressSnapshot BuildSnapshot(string detail, bool forceComplete)
    {
        var totalLayers = _layers.Count;
        if (totalLayers == 0)
        {
            return new DockerApiPullProgressSnapshot(
                Percentage: forceComplete ? 100d : 0d,
                DownloadedBytes: 0,
                TotalBytes: 0,
                SpeedBytesPerSecond: null,
                CompletedLayers: 0,
                TotalLayers: 0,
                IsIndeterminate: !forceComplete,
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
            var effective = layer.EffectiveTotalBytes;
            if (effective > 0)
            {
                knownTotalSum += effective;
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
            var fraction = forceComplete ? 1d : ComputeLayerFraction(layer);
            weightedProgressSum += fraction * weight;
            totalWeight += weight;
        }

        UpdateSpeed(downloadedBytes);

        var pct = totalWeight > 0 ? Math.Clamp((weightedProgressSum / totalWeight) * 100d, 0d, 100d) : 0d;
        if (forceComplete || completedLayers == totalLayers)
        {
            pct = 100d;
        }

        var roundedPct = Math.Round(pct, 1);
        var pctInt = Math.Clamp((int)Math.Round(roundedPct), 0, 100);
        var isIndeterminate = !forceComplete && completedLayers == 0 && totalBytes == 0 && !anyExtracting && !anyVerifying;

        var message = BuildMessage(
            forceComplete,
            completedLayers,
            totalLayers,
            anyDownloading,
            anyExtracting,
            anyVerifying,
            pctInt,
            downloadedBytes,
            totalBytes,
            _smoothedSpeedBps);

        return new DockerApiPullProgressSnapshot(
            Percentage: roundedPct,
            DownloadedBytes: Math.Max(0, downloadedBytes),
            TotalBytes: Math.Max(0, totalBytes),
            SpeedBytesPerSecond: _smoothedSpeedBps,
            CompletedLayers: completedLayers,
            TotalLayers: totalLayers,
            IsIndeterminate: isIndeterminate,
            Message: message,
            Detail: detail);
    }

    private void UpdateSpeed(long downloadedBytes)
    {
        if (downloadedBytes <= 0)
        {
            return;
        }

        var now = _utcNow();
        if (!_anchorTimeUtc.HasValue)
        {
            _anchorTimeUtc = now;
            _anchorBytes = downloadedBytes;
            return;
        }

        var elapsedSeconds = (now - _anchorTimeUtc.Value).TotalSeconds;
        if (downloadedBytes < _anchorBytes)
        {
            _anchorTimeUtc = now;
            _anchorBytes = downloadedBytes;
            return;
        }

        var deltaBytes = downloadedBytes - _anchorBytes;
        if (deltaBytes == 0 || elapsedSeconds < MinSpeedSampleSeconds)
        {
            return;
        }

        var instantBps = deltaBytes / elapsedSeconds;
        if (!double.IsNaN(instantBps) && !double.IsInfinity(instantBps) && instantBps >= 0)
        {
            _smoothedSpeedBps = _smoothedSpeedBps.HasValue
                ? (SpeedEmaAlpha * instantBps) + ((1d - SpeedEmaAlpha) * _smoothedSpeedBps.Value)
                : instantBps;
        }

        _anchorTimeUtc = now;
        _anchorBytes = downloadedBytes;
    }

    private static string BuildMessage(
        bool forceComplete,
        int completedLayers,
        int totalLayers,
        bool anyDownloading,
        bool anyExtracting,
        bool anyVerifying,
        int pctInt,
        long downloadedBytes,
        long totalBytes,
        double? speedBps)
    {
        if (forceComplete || completedLayers == totalLayers)
        {
            return $"Đã tải xong hệ điều hành Android ({completedLayers}/{totalLayers} layer).";
        }

        if (anyDownloading)
        {
            if (totalBytes > 0)
            {
                var speedSuffix = speedBps is > 0 ? $" • {FormatMb(speedBps.Value)} MB/s" : string.Empty;
                return $"Đang tải hệ điều hành Android... ({pctInt}% • {FormatMb(downloadedBytes)} / {FormatMb(totalBytes)} MB{speedSuffix})";
            }

            if (downloadedBytes > 0)
            {
                return $"Đang tải hệ điều hành Android... ({FormatMb(downloadedBytes)} MB)";
            }

            return $"Đang tải hệ điều hành Android ({completedLayers}/{totalLayers} layer)...";
        }

        if (anyExtracting)
        {
            return $"Đang giải nén layer... ({pctInt}%)";
        }

        if (anyVerifying)
        {
            return $"Đang xác minh các layer... ({pctInt}%)";
        }

        return $"Đang chuẩn bị các layer Android ({completedLayers}/{totalLayers})...";
    }

    private static double ComputeLayerFraction(LayerState layer) => layer.Phase switch
    {
        LayerPhase.Waiting or LayerPhase.PullingFsLayer => 0d,
        LayerPhase.Downloading => layer.DownloadTotalBytes > 0
            ? DownloadPhaseWeight * Math.Clamp(layer.DownloadCurrentBytes / (double)layer.DownloadTotalBytes, 0d, 1d)
            : 0.05d,
        LayerPhase.VerifyingChecksum or LayerPhase.DownloadComplete => DownloadPhaseWeight,
        LayerPhase.Extracting => layer.ExtractTotalBytes > 0
            ? DownloadPhaseWeight + (ExtractPhaseWeight * Math.Clamp(layer.ExtractCurrentBytes / (double)layer.ExtractTotalBytes, 0d, 1d))
            : DownloadPhaseWeight + 0.05d,
        LayerPhase.PullComplete or LayerPhase.AlreadyExists => 1d,
        _ => 0d,
    };

    private static string FormatLayerDetail(LayerState state)
    {
        var shortId = state.LayerId.Length > 12 ? state.LayerId[..12] : state.LayerId;
        var label = state.Phase switch
        {
            LayerPhase.Waiting => "Đang chờ",
            LayerPhase.PullingFsLayer => "Đang khởi tạo layer",
            LayerPhase.Downloading when state.DownloadTotalBytes > 0 =>
                $"Đang tải ({FormatMb(state.DownloadCurrentBytes)} / {FormatMb(state.DownloadTotalBytes)} MB)",
            LayerPhase.Downloading when state.DownloadCurrentBytes > 0 =>
                $"Đang tải ({FormatMb(state.DownloadCurrentBytes)} MB)",
            LayerPhase.Downloading => "Đang tải",
            LayerPhase.VerifyingChecksum => "Đang kiểm tra checksum",
            LayerPhase.DownloadComplete => "Đã tải xong layer",
            LayerPhase.Extracting when state.ExtractTotalBytes > 0 =>
                $"Đang giải nén ({FormatMb(state.ExtractCurrentBytes)} / {FormatMb(state.ExtractTotalBytes)} MB)",
            LayerPhase.Extracting => "Đang giải nén",
            LayerPhase.PullComplete => "Hoàn tất",
            LayerPhase.AlreadyExists => "Đã có sẵn",
            _ => string.Empty,
        };
        return $"Layer {shortId}: {label}";
    }

    private static string FormatMb(double bytes) =>
        (bytes / 1_048_576d).ToString("0.0", CultureInfo.InvariantCulture);

    private static string? ReadString(JsonElement obj, string propertyName) =>
        obj.TryGetProperty(propertyName, out var prop) && prop.ValueKind == JsonValueKind.String
            ? prop.GetString()
            : null;

    private static long? ReadInt64(JsonElement obj, string propertyName)
    {
        if (!obj.TryGetProperty(propertyName, out var prop))
        {
            return null;
        }

        if (prop.ValueKind == JsonValueKind.Number && prop.TryGetInt64(out var val))
        {
            return val;
        }

        return null;
    }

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
}
