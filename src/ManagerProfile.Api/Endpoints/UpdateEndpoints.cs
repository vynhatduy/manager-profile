using ManagerProfile.Api.Models;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace ManagerProfile.Api.Endpoints;

internal static class UpdateEndpoints
{
    public static void Map(IEndpointRouteBuilder app, LocalApiDependencies deps)
    {
        var updates = app.MapGroup("/api/v1/system/update");

        updates.MapGet("/check", (HttpContext context, CancellationToken ct) =>
            CheckForUpdateAsync(context, deps, ct));

        updates.MapPost("/download", (CancellationToken ct) =>
            DownloadLatestUpdateAsync(deps, ct));
    }

    private static async Task<IResult> CheckForUpdateAsync(
        HttpContext context,
        LocalApiDependencies deps,
        CancellationToken ct)
    {
        if (deps.AppUpdater is null)
        {
            return ServiceUnavailable();
        }

        var ignoreSkipped = ParseBoolQuery(context.Request.Query, "ignore_skipped");
        var result = await deps.AppUpdater.CheckForUpdateAsync(ignoreSkipped, ct).ConfigureAwait(false);
        if (!result.Succeeded || result.UpdateInfo is null)
        {
            return Results.Json(
                new ApiErrorResponse("update_check_failed", result.ErrorMessage ?? "Không kiểm tra được bản cập nhật mới."),
                LocalApiServer.JsonOptions,
                statusCode: StatusCodes.Status502BadGateway);
        }

        var info = result.UpdateInfo;
        return Results.Ok(new UpdateCheckResponse(
            CurrentVersion: info.CurrentVersion,
            LatestVersion: info.LatestVersion,
            TagName: info.TagName,
            ReleaseName: info.ReleaseName,
            ReleaseNotes: info.ReleaseNotes,
            ReleasePageUrl: info.ReleasePageUrl,
            PublishedAtUtc: info.PublishedAtUtc,
            AssetName: info.AssetName,
            AssetSizeBytes: info.AssetSizeBytes,
            ExpectedSha256: info.ExpectedSha256,
            PackageKind: info.PackageKind,
            IsUpdateAvailable: info.IsUpdateAvailable,
            IsSkipped: result.IsSkipped,
            CheckedAtUtc: result.CheckedAtUtc));
    }

    private static async Task<IResult> DownloadLatestUpdateAsync(
        LocalApiDependencies deps,
        CancellationToken ct)
    {
        if (deps.AppUpdater is null)
        {
            return ServiceUnavailable();
        }

        var checkResult = await deps.AppUpdater.CheckForUpdateAsync(ignoreSkippedVersion: true, ct).ConfigureAwait(false);
        if (!checkResult.Succeeded || checkResult.UpdateInfo is null)
        {
            return Results.Json(
                new ApiErrorResponse("update_check_failed", checkResult.ErrorMessage ?? "Không kiểm tra được bản cập nhật mới."),
                LocalApiServer.JsonOptions,
                statusCode: StatusCodes.Status502BadGateway);
        }

        var info = checkResult.UpdateInfo;
        if (!info.IsUpdateAvailable)
        {
            return Results.Json(
                new ApiErrorResponse("no_update_available", $"Bạn đang dùng phiên bản mới nhất (v{info.CurrentVersion})."),
                LocalApiServer.JsonOptions,
                statusCode: StatusCodes.Status404NotFound);
        }

        if (string.IsNullOrWhiteSpace(info.AssetName) || string.IsNullOrWhiteSpace(info.DownloadUrl))
        {
            return Results.Json(
                new ApiErrorResponse("update_asset_not_found", "Bản phát hành không có gói phù hợp với hệ điều hành hiện tại."),
                LocalApiServer.JsonOptions,
                statusCode: StatusCodes.Status404NotFound);
        }

        var downloadResult = await deps.AppUpdater.DownloadUpdateAsync(info, progress: null, ct).ConfigureAwait(false);
        if (!downloadResult.Succeeded || string.IsNullOrWhiteSpace(downloadResult.DownloadedFilePath))
        {
            return Results.Json(
                new ApiErrorResponse("update_download_failed", downloadResult.ErrorMessage ?? "Không tải được gói cập nhật."),
                LocalApiServer.JsonOptions,
                statusCode: StatusCodes.Status502BadGateway);
        }

        return Results.Ok(new UpdateDownloadResponse(
            Version: info.LatestVersion,
            AssetName: info.AssetName,
            DownloadedFilePath: downloadResult.DownloadedFilePath,
            VerifiedSha256: downloadResult.VerifiedSha256,
            AssetSizeBytes: info.AssetSizeBytes,
            PackageKind: info.PackageKind));
    }

    private static bool ParseBoolQuery(IQueryCollection query, string key) =>
        query.TryGetValue(key, out var values) &&
        bool.TryParse(values.ToString(), out var parsed) &&
        parsed;

    private static IResult ServiceUnavailable() =>
        Results.Json(
            new ApiErrorResponse("update_service_unavailable", "App update service is not configured on this API instance."),
            LocalApiServer.JsonOptions,
            statusCode: StatusCodes.Status503ServiceUnavailable);
}
