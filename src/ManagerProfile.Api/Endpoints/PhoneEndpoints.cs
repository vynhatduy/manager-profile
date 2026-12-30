using System.Text.Json;
using ManagerProfile.Api.Models;
using ManagerProfile.Core.Entities;
using ManagerProfile.Core.Enums;
using ManagerProfile.Core.Models;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace ManagerProfile.Api.Endpoints;

internal static class PhoneEndpoints
{
    public static void Map(IEndpointRouteBuilder app, LocalApiDependencies deps)
    {
        var phones = app.MapGroup("/api/v1/phones");

        phones.MapGet("/providers", (CancellationToken ct) =>
            ListProvidersAsync(deps, ct));

        phones.MapGet("/app-catalog", (CancellationToken ct) =>
            GetAppCatalogAsync(deps, ct));

        phones.MapGet("/", (HttpContext context, CancellationToken ct) =>
            ListPhonesAsync(context, deps, ct));

        phones.MapGet("/{id}", (string id, CancellationToken ct) =>
            GetPhoneAsync(id, deps, ct));

        phones.MapPost("/", (HttpContext context, CancellationToken ct) =>
            CreatePhoneAsync(context, deps, ct));

        phones.MapPut("/{id}", (string id, HttpContext context, CancellationToken ct) =>
            UpdatePhoneAsync(id, context, deps, ct));

        phones.MapDelete("/{id}", (string id, HttpContext context, CancellationToken ct) =>
            DeletePhoneAsync(id, context, deps, ct));

        phones.MapPost("/{id}/start", (string id, CancellationToken ct) =>
            StartPhoneAsync(id, deps, ct));

        phones.MapPost("/{id}/stop", (string id, CancellationToken ct) =>
            StopPhoneAsync(id, deps, ct));

        phones.MapPost("/{id}/reboot", (string id, CancellationToken ct) =>
            RebootPhoneAsync(id, deps, ct));

        phones.MapGet("/{id}/status", (string id, CancellationToken ct) =>
            GetPhoneStatusAsync(id, deps, ct));

        phones.MapGet("/{id}/apps", (string id, CancellationToken ct) =>
            ListAppsAsync(id, deps, ct));

        phones.MapPost("/{id}/apps/install", (string id, HttpContext context, CancellationToken ct) =>
            InstallAppAsync(id, context, deps, ct));

        phones.MapPost("/{id}/input", (string id, HttpContext context, CancellationToken ct) =>
            SendInputAsync(id, context, deps, ct));

        phones.MapGet("/{id}/screenshot", (string id, CancellationToken ct) =>
            CaptureScreenAsync(id, deps, ct));
    }

    private static async Task<IResult> GetAppCatalogAsync(LocalApiDependencies deps, CancellationToken ct)
    {
        if (deps.PhoneAppCatalog is null)
        {
            return ServiceUnavailable();
        }

        var catalog = await deps.PhoneAppCatalog.GetCatalogAsync(ct).ConfigureAwait(false);
        return Results.Ok(catalog);
    }

    private static async Task<IResult> ListProvidersAsync(LocalApiDependencies deps, CancellationToken ct)
    {
        if (deps.PhoneManager is null)
        {
            return ServiceUnavailable();
        }

        var items = await deps.PhoneManager.GetProvidersAsync(ct).ConfigureAwait(false);
        var response = items.Select(i => new PhoneProviderResponse(
            Id: i.Config.Id,
            Name: i.Config.Name,
            ProviderType: i.Config.ProviderType,
            SupportedOs: i.Config.SupportedOs,
            BaseUrl: i.Config.BaseUrl,
            IsBuiltIn: i.Config.IsBuiltIn,
            IsEnabled: i.Config.IsEnabled,
            Capabilities: i.Capabilities,
            CreatedAtUtc: i.Config.CreatedAtUtc,
            UpdatedAtUtc: i.Config.UpdatedAtUtc)).ToArray();

        return Results.Ok(response);
    }

    private static async Task<IResult> ListPhonesAsync(
        HttpContext context,
        LocalApiDependencies deps,
        CancellationToken ct)
    {
        if (deps.PhoneManager is null)
        {
            return ServiceUnavailable();
        }

        var query = context.Request.Query;
        PhoneOsType? osFilter = null;
        var rawOs = FirstQueryValue(query, "os", "osType", "os_type");
        if (!string.IsNullOrWhiteSpace(rawOs))
        {
            if (!Enum.TryParse<PhoneOsType>(rawOs, ignoreCase: true, out var parsedOs) || !Enum.IsDefined(parsedOs))
            {
                return BadRequest("invalid_os", $"Invalid os value: '{rawOs}'. Expected Android or iOS.");
            }

            osFilter = parsedOs;
        }

        Guid? providerIdFilter = null;
        var rawProviderId = FirstQueryValue(query, "providerId", "provider_id");
        if (!string.IsNullOrWhiteSpace(rawProviderId))
        {
            if (!Guid.TryParse(rawProviderId, out var parsedProviderId))
            {
                return BadRequest("invalid_provider_id", $"Invalid providerId GUID: '{rawProviderId}'.");
            }

            providerIdFilter = parsedProviderId;
        }

        Guid? groupIdFilter = null;
        var rawGroupId = FirstQueryValue(query, "groupId", "group_id");
        if (!string.IsNullOrWhiteSpace(rawGroupId))
        {
            if (!Guid.TryParse(rawGroupId, out var parsedGroupId))
            {
                return BadRequest("invalid_group_id", $"Invalid groupId GUID: '{rawGroupId}'.");
            }

            groupIdFilter = parsedGroupId;
        }

        PhoneStatus? statusFilter = null;
        var rawStatus = FirstQueryValue(query, "status");
        if (!string.IsNullOrWhiteSpace(rawStatus))
        {
            if (!Enum.TryParse<PhoneStatus>(rawStatus, ignoreCase: true, out var parsedStatus) || !Enum.IsDefined(parsedStatus))
            {
                return BadRequest("invalid_status", $"Invalid status value: '{rawStatus}'.");
            }

            statusFilter = parsedStatus;
        }

        var search = FirstQueryValue(query, "search");
        var list = await deps.PhoneManager.ListAsync(
            new PhoneQueryFilter(osFilter, providerIdFilter, groupIdFilter, statusFilter, search),
            ct).ConfigureAwait(false);

        return Results.Ok(list.Select(MapResponse).ToArray());
    }

    private static async Task<IResult> GetPhoneAsync(string id, LocalApiDependencies deps, CancellationToken ct)
    {
        if (deps.PhoneManager is null)
        {
            return ServiceUnavailable();
        }

        if (!TryParsePhoneId(id, out var phoneId, out var error))
        {
            return error!;
        }

        var phone = await deps.PhoneManager.GetByIdAsync(phoneId, ct).ConfigureAwait(false);
        return phone is null ? NotFound(phoneId) : Results.Ok(MapResponse(phone));
    }

    private static async Task<IResult> CreatePhoneAsync(
        HttpContext context,
        LocalApiDependencies deps,
        CancellationToken ct)
    {
        if (deps.PhoneManager is null)
        {
            return ServiceUnavailable();
        }

        var (req, readError) = await TryReadJsonAsync<CreatePhoneApiRequest>(context, allowEmpty: true, ct)
            .ConfigureAwait(false);
        if (readError is not null)
        {
            return readError;
        }

        req ??= new CreatePhoneApiRequest();

        if (!TryParseNetworkMode(req.NetworkMode, out var parsedMode, out var modeError))
        {
            return modeError!;
        }

        try
        {
            var created = await deps.PhoneManager.CreateAsync(new CreatePhoneProfileRequest
            {
                Name = req.Name,
                OsType = req.OsType,
                ProviderId = req.ProviderId,
                RemoteDeviceId = req.RemoteDeviceId,
                GroupId = req.GroupId,
                ProxyId = req.ProxyId,
                NetworkMode = parsedMode,
                VpnProfileId = req.VpnProfileId,
                UseSimulatedSim = req.UseSimulatedSim ?? false,
                TagIds = req.TagIds,
                Notes = req.Notes,
                Seed = req.Seed,
                PreferredBrand = req.PreferredBrand,
                Timezone = req.Timezone,
                Locale = req.Locale,
                DeviceSpec = req.DeviceSpec,
                RamMode = req.RamMode ?? PhoneRamOptimizationMode.Balanced,
                BootstrapApps = req.BootstrapApps,
            }, ct).ConfigureAwait(false);

            return Results.Created($"/api/v1/phones/{created.Id:D}", MapResponse(created));
        }
        catch (ArgumentException ex)
        {
            return BadRequest("validation_error", ex.Message);
        }
    }

    private static async Task<IResult> UpdatePhoneAsync(
        string id,
        HttpContext context,
        LocalApiDependencies deps,
        CancellationToken ct)
    {
        if (deps.PhoneManager is null)
        {
            return ServiceUnavailable();
        }

        if (!TryParsePhoneId(id, out var phoneId, out var idError))
        {
            return idError!;
        }

        var (req, readError) = await TryReadJsonAsync<UpdatePhoneApiRequest>(context, allowEmpty: false, ct)
            .ConfigureAwait(false);
        if (readError is not null)
        {
            return readError;
        }

        if (req is null)
        {
            return BadRequest("validation_error", "Request body is required.");
        }

        if (!TryParseNetworkMode(req.NetworkMode, out var parsedMode, out var modeError))
        {
            return modeError!;
        }

        try
        {
            var updated = await deps.PhoneManager.UpdateAsync(phoneId, new UpdatePhoneProfileRequest
            {
                Name = req.Name,
                ProviderId = req.ProviderId,
                GroupId = req.GroupId,
                ProxyId = req.ProxyId,
                NetworkMode = parsedMode,
                VpnProfileId = req.VpnProfileId,
                UseSimulatedSim = req.UseSimulatedSim,
                RemoteDeviceId = req.RemoteDeviceId,
                TagIds = req.TagIds,
                Notes = req.Notes,
                DeviceSpec = req.DeviceSpec,
                RamMode = req.RamMode,
                BootstrapApps = req.BootstrapApps,
            }, ct).ConfigureAwait(false);

            return Results.Ok(MapResponse(updated));
        }
        catch (KeyNotFoundException)
        {
            return NotFound(phoneId);
        }
        catch (ArgumentException ex)
        {
            return BadRequest("validation_error", ex.Message);
        }
    }

    private static async Task<IResult> DeletePhoneAsync(
        string id,
        HttpContext context,
        LocalApiDependencies deps,
        CancellationToken ct)
    {
        if (deps.PhoneManager is null)
        {
            return ServiceUnavailable();
        }

        if (!TryParsePhoneId(id, out var phoneId, out var idError))
        {
            return idError!;
        }

        var force = ParseBoolQuery(context.Request.Query, "force");
        try
        {
            var deleted = await deps.PhoneManager.DeleteAsync(phoneId, force, ct).ConfigureAwait(false);
            return deleted ? Results.NoContent() : NotFound(phoneId);
        }
        catch (InvalidOperationException ex)
        {
            return Conflict("phone_running", ex.Message);
        }
    }

    private static async Task<IResult> StartPhoneAsync(string id, LocalApiDependencies deps, CancellationToken ct)
    {
        if (deps.PhoneManager is null)
        {
            return ServiceUnavailable();
        }

        if (!TryParsePhoneId(id, out var phoneId, out var idError))
        {
            return idError!;
        }

        try
        {
            var session = await deps.PhoneManager.StartAsync(phoneId, ct).ConfigureAwait(false);
            return Results.Ok(new PhoneLifecycleResponse(
                PhoneId: session.PhoneId,
                ProviderType: session.ProviderType,
                Status: session.Status,
                ControlEndpoint: session.ControlEndpoint,
                ProxyLocalPort: session.ProxyLocalPort,
                StartedAtUtc: session.StartedAtUtc));
        }
        catch (KeyNotFoundException)
        {
            return NotFound(phoneId);
        }
        catch (NotSupportedException ex)
        {
            return NotImplemented(ex.Message);
        }
        catch (VpnUnreachableException ex)
        {
            return Results.Json(
                new ApiErrorResponse("vpn_unreachable", ex.Message, ErrorCode: "vpn_unreachable"),
                LocalApiServer.JsonOptions,
                statusCode: StatusCodes.Status502BadGateway);
        }
        catch (VpnBinaryMissingException ex)
        {
            return Results.Json(
                new ApiErrorResponse("vpn_binary_missing", ex.Message, ErrorCode: "vpn_binary_missing"),
                LocalApiServer.JsonOptions,
                statusCode: StatusCodes.Status503ServiceUnavailable);
        }
        catch (InvalidOperationException ex)
        {
            return Conflict("phone_already_running", ex.Message);
        }
    }

    private static async Task<IResult> StopPhoneAsync(string id, LocalApiDependencies deps, CancellationToken ct)
    {
        if (deps.PhoneManager is null)
        {
            return ServiceUnavailable();
        }

        if (!TryParsePhoneId(id, out var phoneId, out var idError))
        {
            return idError!;
        }

        try
        {
            var stopped = await deps.PhoneManager.StopAsync(phoneId, ct).ConfigureAwait(false);
            return Results.Ok(new PhoneStopResponse(phoneId, stopped, PhoneStatus.Stopped));
        }
        catch (KeyNotFoundException)
        {
            return NotFound(phoneId);
        }
        catch (NotSupportedException ex)
        {
            return NotImplemented(ex.Message);
        }
    }

    private static async Task<IResult> RebootPhoneAsync(string id, LocalApiDependencies deps, CancellationToken ct)
    {
        if (deps.PhoneManager is null)
        {
            return ServiceUnavailable();
        }

        if (!TryParsePhoneId(id, out var phoneId, out var idError))
        {
            return idError!;
        }

        try
        {
            var session = await deps.PhoneManager.RebootAsync(phoneId, ct).ConfigureAwait(false);
            return Results.Ok(new PhoneLifecycleResponse(
                PhoneId: session.PhoneId,
                ProviderType: session.ProviderType,
                Status: session.Status,
                ControlEndpoint: session.ControlEndpoint,
                ProxyLocalPort: session.ProxyLocalPort,
                StartedAtUtc: session.StartedAtUtc));
        }
        catch (KeyNotFoundException)
        {
            return NotFound(phoneId);
        }
        catch (NotSupportedException ex)
        {
            return NotImplemented(ex.Message);
        }
        catch (InvalidOperationException ex)
        {
            return Conflict("phone_not_running", ex.Message);
        }
    }

    private static async Task<IResult> GetPhoneStatusAsync(string id, LocalApiDependencies deps, CancellationToken ct)
    {
        if (deps.PhoneManager is null)
        {
            return ServiceUnavailable();
        }

        if (!TryParsePhoneId(id, out var phoneId, out var idError))
        {
            return idError!;
        }

        var phone = await deps.PhoneManager.GetByIdAsync(phoneId, ct).ConfigureAwait(false);
        if (phone is null)
        {
            return NotFound(phoneId);
        }

        var session = deps.PhoneManager.GetSession(phoneId);
        PhoneTelemetry? telemetry = null;
        if (session is not null)
        {
            try
            {
                telemetry = await deps.PhoneManager.GetTelemetryAsync(phoneId, ct).ConfigureAwait(false);
            }
            catch (NotSupportedException)
            {
            }
        }

        return Results.Ok(new PhoneStatusResponse(
            PhoneId: phoneId,
            Status: session?.Status ?? phone.Status,
            ControlEndpoint: session?.ControlEndpoint,
            ProxyLocalPort: session?.ProxyLocalPort,
            StartedAtUtc: session?.StartedAtUtc ?? phone.LastStartedAtUtc,
            Telemetry: telemetry));
    }

    private static async Task<IResult> ListAppsAsync(string id, LocalApiDependencies deps, CancellationToken ct)
    {
        if (deps.PhoneManager is null)
        {
            return ServiceUnavailable();
        }

        if (!TryParsePhoneId(id, out var phoneId, out var idError))
        {
            return idError!;
        }

        try
        {
            var apps = await deps.PhoneManager.ListAppsAsync(phoneId, ct).ConfigureAwait(false);
            return Results.Ok(apps);
        }
        catch (KeyNotFoundException)
        {
            return NotFound(phoneId);
        }
        catch (NotSupportedException ex)
        {
            return NotImplemented(ex.Message);
        }
        catch (InvalidOperationException ex)
        {
            return Conflict("phone_not_started", ex.Message);
        }
    }

    private static async Task<IResult> InstallAppAsync(
        string id,
        HttpContext context,
        LocalApiDependencies deps,
        CancellationToken ct)
    {
        if (deps.PhoneManager is null)
        {
            return ServiceUnavailable();
        }

        if (!TryParsePhoneId(id, out var phoneId, out var idError))
        {
            return idError!;
        }

        var (req, readError) = await TryReadJsonAsync<PhoneInstallAppApiRequest>(context, allowEmpty: false, ct)
            .ConfigureAwait(false);
        if (readError is not null)
        {
            return readError;
        }

        if (req is null || string.IsNullOrWhiteSpace(req.PackageId) || string.IsNullOrWhiteSpace(req.DisplayName))
        {
            return BadRequest("validation_error", "package_id and display_name are required.");
        }

        try
        {
            var installed = await deps.PhoneManager.InstallAppAsync(
                phoneId,
                new PhoneInstallAppRequest(req.PackageId, req.DisplayName, req.Version ?? "1.0.0", req.SourcePath),
                ct).ConfigureAwait(false);
            return Results.Created($"/api/v1/phones/{phoneId:D}/apps", installed);
        }
        catch (KeyNotFoundException)
        {
            return NotFound(phoneId);
        }
        catch (NotSupportedException ex)
        {
            return NotImplemented(ex.Message);
        }
        catch (ArgumentException ex)
        {
            return BadRequest("validation_error", ex.Message);
        }
        catch (InvalidOperationException ex)
        {
            return Conflict("install_failed", ex.Message);
        }
    }

    private static async Task<IResult> SendInputAsync(
        string id,
        HttpContext context,
        LocalApiDependencies deps,
        CancellationToken ct)
    {
        if (deps.PhoneManager is null)
        {
            return ServiceUnavailable();
        }

        if (!TryParsePhoneId(id, out var phoneId, out var idError))
        {
            return idError!;
        }

        var (req, readError) = await TryReadJsonAsync<PhoneInputApiRequest>(context, allowEmpty: false, ct)
            .ConfigureAwait(false);
        if (readError is not null)
        {
            return readError;
        }

        if (req is null)
        {
            return BadRequest("validation_error", "Request body is required.");
        }

        try
        {
            await deps.PhoneManager.SendInputAsync(
                phoneId,
                new PhoneInputCommand(
                    CommandType: req.CommandType,
                    X: req.X,
                    Y: req.Y,
                    EndX: req.EndX,
                    EndY: req.EndY,
                    DurationMs: req.DurationMs,
                    Text: req.Text,
                    KeyEvent: req.KeyEvent),
                ct).ConfigureAwait(false);

            return Results.Ok(new PhoneInputAckResponse(phoneId, true, req.CommandType));
        }
        catch (KeyNotFoundException)
        {
            return NotFound(phoneId);
        }
        catch (NotSupportedException ex)
        {
            return NotImplemented(ex.Message);
        }
        catch (ArgumentException ex)
        {
            return BadRequest("validation_error", ex.Message);
        }
        catch (InvalidOperationException ex)
        {
            return Conflict("phone_not_running", ex.Message);
        }
    }

    private static async Task<IResult> CaptureScreenAsync(string id, LocalApiDependencies deps, CancellationToken ct)
    {
        if (deps.PhoneManager is null)
        {
            return ServiceUnavailable();
        }

        if (!TryParsePhoneId(id, out var phoneId, out var idError))
        {
            return idError!;
        }

        try
        {
            var capture = await deps.PhoneManager.CaptureScreenAsync(phoneId, ct).ConfigureAwait(false);
            return Results.File(capture.PngBytes, contentType: "image/png");
        }
        catch (KeyNotFoundException)
        {
            return NotFound(phoneId);
        }
        catch (NotSupportedException ex)
        {
            return NotImplemented(ex.Message);
        }
        catch (InvalidOperationException ex)
        {
            return Conflict("phone_not_started", ex.Message);
        }
    }

    private static PhoneProfileResponse MapResponse(PhoneProfile phone) => new(
        Id: phone.Id,
        Name: phone.Name,
        OsType: phone.OsType,
        ProviderId: phone.ProviderId,
        RemoteDeviceId: phone.RemoteDeviceId,
        GroupId: phone.GroupId,
        ProxyId: phone.ProxyId,
        TagIds: phone.Tags,
        Notes: phone.Notes,
        DataDirectory: phone.DataDirectory,
        DeviceSpec: phone.DeviceSpec,
        Status: phone.Status,
        CreatedAtUtc: phone.CreatedAtUtc,
        UpdatedAtUtc: phone.UpdatedAtUtc,
        LastStartedAtUtc: phone.LastStartedAtUtc,
        RamMode: phone.RamMode,
        BootstrapApps: phone.BootstrapApps,
        InstalledBootstrapApps: phone.InstalledBootstrapApps,
        NetworkMode: FormatNetworkMode(phone.NetworkMode),
        VpnProfileId: phone.VpnProfileId,
        UseSimulatedSim: phone.UseSimulatedSim);

    private static string FormatNetworkMode(ProfileNetworkMode mode) => mode switch
    {
        ProfileNetworkMode.Proxy => "proxy",
        ProfileNetworkMode.Vpn => "vpn",
        _ => "direct",
    };

    private static bool TryParseNetworkMode(string? raw, out ProfileNetworkMode? mode, out IResult? error)
    {
        error = null;
        if (string.IsNullOrWhiteSpace(raw))
        {
            mode = null;
            return true;
        }

        switch (raw.Trim().ToLowerInvariant())
        {
            case "direct":
                mode = ProfileNetworkMode.Direct;
                return true;
            case "proxy":
                mode = ProfileNetworkMode.Proxy;
                return true;
            case "vpn":
                mode = ProfileNetworkMode.Vpn;
                return true;
            default:
                mode = null;
                error = BadRequest("validation_error", $"Invalid network_mode value: '{raw}'. Expected 'direct', 'proxy', or 'vpn'.");
                return false;
        }
    }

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

    private static bool TryParsePhoneId(string raw, out Guid phoneId, out IResult? error)
    {
        if (Guid.TryParse(raw, out phoneId) && phoneId != Guid.Empty)
        {
            error = null;
            return true;
        }

        error = BadRequest("invalid_phone_id", $"Invalid phone GUID: '{raw}'.");
        return false;
    }

    private static string? FirstQueryValue(IQueryCollection query, params string[] keys)
    {
        foreach (var key in keys)
        {
            if (query.TryGetValue(key, out var values) && !string.IsNullOrWhiteSpace(values.ToString()))
            {
                return values.ToString();
            }
        }

        return null;
    }

    private static bool ParseBoolQuery(IQueryCollection query, string key) =>
        query.TryGetValue(key, out var values) &&
        bool.TryParse(values.ToString(), out var parsed) &&
        parsed;

    private static IResult BadRequest(string error, string message, IReadOnlyList<string>? details = null) =>
        Results.Json(new ApiErrorResponse(error, message, details), LocalApiServer.JsonOptions, statusCode: StatusCodes.Status400BadRequest);

    private static IResult NotFound(Guid phoneId) =>
        Results.Json(
            new ApiErrorResponse("not_found", $"Phone profile '{phoneId}' was not found."),
            LocalApiServer.JsonOptions,
            statusCode: StatusCodes.Status404NotFound);

    private static IResult Conflict(string error, string message) =>
        Results.Json(new ApiErrorResponse(error, message), LocalApiServer.JsonOptions, statusCode: StatusCodes.Status409Conflict);

    private static IResult NotImplemented(string message) =>
        Results.Json(new ApiErrorResponse("provider_not_supported", message), LocalApiServer.JsonOptions, statusCode: StatusCodes.Status501NotImplemented);

    private static IResult ServiceUnavailable() =>
        Results.Json(
            new ApiErrorResponse("phone_service_unavailable", "Cloud Phone service is not configured on this API instance."),
            LocalApiServer.JsonOptions,
            statusCode: StatusCodes.Status503ServiceUnavailable);
}
