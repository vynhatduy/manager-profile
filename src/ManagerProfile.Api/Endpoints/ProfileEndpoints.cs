using System.Reflection;
using System.Text.Json;
using ManagerProfile.Api.Models;
using ManagerProfile.Core.Entities;
using ManagerProfile.Core.Enums;
using ManagerProfile.Core.Fingerprint;
using ManagerProfile.Core.Launching;
using ManagerProfile.Core.Models;
using ManagerProfile.Core.Proxies;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

namespace ManagerProfile.Api.Endpoints;

internal static class ProfileEndpoints
{
    private static readonly string AppVersion =
        Assembly.GetExecutingAssembly().GetName().Version?.ToString() ?? "1.0.0";

    public static void Map(
        IEndpointRouteBuilder app,
        LocalApiDependencies deps,
        ILocalApiServer server,
        bool defaultHeadless = false)
    {
        var api = app.MapGroup("/api/v1");

        api.MapGet("/health", () => Results.Ok(new HealthResponse(
            Status: "ok",
            Version: AppVersion,
            ActiveSessions: deps.BrowserLauncher.ActiveSessions.Count,
            ListeningUrl: server.ListeningUrl ?? string.Empty,
            Timestamp: DateTimeOffset.UtcNow)));

        api.MapGet("/profiles", (HttpContext context, CancellationToken ct) =>
            ListProfilesAsync(context, deps, ct));

        api.MapGet("/profiles/trash", (CancellationToken ct) =>
            ListTrashedProfilesAsync(deps, ct));

        api.MapDelete("/profiles/trash", (CancellationToken ct) =>
            EmptyTrashAsync(deps, ct));

        api.MapPost("/profiles/clean-cache", (HttpContext context, CancellationToken ct) =>
            CleanProfilesCacheAsync(context, deps, ct));

        api.MapGet("/profiles/{id}", (string id, CancellationToken ct) =>
            GetProfileAsync(id, deps, ct));

        api.MapPost("/profiles", (HttpContext context, CancellationToken ct) =>
            CreateProfileAsync(context, deps, ct));

        api.MapPut("/profiles/{id}", (string id, HttpContext context, CancellationToken ct) =>
            UpdateProfileAsync(id, context, deps, ct));

        api.MapDelete("/profiles/{id}", (string id, HttpContext context, CancellationToken ct) =>
            DeleteProfileAsync(id, context, deps, ct));

        api.MapPost("/profiles/{id}/restore", (string id, CancellationToken ct) =>
            RestoreProfileAsync(id, deps, ct));

        api.MapPost("/profiles/{id}/clean-cache", (string id, CancellationToken ct) =>
            CleanProfileCacheAsync(id, deps, ct));

        api.MapPost("/profiles/{id}/start", (string id, HttpContext context, CancellationToken ct) =>
            StartProfileAsync(id, context, deps, defaultHeadless, ct));

        api.MapPost("/profiles/{id}/stop", (string id, CancellationToken ct) =>
            StopProfileAsync(id, deps, ct));

        api.MapPost("/profiles/{id}/rotate-proxy", (string id, CancellationToken ct) =>
            RotateProfileProxyAsync(id, deps, ct));

        api.MapGet("/profiles/{id}/status", (string id, CancellationToken ct) =>
            GetProfileStatusAsync(id, deps, ct));
    }

    private static async Task<IResult> ListProfilesAsync(
        HttpContext context,
        LocalApiDependencies deps,
        CancellationToken ct)
    {
        var query = context.Request.Query;
        var rawGroupId = FirstQueryValue(query, "groupId", "group_id");
        Guid? groupIdFilter = null;
        if (!string.IsNullOrWhiteSpace(rawGroupId))
        {
            if (!Guid.TryParse(rawGroupId, out var parsedGroupId))
            {
                return BadRequest("invalid_group_id", $"Invalid groupId GUID: '{rawGroupId}'.");
            }

            groupIdFilter = parsedGroupId;
        }

        var rawStatus = FirstQueryValue(query, "status");
        ProfileStatus? statusFilter = null;
        if (!string.IsNullOrWhiteSpace(rawStatus))
        {
            if (!Enum.TryParse<ProfileStatus>(rawStatus, ignoreCase: true, out var parsedStatus) ||
                !Enum.IsDefined(parsedStatus))
            {
                return BadRequest("invalid_status", $"Invalid status value: '{rawStatus}'.");
            }

            statusFilter = parsedStatus;
        }

        var rawTag = FirstQueryValue(query, "tag");
        var search = FirstQueryValue(query, "search");

        IReadOnlyList<Profile> profiles;
        if (!string.IsNullOrWhiteSpace(rawTag))
        {
            Guid? tagId = Guid.TryParse(rawTag, out var parsedTagId)
                ? parsedTagId
                : (await deps.Tags.GetByNameAsync(rawTag.Trim(), ct).ConfigureAwait(false))?.Id;

            if (tagId is null)
            {
                return Results.Ok(Array.Empty<ProfileResponse>());
            }

            profiles = await deps.Profiles.GetByTagAsync(tagId.Value, ct).ConfigureAwait(false);
        }
        else if (!string.IsNullOrWhiteSpace(search))
        {
            profiles = await deps.Profiles.SearchAsync(search, ct).ConfigureAwait(false);
        }
        else if (groupIdFilter.HasValue)
        {
            profiles = await deps.Profiles.GetByGroupAsync(groupIdFilter.Value, ct).ConfigureAwait(false);
        }
        else if (statusFilter.HasValue)
        {
            profiles = await deps.Profiles.GetByStatusAsync(statusFilter.Value, ct).ConfigureAwait(false);
        }
        else
        {
            profiles = await deps.Profiles.GetAllAsync(ct).ConfigureAwait(false);
        }

        var filtered = profiles.AsEnumerable();
        if (groupIdFilter.HasValue)
        {
            filtered = filtered.Where(p => p.GroupId == groupIdFilter.Value);
        }

        if (statusFilter.HasValue)
        {
            filtered = filtered.Where(p => p.Status == statusFilter.Value);
        }

        if (!string.IsNullOrWhiteSpace(search))
        {
            var term = search.Trim();
            filtered = filtered.Where(p =>
                p.Name.Contains(term, StringComparison.OrdinalIgnoreCase) ||
                (!string.IsNullOrEmpty(p.Notes) && p.Notes.Contains(term, StringComparison.OrdinalIgnoreCase)));
        }

        var result = new List<ProfileResponse>();
        foreach (var profile in filtered)
        {
            result.Add(await MapProfileResponseAsync(profile, deps, ct).ConfigureAwait(false));
        }

        return Results.Ok(result);
    }

    private static async Task<IResult> ListTrashedProfilesAsync(
        LocalApiDependencies deps,
        CancellationToken ct)
    {
        var trashed = await deps.Profiles.GetDeletedAsync(ct).ConfigureAwait(false);
        var result = new List<ProfileResponse>(trashed.Count);
        foreach (var profile in trashed)
        {
            result.Add(await MapProfileResponseAsync(profile, deps, ct).ConfigureAwait(false));
        }

        return Results.Ok(result);
    }

    private static async Task<IResult> EmptyTrashAsync(
        LocalApiDependencies deps,
        CancellationToken ct)
    {
        var trashed = await deps.Profiles.GetDeletedAsync(ct).ConfigureAwait(false);
        var deletedCount = 0;
        var deletedStorageCount = 0;

        foreach (var profile in trashed)
        {
            if (deps.BrowserLauncher.GetSession(profile.Id) is not null)
            {
                await deps.BrowserLauncher.StopAsync(profile.Id, ct).ConfigureAwait(false);
            }

            if (await deps.Profiles.HardDeleteAsync(profile.Id, ct).ConfigureAwait(false))
            {
                deletedCount++;
            }

            if (await deps.ProfileStorage.DeleteUserDataDirectoryAsync(profile.Id, profile.BrowserEngine, ct).ConfigureAwait(false))
            {
                deletedStorageCount++;
            }
        }

        return Results.Ok(new EmptyTrashResponse(deletedCount, deletedStorageCount));
    }

    private static async Task<IResult> RestoreProfileAsync(
        string id,
        LocalApiDependencies deps,
        CancellationToken ct)
    {
        if (!TryParseProfileId(id, out var profileId, out var idError))
        {
            return idError!;
        }

        var profile = await deps.Profiles.GetByIdAsync(profileId, ct).ConfigureAwait(false);
        if (profile is null)
        {
            return NotFound(profileId);
        }

        if (!profile.DeletedAtUtc.HasValue)
        {
            return Conflict("profile_not_in_trash", $"Profile '{profileId}' is not in the trash.");
        }

        await deps.Profiles.RestoreAsync(profileId, ct).ConfigureAwait(false);
        var restored = await deps.Profiles.GetByIdAsync(profileId, ct).ConfigureAwait(false);
        if (restored is null)
        {
            return NotFound(profileId);
        }

        return Results.Ok(await MapProfileResponseAsync(restored, deps, ct).ConfigureAwait(false));
    }

    private static async Task<IResult> CleanProfileCacheAsync(
        string id,
        LocalApiDependencies deps,
        CancellationToken ct)
    {
        if (!TryParseProfileId(id, out var profileId, out var idError))
        {
            return idError!;
        }

        var profile = await deps.Profiles.GetByIdAsync(profileId, ct).ConfigureAwait(false);
        if (profile is null || profile.DeletedAtUtc.HasValue)
        {
            return NotFound(profileId);
        }

        if (deps.BrowserLauncher.GetSession(profileId) is not null || profile.Status == ProfileStatus.Running)
        {
            return Conflict("profile_running", $"Profile '{profileId}' is currently running. Stop it before cleaning cache.");
        }

        if (deps.CacheCleaner is null)
        {
            return Results.Json(
                new ApiErrorResponse("service_unavailable", "Profile cache cleaner service is not configured."),
                LocalApiServer.JsonOptions,
                statusCode: StatusCodes.Status503ServiceUnavailable);
        }

        var result = await deps.CacheCleaner.CleanProfileAsync(profileId, ct).ConfigureAwait(false);
        return Results.Ok(new CleanCacheResponse(
            result.CleanedProfilesCount,
            result.SkippedRunningCount,
            result.DeletedFilesCount,
            result.FreedBytes));
    }

    private static async Task<IResult> CleanProfilesCacheAsync(
        HttpContext context,
        LocalApiDependencies deps,
        CancellationToken ct)
    {
        if (deps.CacheCleaner is null)
        {
            return Results.Json(
                new ApiErrorResponse("service_unavailable", "Profile cache cleaner service is not configured."),
                LocalApiServer.JsonOptions,
                statusCode: StatusCodes.Status503ServiceUnavailable);
        }

        var (req, readError) = await TryReadJsonAsync<CleanCacheRequest>(context, allowEmpty: true, ct)
            .ConfigureAwait(false);
        if (readError is not null)
        {
            return readError;
        }

        var result = await deps.CacheCleaner.CleanProfilesAsync(req?.ProfileIds, ct).ConfigureAwait(false);
        return Results.Ok(new CleanCacheResponse(
            result.CleanedProfilesCount,
            result.SkippedRunningCount,
            result.DeletedFilesCount,
            result.FreedBytes));
    }

    private static async Task<IResult> GetProfileAsync(
        string id,
        LocalApiDependencies deps,
        CancellationToken ct)
    {
        if (!TryParseProfileId(id, out var profileId, out var error))
        {
            return error!;
        }

        var profile = await deps.Profiles.GetByIdAsync(profileId, ct).ConfigureAwait(false);
        if (profile is null || profile.DeletedAtUtc.HasValue)
        {
            return NotFound(profileId);
        }

        return Results.Ok(await MapProfileResponseAsync(profile, deps, ct).ConfigureAwait(false));
    }

    private static async Task<IResult> CreateProfileAsync(
        HttpContext context,
        LocalApiDependencies deps,
        CancellationToken ct)
    {
        var (req, readError) = await TryReadJsonAsync<CreateProfileRequest>(context, allowEmpty: false, ct)
            .ConfigureAwait(false);
        if (readError is not null)
        {
            return readError;
        }

        if (req is null || string.IsNullOrWhiteSpace(req.Name))
        {
            return BadRequest("validation_error", "Profile name is required.");
        }

        var engine = req.BrowserEngine ?? BrowserEngineType.Chrome;
        if (!Enum.IsDefined(engine))
        {
            return BadRequest("validation_error", $"Unsupported browser_engine value: '{engine}'.");
        }

        if (req.TargetOs.HasValue && !Enum.IsDefined(req.TargetOs.Value))
        {
            return BadRequest("validation_error", $"Unsupported target_os value: '{req.TargetOs.Value}'.");
        }

        var fkError = await ValidateReferencesAsync(
            deps,
            req.GroupId,
            req.ProxyId,
            req.VpnProfileId,
            req.BrowserCoreId,
            req.TagIds,
            req.ExtensionIds,
            ct).ConfigureAwait(false);
        if (fkError is not null)
        {
            return fkError;
        }

        if (!TryParseNetworkMode(req.NetworkMode, out var parsedMode, out var modeError))
        {
            return modeError!;
        }

        var resolvedMode = parsedMode ?? (
            req.VpnProfileId.HasValue && req.VpnProfileId.Value != Guid.Empty
                ? ProfileNetworkMode.Vpn
                : req.ProxyId.HasValue && req.ProxyId.Value != Guid.Empty
                    ? ProfileNetworkMode.Proxy
                    : ProfileNetworkMode.Direct);

        Guid? resolvedProxyId = resolvedMode == ProfileNetworkMode.Proxy ? NormalizeNullableGuid(req.ProxyId) : null;
        Guid? resolvedVpnId = resolvedMode == ProfileNetworkMode.Vpn ? NormalizeNullableGuid(req.VpnProfileId) : null;
        if (resolvedMode == ProfileNetworkMode.Vpn && !resolvedVpnId.HasValue)
        {
            return BadRequest("validation_error", "vpn_profile_id is required when network_mode is 'vpn'.");
        }

        var seed = string.IsNullOrWhiteSpace(req.FingerprintSeed)
            ? Guid.NewGuid().ToString("N")[..16]
            : req.FingerprintSeed.Trim();

        string fingerprintJson;
        if (!string.IsNullOrWhiteSpace(req.FingerprintJson) &&
            !string.Equals(req.FingerprintJson.Trim(), "{}", StringComparison.Ordinal))
        {
            var (fp, fpError) = ParseAndValidateFingerprint(req.FingerprintJson);
            if (fpError is not null)
            {
                return fpError;
            }

            fingerprintJson = fp!.ToJson();
            if (string.IsNullOrWhiteSpace(req.FingerprintSeed) && !string.IsNullOrWhiteSpace(fp.Seed))
            {
                seed = fp.Seed;
            }
        }
        else
        {
            string? proxyTimezone = null;
            string? proxyLocale = null;
            if (resolvedProxyId.HasValue)
            {
                var proxy = await deps.Proxies.GetByIdAsync(resolvedProxyId.Value, ct).ConfigureAwait(false);
                if (proxy is not null && proxy.ProxyType != ProxyType.Direct)
                {
                    proxyTimezone = TimezoneLocaleHelper.FirstNonEmptyNonAuto(proxy.Timezone);
                    proxyLocale = TimezoneLocaleHelper.FirstNonEmptyNonAuto(
                        proxy.Locale,
                        CountryToLocaleMapper.Resolve(proxy.CountryCode));
                }
            }
            else if (resolvedVpnId.HasValue && deps.VpnProfiles is not null)
            {
                var vpn = await deps.VpnProfiles.GetByIdAsync(resolvedVpnId.Value, ct).ConfigureAwait(false);
                if (vpn is not null)
                {
                    proxyTimezone = TimezoneLocaleHelper.FirstNonEmptyNonAuto(vpn.Timezone);
                    proxyLocale = TimezoneLocaleHelper.FirstNonEmptyNonAuto(
                        vpn.Locale,
                        CountryToLocaleMapper.Resolve(vpn.CountryCode));
                }
            }

            var targetOs = req.TargetOs ?? GetDefaultFingerprintOs();
            var generated = deps.FingerprintGenerator.Generate(new FingerprintGenerationOptions(
                Seed: seed,
                TargetOs: targetOs,
                EngineType: engine,
                Timezone: TimezoneLocaleHelper.FirstNonEmptyNonAuto(req.Timezone, proxyTimezone),
                Locale: TimezoneLocaleHelper.FirstNonEmptyNonAuto(req.Locale, proxyLocale)));
            fingerprintJson = generated.ToJson();
        }

        var resourceLimits = req.ResourceLimits ?? new ResourceLimitConfig();
        var limitErrors = resourceLimits.Validate();
        if (limitErrors.Count > 0)
        {
            return BadRequest("invalid_resource_limits", "Invalid resource_limits configuration.", limitErrors);
        }

        var startupUrls = req.StartupUrls is not null
            ? StartupUrlsHelper.Normalize(req.StartupUrls)
            : StartupUrlsHelper.Parse(null, req.StartupUrl);
        var urlErrors = StartupUrlsHelper.Validate(startupUrls);
        if (urlErrors.Count > 0)
        {
            return BadRequest("validation_error", "Invalid startup_urls configuration.", urlErrors);
        }

        var profileId = Guid.NewGuid();
        var userDataDir = await deps.ProfileStorage
            .CreateUserDataDirectoryAsync(profileId, engine, ct)
            .ConfigureAwait(false);

        var profile = new Profile
        {
            Id = profileId,
            Name = req.Name.Trim(),
            GroupId = req.GroupId,
            NetworkMode = resolvedMode,
            ProxyId = resolvedProxyId,
            VpnProfileId = resolvedVpnId,
            BrowserCoreId = req.BrowserCoreId,
            BrowserEngine = engine,
            UserDataDir = userDataDir,
            FingerprintSeed = seed,
            FingerprintJson = fingerprintJson,
            ResourceLimitJson = resourceLimits.ToJson(),
            ExtensionIdsJson = SerializeGuidList(req.ExtensionIds),
            StartupUrl = StartupUrlsHelper.GetPrimaryUrl(startupUrls) ?? NormalizeOptionalText(req.StartupUrl),
            StartupUrlsJson = StartupUrlsHelper.Serialize(startupUrls),
            Notes = NormalizeOptionalText(req.Notes),
            Status = ProfileStatus.Stopped,
        };

        try
        {
            await deps.Profiles.CreateAsync(profile, ct).ConfigureAwait(false);
            if (req.TagIds is { Count: > 0 })
            {
                await deps.Profiles.SetTagsAsync(profile.Id, req.TagIds, ct).ConfigureAwait(false);
            }
        }
        catch
        {
            try
            {
                await deps.ProfileStorage.DeleteUserDataDirectoryAsync(profileId, engine, CancellationToken.None)
                    .ConfigureAwait(false);
            }
            catch
            {
            }

            throw;
        }

        var response = await MapProfileResponseAsync(profile, deps, ct).ConfigureAwait(false);
        return Results.Created($"/api/v1/profiles/{profile.Id:D}", response);
    }

    private static async Task<IResult> UpdateProfileAsync(
        string id,
        HttpContext context,
        LocalApiDependencies deps,
        CancellationToken ct)
    {
        if (!TryParseProfileId(id, out var profileId, out var idError))
        {
            return idError!;
        }

        var profile = await deps.Profiles.GetByIdAsync(profileId, ct).ConfigureAwait(false);
        if (profile is null || profile.DeletedAtUtc.HasValue)
        {
            return NotFound(profileId);
        }

        var (req, readError) = await TryReadJsonAsync<UpdateProfileRequest>(context, allowEmpty: false, ct)
            .ConfigureAwait(false);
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
            return BadRequest("validation_error", "Profile name cannot be empty.");
        }

        if (req.BrowserEngine.HasValue && !Enum.IsDefined(req.BrowserEngine.Value))
        {
            return BadRequest("validation_error", $"Unsupported browser_engine value: '{req.BrowserEngine.Value}'.");
        }

        if (req.BrowserEngine.HasValue &&
            req.BrowserEngine.Value != profile.BrowserEngine &&
            deps.BrowserLauncher.GetSession(profileId) is not null)
        {
            return Conflict("profile_running", "Cannot change browser_engine while the profile is running.");
        }

        var fkError = await ValidateReferencesAsync(
            deps,
            req.GroupId,
            req.ProxyId,
            req.VpnProfileId,
            req.BrowserCoreId,
            req.TagIds,
            req.ExtensionIds,
            ct).ConfigureAwait(false);
        if (fkError is not null)
        {
            return fkError;
        }

        if (!TryParseNetworkMode(req.NetworkMode, out var requestedMode, out var modeError))
        {
            return modeError!;
        }

        if (req.FingerprintJson is not null)
        {
            if (string.IsNullOrWhiteSpace(req.FingerprintJson) ||
                string.Equals(req.FingerprintJson.Trim(), "{}", StringComparison.Ordinal))
            {
                profile.FingerprintJson = "{}";
            }
            else
            {
                var (fp, fpError) = ParseAndValidateFingerprint(req.FingerprintJson);
                if (fpError is not null)
                {
                    return fpError;
                }

                profile.FingerprintJson = fp!.ToJson();
            }
        }

        if (req.Name is not null)
        {
            profile.Name = req.Name.Trim();
        }

        if (req.GroupId.HasValue)
        {
            profile.GroupId = req.GroupId.Value == Guid.Empty ? null : req.GroupId;
        }

        if (req.ProxyId.HasValue)
        {
            profile.ProxyId = req.ProxyId.Value == Guid.Empty ? null : req.ProxyId;
        }

        if (req.VpnProfileId.HasValue)
        {
            profile.VpnProfileId = req.VpnProfileId.Value == Guid.Empty ? null : req.VpnProfileId;
        }

        if (requestedMode.HasValue)
        {
            profile.NetworkMode = requestedMode.Value;
            if (requestedMode.Value == ProfileNetworkMode.Direct)
            {
                profile.ProxyId = null;
                profile.VpnProfileId = null;
            }
            else if (requestedMode.Value == ProfileNetworkMode.Proxy)
            {
                profile.VpnProfileId = null;
            }
            else if (requestedMode.Value == ProfileNetworkMode.Vpn)
            {
                profile.ProxyId = null;
                if (!profile.VpnProfileId.HasValue)
                {
                    return BadRequest("validation_error", "vpn_profile_id is required when network_mode is 'vpn'.");
                }
            }
        }
        else if (req.VpnProfileId.HasValue && profile.VpnProfileId.HasValue)
        {
            profile.NetworkMode = ProfileNetworkMode.Vpn;
            profile.ProxyId = null;
        }
        else if (req.ProxyId.HasValue)
        {
            profile.NetworkMode = profile.ProxyId.HasValue ? ProfileNetworkMode.Proxy : ProfileNetworkMode.Direct;
            if (profile.ProxyId.HasValue)
            {
                profile.VpnProfileId = null;
            }
        }

        if (req.BrowserCoreId.HasValue)
        {
            profile.BrowserCoreId = req.BrowserCoreId.Value == Guid.Empty ? null : req.BrowserCoreId;
        }

        if (req.BrowserEngine.HasValue && req.BrowserEngine.Value != profile.BrowserEngine)
        {
            profile.BrowserEngine = req.BrowserEngine.Value;
            profile.UserDataDir = await deps.ProfileStorage
                .CreateUserDataDirectoryAsync(profile.Id, profile.BrowserEngine, ct)
                .ConfigureAwait(false);
        }

        if (req.FingerprintSeed is not null)
        {
            profile.FingerprintSeed = req.FingerprintSeed.Trim();
        }

        if (req.ResourceLimits is not null)
        {
            var limitErrors = req.ResourceLimits.Validate();
            if (limitErrors.Count > 0)
            {
                return BadRequest("invalid_resource_limits", "Invalid resource_limits configuration.", limitErrors);
            }

            profile.ResourceLimitJson = req.ResourceLimits.ToJson();
        }

        if (req.ExtensionIds is not null)
        {
            profile.ExtensionIdsJson = SerializeGuidList(req.ExtensionIds);
        }

        if (req.StartupUrls is not null)
        {
            var normalizedUrls = StartupUrlsHelper.Normalize(req.StartupUrls);
            var urlErrors = StartupUrlsHelper.Validate(normalizedUrls);
            if (urlErrors.Count > 0)
            {
                return BadRequest("validation_error", "Invalid startup_urls configuration.", urlErrors);
            }

            profile.StartupUrlsJson = StartupUrlsHelper.Serialize(normalizedUrls);
            profile.StartupUrl = StartupUrlsHelper.GetPrimaryUrl(normalizedUrls);
        }
        else if (req.StartupUrl is not null)
        {
            var trimmedUrl = NormalizeOptionalText(req.StartupUrl);
            if (trimmedUrl is not null)
            {
                var urlErrors = StartupUrlsHelper.Validate([trimmedUrl]);
                if (urlErrors.Count > 0)
                {
                    return BadRequest("validation_error", "Invalid startup_url value.", urlErrors);
                }
            }

            profile.StartupUrl = trimmedUrl;
            profile.StartupUrlsJson = trimmedUrl is null ? "[]" : StartupUrlsHelper.Serialize([trimmedUrl]);
        }

        if (req.Notes is not null)
        {
            profile.Notes = NormalizeOptionalText(req.Notes);
        }

        await deps.Profiles.UpdateAsync(profile, ct).ConfigureAwait(false);
        if (req.TagIds is not null)
        {
            await deps.Profiles.SetTagsAsync(profile.Id, req.TagIds, ct).ConfigureAwait(false);
        }

        return Results.Ok(await MapProfileResponseAsync(profile, deps, ct).ConfigureAwait(false));
    }

    private static async Task<IResult> DeleteProfileAsync(
        string id,
        HttpContext context,
        LocalApiDependencies deps,
        CancellationToken ct)
    {
        if (!TryParseProfileId(id, out var profileId, out var idError))
        {
            return idError!;
        }

        var profile = await deps.Profiles.GetByIdAsync(profileId, ct).ConfigureAwait(false);
        if (profile is null)
        {
            return NotFound(profileId);
        }

        var permanent = ParseBoolQuery(context.Request.Query, "permanent");
        if (!permanent && profile.DeletedAtUtc.HasValue)
        {
            return NotFound(profileId);
        }

        var force = ParseBoolQuery(context.Request.Query, "force");
        var isActive = deps.BrowserLauncher.GetSession(profileId) is not null;
        if (isActive)
        {
            if (!force)
            {
                return Conflict("profile_running", $"Profile '{profileId}' is currently running. Stop it first or pass ?force=true.");
            }

            await deps.BrowserLauncher.StopAsync(profileId, ct).ConfigureAwait(false);
        }

        if (permanent)
        {
            await deps.Profiles.HardDeleteAsync(profileId, ct).ConfigureAwait(false);
            await deps.ProfileStorage.DeleteUserDataDirectoryAsync(profileId, profile.BrowserEngine, ct).ConfigureAwait(false);
        }
        else
        {
            await deps.Profiles.SoftDeleteAsync(profileId, DateTime.UtcNow, ct).ConfigureAwait(false);
        }

        return Results.NoContent();
    }

    private static async Task<IResult> StartProfileAsync(
        string id,
        HttpContext context,
        LocalApiDependencies deps,
        bool defaultHeadless,
        CancellationToken ct)
    {
        if (!TryParseProfileId(id, out var profileId, out var idError))
        {
            return idError!;
        }

        var profile = await deps.Profiles.GetByIdAsync(profileId, ct).ConfigureAwait(false);
        if (profile is null || profile.DeletedAtUtc.HasValue)
        {
            return NotFound(profileId);
        }

        if (deps.BrowserLauncher.GetSession(profileId) is not null)
        {
            return Conflict("profile_already_running", $"Profile '{profileId}' is already running.");
        }

        var (req, readError) = await TryReadJsonAsync<StartProfileRequest>(context, allowEmpty: true, ct)
            .ConfigureAwait(false);
        if (readError is not null)
        {
            return readError;
        }

        BrowserCore? core = null;
        if (deps.BrowserDependencyService is not null)
        {
            var depResult = await deps.BrowserDependencyService.EnsureReadyAsync(profile, progress: null, ct)
                .ConfigureAwait(false);
            if (!depResult.Success || depResult.Core is null)
            {
                return BadRequest("browser_dependency_not_ready", depResult.Message);
            }

            core = depResult.Core;
        }
        else if (profile.BrowserCoreId.HasValue)
        {
            var specific = await deps.BrowserCores.GetByIdAsync(profile.BrowserCoreId.Value, ct).ConfigureAwait(false);
            if (specific is not null && specific.EngineType == profile.BrowserEngine)
            {
                core = specific;
            }
        }

        if (core is null)
        {
            core = await deps.BrowserCores.GetDefaultAsync(profile.BrowserEngine, ct).ConfigureAwait(false);
            if (core is null)
            {
                var candidates = await deps.BrowserCores.GetByEngineAsync(profile.BrowserEngine, ct).ConfigureAwait(false);
                core = candidates.FirstOrDefault(c => c.IsInstalled);
            }
        }

        if (core is null)
        {
            return BadRequest("browser_core_not_found", $"No browser core configured for engine '{profile.BrowserEngine}'.");
        }

        ProxyServer? proxy = null;
        VpnProfile? vpnProfile = null;
        if (profile.NetworkMode == ProfileNetworkMode.Vpn)
        {
            if (profile.VpnProfileId.HasValue && deps.VpnProfiles is not null)
            {
                vpnProfile = await deps.VpnProfiles.GetByIdAsync(profile.VpnProfileId.Value, ct).ConfigureAwait(false);
            }
        }
        else if (profile.ProxyId.HasValue)
        {
            proxy = await deps.Proxies.GetByIdAsync(profile.ProxyId.Value, ct).ConfigureAwait(false);
        }

        var extensionPaths = await ResolveExtensionPathsAsync(profile, deps, ct).ConfigureAwait(false);

        try
        {
            var session = await deps.BrowserLauncher.LaunchAsync(new BrowserLaunchRequest
            {
                Profile = profile,
                BrowserCore = core,
                Proxy = proxy,
                VpnProfile = vpnProfile,
                ExtensionPaths = extensionPaths,
                Headless = req?.Headless ?? defaultHeadless,
                StartUrl = req?.StartUrl,
                StartupUrls = req?.StartupUrls is { Count: > 0 } ? StartupUrlsHelper.Normalize(req.StartupUrls) : [],
                DisableBraveShieldsAndRewards = req?.DisableBraveShieldsAndRewards ?? true,
                TimezoneOverride = req?.TimezoneOverride,
                LocaleOverride = req?.LocaleOverride,
                WindowBounds = req?.WindowBounds,
                ExtraArguments = req?.ExtraArguments ?? [],
                BypassKillSwitch = req?.BypassKillSwitch ?? false,
                AutoRotateBeforeLaunch = req?.AutoRotateBeforeLaunch ?? false,
            }, ct).ConfigureAwait(false);

            return Results.Ok(new StartProfileResponse(
                ProfileId: session.ProfileId,
                Pid: session.ProcessId,
                RemoteDebuggingPort: session.RemoteDebuggingPort,
                WsEndpoint: session.WebSocketDebuggerUrl,
                ProxyLocalPort: session.LocalProxyPort,
                Status: ProfileStatus.Running,
                NetworkMode: FormatNetworkMode(session.NetworkMode),
                VpnLocalPort: session.VpnLocalPort));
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
        catch (ProxyUnreachableException ex)
        {
            return Results.Json(
                new ApiErrorResponse("proxy_unreachable", ex.Message),
                LocalApiServer.JsonOptions,
                statusCode: StatusCodes.Status502BadGateway);
        }
        catch (InvalidOperationException ex) when (deps.BrowserLauncher.GetSession(profileId) is not null)
        {
            return Conflict("profile_already_running", ex.Message);
        }
        catch (FileNotFoundException ex)
        {
            return BadRequest("browser_executable_not_found", ex.Message);
        }
        catch (ArgumentException ex)
        {
            return BadRequest("validation_error", ex.Message);
        }
        catch (TimeoutException ex)
        {
            return Results.Json(
                new ApiErrorResponse("browser_launch_timeout", ex.Message),
                statusCode: StatusCodes.Status504GatewayTimeout);
        }
        catch (InvalidOperationException ex)
        {
            return Results.Json(
                new ApiErrorResponse("browser_launch_failed", ex.Message),
                statusCode: StatusCodes.Status500InternalServerError);
        }
    }

    private static async Task<IResult> StopProfileAsync(
        string id,
        LocalApiDependencies deps,
        CancellationToken ct)
    {
        if (!TryParseProfileId(id, out var profileId, out var idError))
        {
            return idError!;
        }

        var profile = await deps.Profiles.GetByIdAsync(profileId, ct).ConfigureAwait(false);
        if (profile is null || profile.DeletedAtUtc.HasValue)
        {
            return NotFound(profileId);
        }

        var stopped = await deps.BrowserLauncher.StopAsync(profileId, ct).ConfigureAwait(false);
        if (!stopped && profile.Status != ProfileStatus.Stopped)
        {
            profile.Status = ProfileStatus.Stopped;
            profile.LastStoppedAt = DateTimeOffset.UtcNow;
            await deps.Profiles.UpdateAsync(profile, ct).ConfigureAwait(false);
        }

        return Results.Ok(new StopProfileResponse(profileId, stopped, ProfileStatus.Stopped));
    }

    private static async Task<IResult> RotateProfileProxyAsync(
        string id,
        LocalApiDependencies deps,
        CancellationToken ct)
    {
        if (!TryParseProfileId(id, out var profileId, out var idError))
        {
            return idError!;
        }

        var profile = await deps.Profiles.GetByIdAsync(profileId, ct).ConfigureAwait(false);
        if (profile is null || profile.DeletedAtUtc.HasValue)
        {
            return NotFound(profileId);
        }

        if (!profile.ProxyId.HasValue)
        {
            return BadRequest("proxy_not_assigned", $"Profile '{profileId}' does not have an assigned proxy.");
        }

        var proxy = await deps.Proxies.GetByIdAsync(profile.ProxyId.Value, ct).ConfigureAwait(false);
        if (proxy is null)
        {
            return Results.Json(
                new ApiErrorResponse("proxy_not_found", $"Assigned proxy '{profile.ProxyId.Value}' was not found."),
                LocalApiServer.JsonOptions,
                statusCode: StatusCodes.Status404NotFound);
        }

        if (string.IsNullOrWhiteSpace(proxy.RotateIpUrl))
        {
            return BadRequest("rotate_url_missing", $"Proxy '{proxy.Id}' does not have a RotateIpUrl configured.");
        }

        if (deps.ProxyChecker is null)
        {
            return Results.Json(
                new ApiErrorResponse("service_unavailable", "Proxy checker service is not configured."),
                LocalApiServer.JsonOptions,
                statusCode: StatusCodes.Status503ServiceUnavailable);
        }

        var result = await deps.ProxyChecker.RotateIpAsync(proxy.Id, ct).ConfigureAwait(false);
        if (!result.Success)
        {
            return Results.Json(
                new ApiErrorResponse("proxy_rotate_failed", result.ErrorMessage ?? "Proxy IP rotation failed."),
                LocalApiServer.JsonOptions,
                statusCode: StatusCodes.Status502BadGateway);
        }

        var check = result.CheckResult;
        var message = $"Đã đổi IP thành công: {check?.ExitIp ?? "không rõ"} ({check?.CountryCode ?? "N/A"}, {check?.LatencyMs ?? 0} ms).";
        return Results.Ok(new RotateProxyResponse(
            ProfileId: profile.Id,
            ProxyId: proxy.Id,
            Success: true,
            NewIp: check?.ExitIp,
            CountryCode: check?.CountryCode,
            Timezone: check?.Timezone,
            Locale: check?.Locale,
            LatencyMs: check?.LatencyMs,
            RotatedAtUtc: result.RotatedAtUtc,
            Message: message));
    }

    private static async Task<IResult> GetProfileStatusAsync(
        string id,
        LocalApiDependencies deps,
        CancellationToken ct)
    {
        if (!TryParseProfileId(id, out var profileId, out var idError))
        {
            return idError!;
        }

        var profile = await deps.Profiles.GetByIdAsync(profileId, ct).ConfigureAwait(false);
        if (profile is null || profile.DeletedAtUtc.HasValue)
        {
            return NotFound(profileId);
        }

        var session = deps.BrowserLauncher.GetSession(profileId);
        if (session is not null)
        {
            var snap = deps.BrowserLauncher.GetProcessSnapshot(profileId);
            return Results.Ok(new ProfileStatusResponse(
                ProfileId: profileId,
                Status: ProfileStatus.Running,
                Pid: session.ProcessId,
                RamBytes: snap?.MemoryBytes ?? 0L,
                ProcessCount: snap?.ProcessCount ?? (session.IsRunning ? 1 : 0),
                RemoteDebuggingPort: session.RemoteDebuggingPort,
                WsEndpoint: session.WebSocketDebuggerUrl,
                ProxyLocalPort: session.LocalProxyPort,
                StartedAt: session.StartedAt,
                LastStoppedAt: profile.LastStoppedAt,
                OverMemoryLimit: snap?.IsOverMemoryLimit ?? false,
                NetworkMode: FormatNetworkMode(session.NetworkMode),
                VpnLocalPort: session.VpnLocalPort));
        }

        return Results.Ok(new ProfileStatusResponse(
            ProfileId: profileId,
            Status: ProfileStatus.Stopped,
            Pid: null,
            RamBytes: 0L,
            ProcessCount: 0,
            RemoteDebuggingPort: null,
            WsEndpoint: null,
            ProxyLocalPort: null,
            StartedAt: profile.LastStartedAt,
            LastStoppedAt: profile.LastStoppedAt,
            NetworkMode: FormatNetworkMode(profile.NetworkMode),
            VpnLocalPort: null));
    }

    private static async Task<IResult?> ValidateReferencesAsync(
        LocalApiDependencies deps,
        Guid? groupId,
        Guid? proxyId,
        Guid? vpnProfileId,
        Guid? browserCoreId,
        IReadOnlyList<Guid>? tagIds,
        IReadOnlyList<Guid>? extensionIds,
        CancellationToken ct)
    {
        if (groupId.HasValue && groupId.Value != Guid.Empty &&
            await deps.Groups.GetByIdAsync(groupId.Value, ct).ConfigureAwait(false) is null)
        {
            return BadRequest("invalid_group_id", $"Group '{groupId.Value}' does not exist.");
        }

        if (proxyId.HasValue && proxyId.Value != Guid.Empty &&
            await deps.Proxies.GetByIdAsync(proxyId.Value, ct).ConfigureAwait(false) is null)
        {
            return BadRequest("invalid_proxy_id", $"Proxy '{proxyId.Value}' does not exist.");
        }

        if (vpnProfileId.HasValue && vpnProfileId.Value != Guid.Empty &&
            (deps.VpnProfiles is null || await deps.VpnProfiles.GetByIdAsync(vpnProfileId.Value, ct).ConfigureAwait(false) is null))
        {
            return BadRequest("invalid_vpn_profile_id", $"VPN profile '{vpnProfileId.Value}' does not exist.");
        }

        if (browserCoreId.HasValue && browserCoreId.Value != Guid.Empty &&
            await deps.BrowserCores.GetByIdAsync(browserCoreId.Value, ct).ConfigureAwait(false) is null)
        {
            return BadRequest("invalid_browser_core_id", $"BrowserCore '{browserCoreId.Value}' does not exist.");
        }

        if (tagIds is not null)
        {
            foreach (var tagId in tagIds.Distinct())
            {
                if (await deps.Tags.GetByIdAsync(tagId, ct).ConfigureAwait(false) is null)
                {
                    return BadRequest("invalid_tag_id", $"Tag '{tagId}' does not exist.");
                }
            }
        }

        if (extensionIds is not null)
        {
            foreach (var extId in extensionIds.Distinct())
            {
                if (await deps.Extensions.GetByIdAsync(extId, ct).ConfigureAwait(false) is null)
                {
                    return BadRequest("invalid_extension_id", $"Extension '{extId}' does not exist.");
                }
            }
        }

        return null;
    }

    private static async Task<IReadOnlyList<string>> ResolveExtensionPathsAsync(
        Profile profile,
        LocalApiDependencies deps,
        CancellationToken ct)
    {
        var ids = ParseGuidList(profile.ExtensionIdsJson);
        if (ids.Count == 0)
        {
            return [];
        }

        var paths = new List<string>(ids.Count);
        foreach (var extId in ids)
        {
            var ext = await deps.Extensions.GetByIdAsync(extId, ct).ConfigureAwait(false);
            if (ext is not null && !string.IsNullOrWhiteSpace(ext.Path))
            {
                paths.Add(ext.Path);
            }
        }

        return paths;
    }

    private static async Task<ProfileResponse> MapProfileResponseAsync(
        Profile profile,
        LocalApiDependencies deps,
        CancellationToken ct)
    {
        var tagIds = await deps.Profiles.GetTagIdsAsync(profile.Id, ct).ConfigureAwait(false);
        return new ProfileResponse(
            Id: profile.Id,
            Name: profile.Name,
            GroupId: profile.GroupId,
            ProxyId: profile.ProxyId,
            BrowserCoreId: profile.BrowserCoreId,
            BrowserEngine: profile.BrowserEngine,
            UserDataDir: profile.UserDataDir,
            FingerprintSeed: profile.FingerprintSeed,
            FingerprintJson: profile.FingerprintJson,
            ResourceLimits: ResourceLimitConfig.FromJson(profile.ResourceLimitJson),
            ExtensionIds: ParseGuidList(profile.ExtensionIdsJson),
            TagIds: tagIds,
            StartupUrl: profile.StartupUrl,
            StartupUrls: StartupUrlsHelper.Parse(profile.StartupUrlsJson, profile.StartupUrl),
            Notes: profile.Notes,
            Status: profile.Status,
            LastStartedAt: profile.LastStartedAt,
            LastStoppedAt: profile.LastStoppedAt,
            CreatedAt: profile.CreatedAt,
            UpdatedAt: profile.UpdatedAt,
            DeletedAtUtc: profile.DeletedAtUtc,
            NetworkMode: FormatNetworkMode(profile.NetworkMode),
            VpnProfileId: profile.VpnProfileId);
    }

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
                error = BadRequest("invalid_network_mode", $"Unsupported network_mode '{raw}'. Allowed values: direct, proxy, vpn.");
                return false;
        }
    }

    private static Guid? NormalizeNullableGuid(Guid? id) =>
        id.HasValue && id.Value != Guid.Empty ? id : null;

    private static (FingerprintProfile? Profile, IResult? Error) ParseAndValidateFingerprint(string json)
    {
        FingerprintProfile fp;
        try
        {
            fp = FingerprintProfile.FromJson(json);
        }
        catch (Exception ex) when (ex is JsonException or InvalidDataException or ArgumentException)
        {
            return (null, BadRequest("invalid_fingerprint", $"Invalid fingerprint_json: {ex.Message}"));
        }

        var violations = FingerprintConsistencyValidator.Validate(fp);
        if (violations.Count > 0)
        {
            return (null, BadRequest(
                "inconsistent_fingerprint",
                "Fingerprint violates consistency rules.",
                violations));
        }

        return (fp, null);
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

    private static bool TryParseProfileId(string raw, out Guid profileId, out IResult? error)
    {
        if (Guid.TryParse(raw, out profileId) && profileId != Guid.Empty)
        {
            error = null;
            return true;
        }

        error = BadRequest("invalid_profile_id", $"Invalid profile GUID: '{raw}'.");
        return false;
    }

    private static IReadOnlyList<Guid> ParseGuidList(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return [];
        }

        try
        {
            return JsonSerializer.Deserialize<Guid[]>(json) ?? [];
        }
        catch
        {
            return [];
        }
    }

    private static string SerializeGuidList(IReadOnlyList<Guid>? ids) =>
        ids is { Count: > 0 }
            ? JsonSerializer.Serialize(ids.Distinct().ToArray())
            : "[]";

    private static string? NormalizeOptionalText(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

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

    private static FingerprintOs GetDefaultFingerprintOs() =>
        OperatingSystem.IsWindows() ? FingerprintOs.Windows :
        OperatingSystem.IsMacOS() ? FingerprintOs.MacOS :
        FingerprintOs.Linux;

    private static IResult BadRequest(string error, string message, IReadOnlyList<string>? details = null) =>
        Results.Json(new ApiErrorResponse(error, message, details), LocalApiServer.JsonOptions, statusCode: StatusCodes.Status400BadRequest);

    private static IResult NotFound(Guid profileId) =>
        Results.Json(
            new ApiErrorResponse("not_found", $"Profile '{profileId}' was not found."),
            LocalApiServer.JsonOptions,
            statusCode: StatusCodes.Status404NotFound);

    private static IResult Conflict(string error, string message) =>
        Results.Json(new ApiErrorResponse(error, message), LocalApiServer.JsonOptions, statusCode: StatusCodes.Status409Conflict);
}
