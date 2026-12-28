using System.Text.Json;
using ManagerProfile.Api.Models;
using ManagerProfile.Core.Entities;
using ManagerProfile.Core.Enums;
using ManagerProfile.Core.Interfaces;
using ManagerProfile.Core.Vpn;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace ManagerProfile.Api.Endpoints;

internal static class VpnEndpoints
{
    public static void Map(IEndpointRouteBuilder app, LocalApiDependencies deps)
    {
        var api = app.MapGroup("/api/v1/vpns");

        api.MapGet("/", (CancellationToken ct) => ListAsync(deps, ct));
        api.MapPost("/", (HttpContext ctx, CancellationToken ct) => CreateAsync(ctx, deps, ct));
        api.MapPost("/import", (HttpContext ctx, CancellationToken ct) => ImportAsync(ctx, deps, ct));
        api.MapPut("/{id}", (string id, HttpContext ctx, CancellationToken ct) => UpdateAsync(id, ctx, deps, ct));
        api.MapDelete("/{id}", (string id, CancellationToken ct) => DeleteAsync(id, deps, ct));
        api.MapPost("/{id}/check", (string id, CancellationToken ct) => CheckAsync(id, deps, ct));
    }

    private static async Task<IResult> ListAsync(LocalApiDependencies deps, CancellationToken ct)
    {
        if (deps.VpnProfiles is null)
        {
            return ServiceUnavailable("VPN repository is not configured.");
        }

        var items = await deps.VpnProfiles.GetAllAsync(ct).ConfigureAwait(false);
        var usage = await deps.VpnProfiles.GetUsageCountsAsync(ct).ConfigureAwait(false);
        var response = items
            .Select(v => MapResponse(v, usage.GetValueOrDefault(v.Id)))
            .ToArray();
        return Results.Ok(response);
    }

    private static async Task<IResult> CreateAsync(HttpContext ctx, LocalApiDependencies deps, CancellationToken ct)
    {
        if (deps.VpnProfiles is null)
        {
            return ServiceUnavailable("VPN repository is not configured.");
        }

        var (req, readError) = await TryReadJsonAsync<CreateVpnRequest>(ctx, allowEmpty: false, ct).ConfigureAwait(false);
        if (readError is not null)
        {
            return readError;
        }

        if (req is null || string.IsNullOrWhiteSpace(req.RawConfigOrUri))
        {
            return BadRequest("validation_error", "raw_config_or_uri is required.");
        }

        var parser = deps.VpnConfigParser ?? VpnConfigParser.Instance;
        var parsed = parser.ParseSingle(req.RawConfigOrUri, req.Name);
        if (!parsed.Success || parsed.Config is null)
        {
            return BadRequest("invalid_vpn_config", parsed.ErrorMessage ?? "Cấu hình VPN không hợp lệ.");
        }

        var entity = VpnConfigParser.ToVpnProfile(parsed.Config, req.Name, req.Notes);
        await deps.VpnProfiles.CreateAsync(entity, ct).ConfigureAwait(false);

        return Results.Created($"/api/v1/vpns/{entity.Id:D}", MapResponse(entity, 0));
    }

    private static async Task<IResult> ImportAsync(HttpContext ctx, LocalApiDependencies deps, CancellationToken ct)
    {
        if (deps.VpnProfiles is null)
        {
            return ServiceUnavailable("VPN repository is not configured.");
        }

        var (req, readError) = await TryReadJsonAsync<ImportVpnsRequest>(ctx, allowEmpty: false, ct).ConfigureAwait(false);
        if (readError is not null)
        {
            return readError;
        }

        var rawInput = !string.IsNullOrWhiteSpace(req?.Content) ? req!.Content : req?.RawConfigOrUri;
        if (string.IsNullOrWhiteSpace(rawInput))
        {
            return BadRequest("validation_error", "content or raw_config_or_uri is required.");
        }

        var parser = deps.VpnConfigParser ?? VpnConfigParser.Instance;
        var bulk = parser.ParseBulk(rawInput, req?.FallbackName);

        var imported = new List<VpnProfileResponse>(bulk.ValidConfigs.Count);
        foreach (var cfg in bulk.ValidConfigs)
        {
            var entity = VpnConfigParser.ToVpnProfile(cfg, notes: req?.Notes);
            await deps.VpnProfiles.CreateAsync(entity, ct).ConfigureAwait(false);
            imported.Add(MapResponse(entity, 0));
        }

        var errors = bulk.Errors
            .Select(e => new VpnImportErrorDto(e.LineNumber, e.RawLine, e.Reason))
            .ToArray();

        return Results.Ok(new ImportVpnsResponse(imported, errors));
    }

    private static async Task<IResult> UpdateAsync(string id, HttpContext ctx, LocalApiDependencies deps, CancellationToken ct)
    {
        if (deps.VpnProfiles is null)
        {
            return ServiceUnavailable("VPN repository is not configured.");
        }

        if (!TryParseGuid(id, out var vpnId, out var idError))
        {
            return idError!;
        }

        var existing = await deps.VpnProfiles.GetByIdAsync(vpnId, ct).ConfigureAwait(false);
        if (existing is null)
        {
            return NotFound(vpnId);
        }

        var (req, readError) = await TryReadJsonAsync<UpdateVpnRequest>(ctx, allowEmpty: false, ct).ConfigureAwait(false);
        if (readError is not null)
        {
            return readError;
        }

        if (req is null)
        {
            return BadRequest("validation_error", "Request body is required.");
        }

        if (req.Name is not null && string.IsNullOrWhiteSpace(req.Name))
        {
            return BadRequest("validation_error", "VPN name cannot be empty.");
        }

        if (!string.IsNullOrWhiteSpace(req.RawConfigOrUri))
        {
            var parser = deps.VpnConfigParser ?? VpnConfigParser.Instance;
            var parsed = parser.ParseSingle(req.RawConfigOrUri, req.Name ?? existing.Name);
            if (!parsed.Success || parsed.Config is null)
            {
                return BadRequest("invalid_vpn_config", parsed.ErrorMessage ?? "Cấu hình VPN không hợp lệ.");
            }

            existing.Protocol = parsed.Config.Protocol;
            existing.RawConfigOrUri = parsed.Config.RawConfigOrUri;
            existing.ServerAddress = parsed.Config.ServerAddress;
            existing.ServerPort = parsed.Config.ServerPort;
            if (req.Name is null && !string.IsNullOrWhiteSpace(parsed.Config.Name))
            {
                existing.Name = parsed.Config.Name;
            }
        }

        if (req.Name is not null)
        {
            existing.Name = req.Name.Trim();
        }

        if (req.Notes is not null)
        {
            existing.Notes = string.IsNullOrWhiteSpace(req.Notes) ? null : req.Notes.Trim();
        }

        await deps.VpnProfiles.UpdateAsync(existing, ct).ConfigureAwait(false);
        var usage = await deps.VpnProfiles.GetUsageCountsAsync(ct).ConfigureAwait(false);
        return Results.Ok(MapResponse(existing, usage.GetValueOrDefault(existing.Id)));
    }

    private static async Task<IResult> DeleteAsync(string id, LocalApiDependencies deps, CancellationToken ct)
    {
        if (deps.VpnProfiles is null)
        {
            return ServiceUnavailable("VPN repository is not configured.");
        }

        if (!TryParseGuid(id, out var vpnId, out var idError))
        {
            return idError!;
        }

        var existing = await deps.VpnProfiles.GetByIdAsync(vpnId, ct).ConfigureAwait(false);
        if (existing is null)
        {
            return NotFound(vpnId);
        }

        // Also check live active sessions in BrowserLauncher.
        foreach (var session in deps.BrowserLauncher.ActiveSessions)
        {
            if (session.NetworkMode != ProfileNetworkMode.Vpn)
            {
                continue;
            }

            var profile = await deps.Profiles.GetByIdAsync(session.ProfileId, ct).ConfigureAwait(false);
            if (profile?.VpnProfileId == vpnId)
            {
                return Results.Json(
                    new ApiErrorResponse(
                        "vpn_in_use",
                        $"Không thể xóa cấu hình VPN '{existing.Name}' vì hồ sơ '{profile.Name}' đang chạy sử dụng nó.",
                        ErrorCode: "vpn_in_use"),
                    LocalApiServer.JsonOptions,
                    statusCode: StatusCodes.Status409Conflict);
            }
        }

        try
        {
            await deps.VpnProfiles.DeleteAsync(vpnId, ct).ConfigureAwait(false);
            return Results.NoContent();
        }
        catch (InvalidOperationException ex)
        {
            return Results.Json(
                new ApiErrorResponse("vpn_in_use", ex.Message, ErrorCode: "vpn_in_use"),
                LocalApiServer.JsonOptions,
                statusCode: StatusCodes.Status409Conflict);
        }
    }

    private static async Task<IResult> CheckAsync(string id, LocalApiDependencies deps, CancellationToken ct)
    {
        if (deps.VpnProfiles is null || deps.VpnChecker is null)
        {
            return ServiceUnavailable("VPN checker service is not configured.");
        }

        if (!TryParseGuid(id, out var vpnId, out var idError))
        {
            return idError!;
        }

        var existing = await deps.VpnProfiles.GetByIdAsync(vpnId, ct).ConfigureAwait(false);
        if (existing is null)
        {
            return NotFound(vpnId);
        }

        var result = await deps.VpnChecker.CheckVpnAsync(vpnId, ct).ConfigureAwait(false);
        var updated = await deps.VpnProfiles.GetByIdAsync(vpnId, ct).ConfigureAwait(false) ?? existing;
        var usage = await deps.VpnProfiles.GetUsageCountsAsync(ct).ConfigureAwait(false);

        return Results.Ok(new CheckVpnResponse(
            Vpn: MapResponse(updated, usage.GetValueOrDefault(updated.Id)),
            IsOnline: result.IsOnline,
            LatencyMs: result.LatencyMs,
            ExitIp: result.ExitIp,
            CountryCode: result.CountryCode,
            Timezone: result.Timezone,
            Locale: result.Locale,
            ErrorMessage: result.ErrorMessage,
            CheckedAt: result.CheckedAt));
    }

    private static VpnProfileResponse MapResponse(VpnProfile vpn, int usageCount) =>
        new(
            Id: vpn.Id,
            Name: vpn.Name,
            Protocol: vpn.Protocol,
            ServerAddress: vpn.ServerAddress,
            ServerPort: vpn.ServerPort,
            CountryCode: vpn.CountryCode,
            Timezone: vpn.Timezone,
            Locale: vpn.Locale,
            LastCheckedIp: vpn.LastCheckedIp,
            LatencyMs: vpn.LatencyMs,
            Status: vpn.Status,
            Notes: vpn.Notes,
            UsageCount: usageCount,
            CreatedAtUtc: vpn.CreatedAtUtc,
            UpdatedAtUtc: vpn.UpdatedAtUtc);

    private static async Task<(T? Value, IResult? Error)> TryReadJsonAsync<T>(
        HttpContext context,
        bool allowEmpty,
        CancellationToken ct)
    {
        if (context.Request.ContentLength is 0)
        {
            return allowEmpty
                ? (default, null)
                : (default, BadRequest("validation_error", "Request body cannot be empty."));
        }

        using var reader = new StreamReader(context.Request.Body);
        var raw = await reader.ReadToEndAsync(ct).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(raw))
        {
            return allowEmpty
                ? (default, null)
                : (default, BadRequest("validation_error", "Request body cannot be empty."));
        }

        try
        {
            var value = JsonSerializer.Deserialize<T>(raw, LocalApiServer.JsonOptions);
            if (value is null && !allowEmpty)
            {
                return (default, BadRequest("validation_error", "Request body deserialized to null."));
            }

            return (value, null);
        }
        catch (JsonException ex)
        {
            return (default, BadRequest("invalid_json", $"Malformed JSON payload: {ex.Message}"));
        }
    }

    private static bool TryParseGuid(string raw, out Guid id, out IResult? error)
    {
        if (Guid.TryParse(raw, out id) && id != Guid.Empty)
        {
            error = null;
            return true;
        }

        error = BadRequest("invalid_vpn_id", $"Invalid VPN GUID: '{raw}'.");
        return false;
    }

    private static IResult BadRequest(string error, string message) =>
        Results.Json(new ApiErrorResponse(error, message), LocalApiServer.JsonOptions, statusCode: StatusCodes.Status400BadRequest);

    private static IResult NotFound(Guid id) =>
        Results.Json(
            new ApiErrorResponse("not_found", $"VPN profile '{id}' was not found."),
            LocalApiServer.JsonOptions,
            statusCode: StatusCodes.Status404NotFound);

    private static IResult ServiceUnavailable(string message) =>
        Results.Json(
            new ApiErrorResponse("service_unavailable", message),
            LocalApiServer.JsonOptions,
            statusCode: StatusCodes.Status503ServiceUnavailable);
}
