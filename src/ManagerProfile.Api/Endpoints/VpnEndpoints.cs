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
        api.MapGet("/templates", () => ListTemplates());
        api.MapPost("/", (HttpContext ctx, CancellationToken ct) => CreateAsync(ctx, deps, ct));
        api.MapPost("/import", (HttpContext ctx, CancellationToken ct) => ImportAsync(ctx, deps, ct));
        api.MapPost("/auto-provision", (HttpContext ctx, CancellationToken ct) => AutoProvisionAsync(ctx, deps, ct));
        api.MapPost("/auto-configure", (HttpContext ctx, CancellationToken ct) => AutoConfigureAsync(ctx, deps, ct));
        api.MapGet("/providers", (CancellationToken ct) => ListProvidersAsync(deps, ct));
        api.MapPost("/providers", (HttpContext ctx, CancellationToken ct) => CreateProviderAsync(ctx, deps, ct));
        api.MapDelete("/providers/{id}", (string id, HttpContext ctx, CancellationToken ct) => DeleteProviderAsync(id, ctx, deps, ct));
        api.MapPost("/providers/{id}/sync", (string id, CancellationToken ct) => SyncProviderAsync(id, deps, ct));
        api.MapPut("/{id}", (string id, HttpContext ctx, CancellationToken ct) => UpdateAsync(id, ctx, deps, ct));
        api.MapDelete("/{id}", (string id, CancellationToken ct) => DeleteAsync(id, deps, ct));
        api.MapPost("/{id}/check", (string id, CancellationToken ct) => CheckAsync(id, deps, ct));
    }

    private static IResult ListTemplates()
    {
        var items = VpnConfigTemplates.All
            .Select(t => new VpnTemplateResponse(t.Id, t.Name, t.Protocol, t.Description, t.Content))
            .ToArray();
        return Results.Ok(items);
    }

    private static async Task<IResult> AutoProvisionAsync(HttpContext ctx, LocalApiDependencies deps, CancellationToken ct)
    {
        if (deps.CloudflareWarpProvisioner is null || deps.VpnProfiles is null)
        {
            return ServiceUnavailable("Cloudflare WARP provisioner is not configured.");
        }

        var (req, readError) = await TryReadJsonAsync<AutoProvisionVpnRequest>(ctx, allowEmpty: true, ct).ConfigureAwait(false);
        if (readError is not null)
        {
            return readError;
        }

        var providerKey = string.IsNullOrWhiteSpace(req?.Provider) ? "cloudflare_warp" : req!.Provider!.Trim().ToLowerInvariant();
        if (providerKey is not ("cloudflare_warp" or "warp" or "cloudflarewarp"))
        {
            return BadRequest("unsupported_provider", $"Unsupported auto-provision provider '{req?.Provider}'. Supported: cloudflare_warp.");
        }

        var result = await deps.CloudflareWarpProvisioner
            .ProvisionAsync(req?.Name, req?.LicenseKey, providerId: null, ct)
            .ConfigureAwait(false);
        if (!result.Success || result.VpnProfile is null)
        {
            return Results.Json(
                new ApiErrorResponse("vpn_provision_failed", result.ErrorMessage ?? "Không thể tạo Cloudflare WARP."),
                LocalApiServer.JsonOptions,
                statusCode: StatusCodes.Status502BadGateway);
        }

        var vpn = result.VpnProfile;
        if (req?.CheckLive == true && deps.VpnChecker is not null)
        {
            await deps.VpnChecker.CheckVpnAsync(vpn.Id, ct).ConfigureAwait(false);
            vpn = await deps.VpnProfiles.GetByIdAsync(vpn.Id, ct).ConfigureAwait(false) ?? vpn;
        }

        return Results.Created($"/api/v1/vpns/{vpn.Id:D}", MapResponse(vpn, 0));
    }

    private static async Task<IResult> AutoConfigureAsync(HttpContext ctx, LocalApiDependencies deps, CancellationToken ct)
    {
        if (deps.VpnAutoConfigurator is null || deps.VpnProfiles is null)
        {
            return ServiceUnavailable("VPN auto-configurator service is not configured.");
        }

        var (req, readError) = await TryReadJsonAsync<AutoConfigureVpnRequest>(ctx, allowEmpty: true, ct).ConfigureAwait(false);
        if (readError is not null)
        {
            return readError;
        }

        var result = await deps.VpnAutoConfigurator
            .AutoConfigureForProfileAsync(
                preferExistingLive: req?.PreferExistingLive ?? true,
                runLiveCheck: req?.RunLiveCheck ?? true,
                ct)
            .ConfigureAwait(false);
        if (!result.Success || result.VpnProfile is null)
        {
            return Results.Json(
                new ApiErrorResponse("vpn_auto_configure_failed", result.ErrorMessage ?? "Không thể tự cấu hình VPN."),
                LocalApiServer.JsonOptions,
                statusCode: StatusCodes.Status502BadGateway);
        }

        var usage = await deps.VpnProfiles.GetUsageCountsAsync(ct).ConfigureAwait(false);
        return Results.Ok(new AutoConfigureVpnResponse(
            Vpn: MapResponse(result.VpnProfile, usage.GetValueOrDefault(result.VpnProfile.Id)),
            CreatedNew: result.CreatedNew,
            SourceSummary: result.SourceSummary,
            IsOnline: result.CheckResult?.IsOnline,
            LatencyMs: result.CheckResult?.LatencyMs,
            ExitIp: result.CheckResult?.ExitIp,
            CountryCode: result.CheckResult?.CountryCode));
    }

    private static async Task<IResult> ListProvidersAsync(LocalApiDependencies deps, CancellationToken ct)
    {
        if (deps.VpnProviders is null)
        {
            return ServiceUnavailable("VPN provider repository is not configured.");
        }

        var items = await deps.VpnProviders.GetAllAsync(ct).ConfigureAwait(false);
        return Results.Ok(items.Select(MapProviderResponse).ToArray());
    }

    private static async Task<IResult> CreateProviderAsync(HttpContext ctx, LocalApiDependencies deps, CancellationToken ct)
    {
        if (deps.VpnProviders is null)
        {
            return ServiceUnavailable("VPN provider repository is not configured.");
        }

        var (req, readError) = await TryReadJsonAsync<CreateVpnProviderRequest>(ctx, allowEmpty: false, ct).ConfigureAwait(false);
        if (readError is not null)
        {
            return readError;
        }

        if (req is null || string.IsNullOrWhiteSpace(req.Name))
        {
            return BadRequest("validation_error", "Provider name is required.");
        }

        var type = req.ProviderType ?? VpnProviderType.SubscriptionUrl;
        if (!Enum.IsDefined(type))
        {
            return BadRequest("validation_error", $"Unsupported provider_type: '{type}'.");
        }

        if (type == VpnProviderType.SubscriptionUrl && string.IsNullOrWhiteSpace(req.SubscriptionUrl))
        {
            return BadRequest("validation_error", "subscription_url is required for SubscriptionUrl providers.");
        }

        if (!string.IsNullOrWhiteSpace(req.SubscriptionUrl) &&
            (!Uri.TryCreate(req.SubscriptionUrl.Trim(), UriKind.Absolute, out var subUri) ||
             (subUri.Scheme != Uri.UriSchemeHttp && subUri.Scheme != Uri.UriSchemeHttps)))
        {
            return BadRequest("validation_error", "subscription_url must be a valid http:// or https:// URL.");
        }

        var provider = new VpnProvider
        {
            Name = req.Name.Trim(),
            ProviderType = type,
            SubscriptionUrl = string.IsNullOrWhiteSpace(req.SubscriptionUrl) ? null : req.SubscriptionUrl.Trim(),
            ApiKeyOrToken = string.IsNullOrWhiteSpace(req.ApiKeyOrToken) ? null : req.ApiKeyOrToken.Trim(),
            AutoSyncEnabled = req.AutoSyncEnabled ?? false,
        };

        await deps.VpnProviders.CreateAsync(provider, ct).ConfigureAwait(false);
        return Results.Created($"/api/v1/vpns/providers/{provider.Id:D}", MapProviderResponse(provider));
    }

    private static async Task<IResult> DeleteProviderAsync(string id, HttpContext ctx, LocalApiDependencies deps, CancellationToken ct)
    {
        if (deps.VpnProviders is null)
        {
            return ServiceUnavailable("VPN provider repository is not configured.");
        }

        if (!TryParseGuid(id, out var providerId, out var idError))
        {
            return idError!;
        }

        var deleteVpns = ctx.Request.Query.TryGetValue("delete_vpns", out var rawFlag) &&
                         bool.TryParse(rawFlag.ToString(), out var parsedFlag) &&
                         parsedFlag;

        var deleted = await deps.VpnProviders.DeleteAsync(providerId, deleteVpns, ct).ConfigureAwait(false);
        return deleted ? Results.NoContent() : NotFound(providerId);
    }

    private static async Task<IResult> SyncProviderAsync(string id, LocalApiDependencies deps, CancellationToken ct)
    {
        if (deps.VpnProviders is null || deps.VpnProviderSyncService is null)
        {
            return ServiceUnavailable("VPN provider sync service is not configured.");
        }

        if (!TryParseGuid(id, out var providerId, out var idError))
        {
            return idError!;
        }

        var existing = await deps.VpnProviders.GetByIdAsync(providerId, ct).ConfigureAwait(false);
        if (existing is null)
        {
            return NotFound(providerId);
        }

        var result = await deps.VpnProviderSyncService.SyncProviderAsync(providerId, ct).ConfigureAwait(false);
        return Results.Ok(new SyncVpnProviderResponse(
            Success: result.Success,
            ProviderId: result.ProviderId,
            AddedCount: result.AddedCount,
            UpdatedCount: result.UpdatedCount,
            SkippedErrorCount: result.SkippedErrorCount,
            Errors: result.Errors,
            Summary: result.Summary));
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

    private static VpnProviderResponse MapProviderResponse(VpnProvider provider) =>
        new(
            Id: provider.Id,
            Name: provider.Name,
            ProviderType: provider.ProviderType,
            HasSubscriptionUrl: !string.IsNullOrWhiteSpace(provider.SubscriptionUrl),
            HasApiKeyOrToken: !string.IsNullOrWhiteSpace(provider.ApiKeyOrToken),
            AutoSyncEnabled: provider.AutoSyncEnabled,
            LastSyncedAtUtc: provider.LastSyncedAtUtc,
            LastSyncStatus: provider.LastSyncStatus,
            SyncedCount: provider.SyncedCount,
            CreatedAtUtc: provider.CreatedAtUtc,
            UpdatedAtUtc: provider.UpdatedAtUtc);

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
