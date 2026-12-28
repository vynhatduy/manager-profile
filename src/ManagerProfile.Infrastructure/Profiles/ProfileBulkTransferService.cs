using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using ManagerProfile.Core.Bulk;
using ManagerProfile.Core.Entities;
using ManagerProfile.Core.Enums;
using ManagerProfile.Core.Fingerprint;
using ManagerProfile.Core.Interfaces;
using ManagerProfile.Core.Launching;
using ManagerProfile.Core.Models;
using ManagerProfile.Core.Proxies;
using ManagerProfile.Infrastructure.Storage;

namespace ManagerProfile.Infrastructure.Profiles;

/// <summary>
/// Pure .NET 8 BCL bulk import/export service for Antidetect Browser profiles in CSV (RFC 4180) and JSON formats.
/// Supports flexible column aliases from GPM Login / BitBrowser / AdsPower, auto-creation of Groups/Tags/Proxies,
/// consistent fingerprint generation, and optional Cookie transfer via <see cref="IProfileStorageService"/>.
/// </summary>
public sealed class ProfileBulkTransferService : IProfileBulkTransferService
{
    private static readonly string[] CsvHeaders =
    [
        "Name",
        "BrowserEngine",
        "Os",
        "GroupName",
        "Tags",
        "Notes",
        "StartupUrls",
        "Proxy",
        "RamOptimizationMode",
    ];

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter() },
    };

    private static readonly HashSet<string> NameAliases = new(StringComparer.OrdinalIgnoreCase)
        { "name", "profile_name", "profilename", "ten", "tên" };

    private static readonly HashSet<string> EngineAliases = new(StringComparer.OrdinalIgnoreCase)
        { "browser", "engine", "browser_engine", "browserengine" };

    private static readonly HashSet<string> OsAliases = new(StringComparer.OrdinalIgnoreCase)
        { "os", "target_os", "platform" };

    private static readonly HashSet<string> GroupAliases = new(StringComparer.OrdinalIgnoreCase)
        { "group", "group_name", "groupname" };

    private static readonly HashSet<string> TagAliases = new(StringComparer.OrdinalIgnoreCase)
        { "tags", "tag" };

    private static readonly HashSet<string> NotesAliases = new(StringComparer.OrdinalIgnoreCase)
        { "notes", "note", "remark", "description" };

    private static readonly HashSet<string> StartupUrlsAliases = new(StringComparer.OrdinalIgnoreCase)
        { "startup_urls", "startupurls", "open_url", "openurl", "startup_url", "url", "urls" };

    private static readonly HashSet<string> ProxyAliases = new(StringComparer.OrdinalIgnoreCase)
        { "proxy", "proxy_url", "proxy_string" };

    private static readonly HashSet<string> RamModeAliases = new(StringComparer.OrdinalIgnoreCase)
        { "ram_optimization_mode", "ram_mode", "ramoptimizationmode" };

    private static readonly HashSet<string> CookieAliases = new(StringComparer.OrdinalIgnoreCase)
        { "cookie", "cookies" };

    private readonly IProfileRepository _profileRepository;
    private readonly IGroupRepository _groupRepository;
    private readonly ITagRepository _tagRepository;
    private readonly IProxyRepository _proxyRepository;
    private readonly IProfileStorageService _profileStorage;
    private readonly IFingerprintGenerator _fingerprintGenerator;
    private readonly IBrowserCoreRepository? _coreRepository;

    public ProfileBulkTransferService(
        IProfileRepository profileRepository,
        IGroupRepository groupRepository,
        ITagRepository tagRepository,
        IProxyRepository proxyRepository,
        IProfileStorageService profileStorage,
        IFingerprintGenerator fingerprintGenerator,
        IBrowserCoreRepository? coreRepository = null)
    {
        ArgumentNullException.ThrowIfNull(profileRepository);
        ArgumentNullException.ThrowIfNull(groupRepository);
        ArgumentNullException.ThrowIfNull(tagRepository);
        ArgumentNullException.ThrowIfNull(proxyRepository);
        ArgumentNullException.ThrowIfNull(profileStorage);
        ArgumentNullException.ThrowIfNull(fingerprintGenerator);

        _profileRepository = profileRepository;
        _groupRepository = groupRepository;
        _tagRepository = tagRepository;
        _proxyRepository = proxyRepository;
        _profileStorage = profileStorage;
        _fingerprintGenerator = fingerprintGenerator;
        _coreRepository = coreRepository;
    }

    public async Task<int> ExportToJsonAsync(
        Stream destination,
        IEnumerable<Guid>? profileIds = null,
        bool includeCookies = false,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(destination);
        var records = await BuildExportRecordsAsync(profileIds, includeCookies, cancellationToken).ConfigureAwait(false);
        await JsonSerializer.SerializeAsync(destination, records, JsonOptions, cancellationToken).ConfigureAwait(false);
        await destination.FlushAsync(cancellationToken).ConfigureAwait(false);
        return records.Count;
    }

    public async Task<int> ExportToCsvAsync(
        Stream destination,
        IEnumerable<Guid>? profileIds = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(destination);
        var records = await BuildExportRecordsAsync(profileIds, includeCookies: false, cancellationToken).ConfigureAwait(false);

        var rows = new List<IEnumerable<string?>>(records.Count + 1) { CsvHeaders };
        foreach (var r in records)
        {
            rows.Add([
                r.Name,
                r.BrowserEngine.ToString(),
                r.Os.ToString(),
                r.GroupName ?? string.Empty,
                r.Tags.Count > 0 ? string.Join(';', r.Tags) : string.Empty,
                r.Notes ?? string.Empty,
                r.StartupUrls.Count > 0 ? string.Join(';', r.StartupUrls) : string.Empty,
                r.Proxy ?? string.Empty,
                r.RamOptimizationMode.ToString(),
            ]);
        }

        var csv = CsvRfc4180.Serialize(rows);
        await using var writer = new StreamWriter(destination, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false), leaveOpen: true);
        await writer.WriteAsync(csv.AsMemory(), cancellationToken).ConfigureAwait(false);
        await writer.FlushAsync(cancellationToken).ConfigureAwait(false);
        return records.Count;
    }

    public async Task<ProfileBulkImportResult> ImportFromJsonAsync(
        Stream source,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        using var reader = new StreamReader(source, Encoding.UTF8, detectEncodingFromByteOrderMarks: true, leaveOpen: true);
        var content = await reader.ReadToEndAsync(cancellationToken).ConfigureAwait(false);

        if (string.IsNullOrWhiteSpace(content))
        {
            return new ProfileBulkImportResult(0, 0, 0, [new ProfileBulkImportError(1, "Tệp JSON trống.")]);
        }

        JsonDocument doc;
        try
        {
            doc = JsonDocument.Parse(content);
        }
        catch (JsonException ex)
        {
            return new ProfileBulkImportResult(0, 0, 0, [new ProfileBulkImportError(1, $"JSON không hợp lệ: {ex.Message}")]);
        }

        using (doc)
        {
            JsonElement arrayElement;
            if (doc.RootElement.ValueKind == JsonValueKind.Array)
            {
                arrayElement = doc.RootElement;
            }
            else if (doc.RootElement.ValueKind == JsonValueKind.Object &&
                     TryGetPropertyIgnoreCase(doc.RootElement, "profiles", out var nested) &&
                     nested.ValueKind == JsonValueKind.Array)
            {
                arrayElement = nested;
            }
            else
            {
                return new ProfileBulkImportResult(
                    0, 0, 0,
                    [new ProfileBulkImportError(1, "Tệp JSON phải là mảng profile [...] hoặc đối tượng chứa thuộc tính 'profiles'.")]);
            }

            var rows = new List<RawImportRow>();
            var rowNumber = 0;
            foreach (var item in arrayElement.EnumerateArray())
            {
                rowNumber++;
                if (item.ValueKind != JsonValueKind.Object)
                {
                    rows.Add(new RawImportRow(rowNumber, ParseError: "Phần tử JSON không phải là đối tượng profile."));
                    continue;
                }

                rows.Add(ParseJsonItem(rowNumber, item));
            }

            return await ImportRowsAsync(rows, cancellationToken).ConfigureAwait(false);
        }
    }

    public async Task<ProfileBulkImportResult> ImportFromCsvAsync(
        Stream source,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);
        using var reader = new StreamReader(source, Encoding.UTF8, detectEncodingFromByteOrderMarks: true, leaveOpen: true);
        var content = await reader.ReadToEndAsync(cancellationToken).ConfigureAwait(false);

        if (string.IsNullOrWhiteSpace(content))
        {
            return new ProfileBulkImportResult(0, 0, 0, [new ProfileBulkImportError(1, "Tệp CSV trống.")]);
        }

        IReadOnlyList<CsvRowRecord> parsedRows;
        try
        {
            parsedRows = CsvRfc4180.ParseWithLineNumbers(content);
        }
        catch (FormatException ex)
        {
            return new ProfileBulkImportResult(0, 0, 0, [new ProfileBulkImportError(1, ex.Message)]);
        }

        if (parsedRows.Count == 0)
        {
            return new ProfileBulkImportResult(0, 0, 0, [new ProfileBulkImportError(1, "Tệp CSV không có dữ liệu.")]);
        }

        var headerMap = BuildCsvHeaderMap(parsedRows[0].Fields);
        if (!headerMap.ContainsKey("name"))
        {
            return new ProfileBulkImportResult(
                0, 0, 0,
                [new ProfileBulkImportError(parsedRows[0].LineNumber, "Thiếu cột bắt buộc 'Name' (hoặc 'profile_name') ở dòng tiêu đề CSV.")]);
        }

        var rawRows = new List<RawImportRow>(Math.Max(0, parsedRows.Count - 1));
        for (var i = 1; i < parsedRows.Count; i++)
        {
            var csvRow = parsedRows[i];
            if (csvRow.Fields.All(string.IsNullOrWhiteSpace))
            {
                continue;
            }

            rawRows.Add(MapCsvRow(csvRow.LineNumber, csvRow.Fields, headerMap));
        }

        return await ImportRowsAsync(rawRows, cancellationToken).ConfigureAwait(false);
    }

    private async Task<IReadOnlyList<ProfileBulkExportRecord>> BuildExportRecordsAsync(
        IEnumerable<Guid>? profileIds,
        bool includeCookies,
        CancellationToken cancellationToken)
    {
        var activeProfiles = await _profileRepository.GetAllAsync(cancellationToken).ConfigureAwait(false);
        IReadOnlyList<Profile> selectedProfiles;
        if (profileIds is null)
        {
            selectedProfiles = activeProfiles;
        }
        else
        {
            var idSet = profileIds.Where(id => id != Guid.Empty).ToHashSet();
            selectedProfiles = activeProfiles.Where(p => idSet.Contains(p.Id)).ToArray();
        }

        var groupsById = (await _groupRepository.GetAllAsync(cancellationToken).ConfigureAwait(false))
            .ToDictionary(g => g.Id, g => g.Name);
        var tagsById = (await _tagRepository.GetAllAsync(cancellationToken).ConfigureAwait(false))
            .ToDictionary(t => t.Id, t => t.Name);
        var proxiesById = (await _proxyRepository.GetAllAsync(cancellationToken).ConfigureAwait(false))
            .ToDictionary(p => p.Id);

        var records = new List<ProfileBulkExportRecord>(selectedProfiles.Count);
        foreach (var profile in selectedProfiles)
        {
            cancellationToken.ThrowIfCancellationRequested();

            var groupName = profile.GroupId.HasValue && groupsById.TryGetValue(profile.GroupId.Value, out var gn)
                ? gn
                : null;
            var tagIds = await _profileRepository.GetTagIdsAsync(profile.Id, cancellationToken).ConfigureAwait(false);
            var tagNames = tagIds
                .Where(tagsById.ContainsKey)
                .Select(id => tagsById[id])
                .ToArray();
            var proxyStr = profile.ProxyId.HasValue && proxiesById.TryGetValue(profile.ProxyId.Value, out var proxy)
                ? ProxyBulkParser.Format(proxy)
                : null;
            if (string.IsNullOrWhiteSpace(proxyStr))
            {
                proxyStr = null;
            }

            var os = TryReadFingerprintOs(profile.FingerprintJson);
            var startupUrls = StartupUrlsHelper.Parse(profile.StartupUrlsJson, profile.StartupUrl);
            var ramMode = ResourceLimitConfig.FromJson(profile.ResourceLimitJson).RamOptimizationMode;

            IReadOnlyList<BrowserCookie>? cookies = null;
            if (includeCookies)
            {
                var loaded = await _profileStorage.LoadCookiesAsync(profile.Id, profile.BrowserEngine, cancellationToken)
                    .ConfigureAwait(false);
                cookies = loaded.Count > 0 ? loaded : [];
            }

            records.Add(new ProfileBulkExportRecord
            {
                Name = profile.Name,
                BrowserEngine = profile.BrowserEngine,
                Os = os,
                GroupName = groupName,
                Tags = tagNames,
                Notes = string.IsNullOrWhiteSpace(profile.Notes) ? null : profile.Notes,
                StartupUrls = startupUrls,
                Proxy = proxyStr,
                RamOptimizationMode = ramMode,
                Cookies = cookies,
            });
        }

        return records;
    }

    private async Task<ProfileBulkImportResult> ImportRowsAsync(
        IReadOnlyList<RawImportRow> rawRows,
        CancellationToken cancellationToken)
    {
        var errors = new List<ProfileBulkImportError>();
        var importedCount = 0;
        var skippedCount = 0;

        var existingGroups = (await _groupRepository.GetAllAsync(cancellationToken).ConfigureAwait(false))
            .ToDictionary(g => g.Name, g => g, StringComparer.OrdinalIgnoreCase);
        var existingTags = (await _tagRepository.GetAllAsync(cancellationToken).ConfigureAwait(false))
            .ToDictionary(t => t.Name, t => t, StringComparer.OrdinalIgnoreCase);
        var existingProxies = new Dictionary<string, ProxyServer>(StringComparer.Ordinal);
        foreach (var proxy in await _proxyRepository.GetAllAsync(cancellationToken).ConfigureAwait(false))
        {
            existingProxies.TryAdd(BuildProxyKey(proxy), proxy);
        }

        IReadOnlyList<BrowserCore> cores = _coreRepository is not null
            ? await _coreRepository.GetAllAsync(cancellationToken).ConfigureAwait(false)
            : [];

        foreach (var row in rawRows)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (!string.IsNullOrEmpty(row.ParseError))
            {
                skippedCount++;
                errors.Add(new ProfileBulkImportError(row.RowNumber, row.ParseError));
                continue;
            }

            if (string.IsNullOrWhiteSpace(row.Name))
            {
                skippedCount++;
                errors.Add(new ProfileBulkImportError(row.RowNumber, "Tên hồ sơ (Name) không được để trống."));
                continue;
            }

            if (!TryParseEngine(row.BrowserEngine, out var engine, out var engineError))
            {
                skippedCount++;
                errors.Add(new ProfileBulkImportError(row.RowNumber, engineError!));
                continue;
            }

            if (!TryParseOs(row.Os, out var targetOs, out var osError))
            {
                skippedCount++;
                errors.Add(new ProfileBulkImportError(row.RowNumber, osError!));
                continue;
            }

            if (!TryParseRamMode(row.RamOptimizationMode, out var ramMode, out var ramError))
            {
                skippedCount++;
                errors.Add(new ProfileBulkImportError(row.RowNumber, ramError!));
                continue;
            }

            var normalizedUrls = StartupUrlsHelper.Normalize(row.StartupUrls);
            var urlErrors = StartupUrlsHelper.Validate(normalizedUrls);
            if (urlErrors.Count > 0)
            {
                skippedCount++;
                errors.Add(new ProfileBulkImportError(row.RowNumber, $"StartupUrls không hợp lệ: {string.Join(" ", urlErrors)}"));
                continue;
            }

            ProxyServer? parsedProxy = null;
            if (!IsEmptyOrDirectProxy(row.Proxy))
            {
                if (!ProxyBulkParser.TryParseLine(row.Proxy!.Trim(), out parsedProxy, out var proxyError))
                {
                    skippedCount++;
                    errors.Add(new ProfileBulkImportError(row.RowNumber, $"Proxy không hợp lệ: {proxyError}"));
                    continue;
                }
            }

            // Validate cookie payload BEFORE creating group/tag/proxy/profile rows so invalid rows leave zero side effects.
            IReadOnlyList<BrowserCookie>? parsedCookies = null;
            if (!string.IsNullOrWhiteSpace(row.RawCookies))
            {
                try
                {
                    var cookieFormat = CookieSerializer.DetectFormat(row.RawCookies);
                    parsedCookies = CookieSerializer.Deserialize(row.RawCookies, cookieFormat);
                }
                catch (Exception ex) when (ex is FormatException or JsonException)
                {
                    skippedCount++;
                    errors.Add(new ProfileBulkImportError(row.RowNumber, $"Cookie không hợp lệ: {ex.Message}"));
                    continue;
                }
            }

            try
            {
                Guid? groupId = null;
                if (!string.IsNullOrWhiteSpace(row.GroupName))
                {
                    var groupName = row.GroupName.Trim();
                    if (!existingGroups.TryGetValue(groupName, out var group))
                    {
                        group = await _groupRepository.CreateAsync(new ProfileGroup { Name = groupName }, cancellationToken)
                            .ConfigureAwait(false);
                        existingGroups[groupName] = group;
                    }

                    groupId = group.Id;
                }

                var tagIds = new List<Guid>();
                if (row.Tags.Count > 0)
                {
                    foreach (var rawTag in row.Tags.Distinct(StringComparer.OrdinalIgnoreCase))
                    {
                        var tagName = rawTag.Trim();
                        if (string.IsNullOrEmpty(tagName))
                        {
                            continue;
                        }

                        if (!existingTags.TryGetValue(tagName, out var tag))
                        {
                            tag = await _tagRepository.CreateAsync(new Tag { Name = tagName }, cancellationToken)
                                .ConfigureAwait(false);
                            existingTags[tagName] = tag;
                        }

                        tagIds.Add(tag.Id);
                    }
                }

                ProxyServer? assignedProxy = null;
                if (parsedProxy is not null)
                {
                    var key = BuildProxyKey(parsedProxy);
                    if (!existingProxies.TryGetValue(key, out assignedProxy))
                    {
                        assignedProxy = await _proxyRepository.CreateAsync(parsedProxy, cancellationToken)
                            .ConfigureAwait(false);
                        existingProxies[key] = assignedProxy;
                    }
                }

                var core = AutoProfileEngineSelector.SelectCoreForEngine(cores, engine);
                var seed = Guid.NewGuid().ToString("N")[..12];
                var locale = assignedProxy is not null
                    ? TimezoneLocaleHelper.FirstNonEmptyNonAuto(assignedProxy.Locale, CountryToLocaleMapper.Resolve(assignedProxy.CountryCode))
                    : null;
                var timezone = assignedProxy is not null
                    ? TimezoneLocaleHelper.FirstNonEmptyNonAuto(assignedProxy.Timezone)
                    : null;

                var fp = _fingerprintGenerator.Generate(new FingerprintGenerationOptions(
                    Seed: seed,
                    TargetOs: targetOs,
                    EngineType: engine,
                    BrowserVersion: core?.Version,
                    Timezone: timezone,
                    Locale: locale));

                var resourceLimit = new ResourceLimitConfig
                {
                    RamOptimizationMode = ramMode,
                    AutoPurgeEnabled = ramMode != RamOptimizationMode.Standard,
                    AutoPurgeIntervalSeconds = ResourceLimitConfig.GetDefaultAutoPurgeIntervalSeconds(ramMode),
                };

                var profileId = Guid.NewGuid();
                var userDataDir = await _profileStorage.CreateUserDataDirectoryAsync(profileId, engine, cancellationToken)
                    .ConfigureAwait(false);

                var profile = new Profile
                {
                    Id = profileId,
                    Name = row.Name.Trim(),
                    GroupId = groupId,
                    NetworkMode = assignedProxy is not null ? ProfileNetworkMode.Proxy : ProfileNetworkMode.Direct,
                    ProxyId = assignedProxy?.Id,
                    BrowserCoreId = core?.Id,
                    BrowserEngine = engine,
                    UserDataDir = userDataDir,
                    FingerprintSeed = seed,
                    FingerprintJson = fp.ToJson(),
                    ResourceLimitJson = resourceLimit.ToJson(),
                    ExtensionIdsJson = "[]",
                    StartupUrl = StartupUrlsHelper.GetPrimaryUrl(normalizedUrls),
                    StartupUrlsJson = StartupUrlsHelper.Serialize(normalizedUrls),
                    Notes = string.IsNullOrWhiteSpace(row.Notes) ? null : row.Notes.Trim(),
                    Status = ProfileStatus.Stopped,
                };

                var persisted = false;
                try
                {
                    await _profileRepository.CreateAsync(profile, cancellationToken).ConfigureAwait(false);
                    persisted = true;

                    if (tagIds.Count > 0)
                    {
                        await _profileRepository.SetTagsAsync(profile.Id, tagIds, cancellationToken).ConfigureAwait(false);
                    }

                    if (parsedCookies is { Count: > 0 })
                    {
                        await ImportCookiesViaTempFileAsync(profile.Id, engine, parsedCookies, cancellationToken)
                            .ConfigureAwait(false);
                    }

                    importedCount++;
                }
                catch
                {
                    if (persisted)
                    {
                        try { await _profileRepository.HardDeleteAsync(profile.Id, CancellationToken.None).ConfigureAwait(false); } catch { }
                    }

                    try { await _profileStorage.DeleteUserDataDirectoryAsync(profileId, engine, CancellationToken.None).ConfigureAwait(false); } catch { }
                    throw;
                }
            }
            catch (Exception ex)
            {
                skippedCount++;
                errors.Add(new ProfileBulkImportError(row.RowNumber, $"Không thể nhập hồ sơ '{row.Name}': {ex.Message}"));
            }
        }

        return new ProfileBulkImportResult(rawRows.Count, importedCount, skippedCount, errors);
    }

    private async Task ImportCookiesViaTempFileAsync(
        Guid profileId,
        BrowserEngineType engine,
        IReadOnlyList<BrowserCookie> cookies,
        CancellationToken cancellationToken)
    {
        var tempFile = Path.Combine(Path.GetTempPath(), $"mp-bulk-cookie-{Guid.NewGuid():N}.json");
        try
        {
            var json = CookieSerializer.Serialize(cookies, CookieFormat.Json);
            await File.WriteAllTextAsync(tempFile, json, Encoding.UTF8, cancellationToken).ConfigureAwait(false);
            await _profileStorage.ImportCookiesAsync(profileId, engine, tempFile, CookieFormat.Json, cancellationToken)
                .ConfigureAwait(false);
        }
        finally
        {
            try
            {
                if (File.Exists(tempFile))
                {
                    File.Delete(tempFile);
                }
            }
            catch
            {
            }
        }
    }

    private static RawImportRow ParseJsonItem(int rowNumber, JsonElement item)
    {
        var name = GetFirstStringProperty(item, NameAliases);
        var engine = GetFirstStringProperty(item, EngineAliases);
        var os = GetFirstStringProperty(item, OsAliases);
        var groupName = GetFirstStringProperty(item, GroupAliases);
        var notes = GetFirstStringProperty(item, NotesAliases);
        var proxy = GetFirstStringProperty(item, ProxyAliases);
        var ramMode = GetFirstStringProperty(item, RamModeAliases);
        var tags = ReadStringListProperty(item, TagAliases, splitCommas: true);
        var startupUrls = ReadStringListProperty(item, StartupUrlsAliases, splitCommas: false);

        string? rawCookies = null;
        if (TryGetFirstProperty(item, CookieAliases, out var cookieEl))
        {
            rawCookies = cookieEl.ValueKind switch
            {
                JsonValueKind.String => cookieEl.GetString(),
                JsonValueKind.Array or JsonValueKind.Object => cookieEl.GetRawText(),
                JsonValueKind.Null or JsonValueKind.Undefined => null,
                _ => cookieEl.GetRawText(),
            };
        }

        return new RawImportRow(
            RowNumber: rowNumber,
            Name: name,
            BrowserEngine: engine,
            Os: os,
            GroupName: groupName,
            Tags: tags,
            Notes: notes,
            StartupUrls: startupUrls,
            Proxy: proxy,
            RamOptimizationMode: ramMode,
            RawCookies: rawCookies);
    }

    private static Dictionary<string, int> BuildCsvHeaderMap(IReadOnlyList<string> headers)
    {
        var map = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (var i = 0; i < headers.Count; i++)
        {
            var key = headers[i].Trim();
            if (string.IsNullOrEmpty(key))
            {
                continue;
            }

            if (NameAliases.Contains(key)) map.TryAdd("name", i);
            else if (EngineAliases.Contains(key)) map.TryAdd("engine", i);
            else if (OsAliases.Contains(key)) map.TryAdd("os", i);
            else if (GroupAliases.Contains(key)) map.TryAdd("group", i);
            else if (TagAliases.Contains(key)) map.TryAdd("tags", i);
            else if (NotesAliases.Contains(key)) map.TryAdd("notes", i);
            else if (StartupUrlsAliases.Contains(key)) map.TryAdd("startup_urls", i);
            else if (ProxyAliases.Contains(key)) map.TryAdd("proxy", i);
            else if (RamModeAliases.Contains(key)) map.TryAdd("ram_mode", i);
            else if (CookieAliases.Contains(key)) map.TryAdd("cookies", i);
        }

        return map;
    }

    private static RawImportRow MapCsvRow(int lineNumber, IReadOnlyList<string> fields, IReadOnlyDictionary<string, int> map)
    {
        string? Get(string key) =>
            map.TryGetValue(key, out var idx) && idx < fields.Count
                ? fields[idx]
                : null;

        var rawTags = Get("tags");
        var tags = string.IsNullOrWhiteSpace(rawTags)
            ? []
            : rawTags.Split([',', ';'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        var rawUrls = Get("startup_urls");
        var urls = string.IsNullOrWhiteSpace(rawUrls)
            ? []
            : rawUrls.Split([';', '\r', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        return new RawImportRow(
            RowNumber: lineNumber,
            Name: Get("name"),
            BrowserEngine: Get("engine"),
            Os: Get("os"),
            GroupName: Get("group"),
            Tags: tags,
            Notes: Get("notes"),
            StartupUrls: urls,
            Proxy: Get("proxy"),
            RamOptimizationMode: Get("ram_mode"),
            RawCookies: Get("cookies"));
    }

    private static bool TryParseEngine(string? raw, out BrowserEngineType engine, out string? error)
    {
        error = null;
        if (string.IsNullOrWhiteSpace(raw))
        {
            engine = BrowserEngineType.Chrome;
            return true;
        }

        var normalized = raw.Trim().ToLowerInvariant().Replace("-", string.Empty).Replace("_", string.Empty).Replace(" ", string.Empty);
        switch (normalized)
        {
            case "chrome":
            case "googlechrome":
                engine = BrowserEngineType.Chrome;
                return true;
            case "edge":
            case "microsoftedge":
            case "msedge":
                engine = BrowserEngineType.Edge;
                return true;
            case "brave":
            case "bravebrowser":
                engine = BrowserEngineType.Brave;
                return true;
            case "coccoc":
            case "cốccốc":
                engine = BrowserEngineType.CocCoc;
                return true;
            case "portablechromium":
            case "portable":
            case "chromium":
            case "corenhẹ":
            case "corenhe":
                engine = BrowserEngineType.PortableChromium;
                return true;
            default:
                engine = BrowserEngineType.Chrome;
                error = $"Trình duyệt '{raw}' không được hỗ trợ.";
                return false;
        }
    }

    private static bool TryParseOs(string? raw, out FingerprintOs os, out string? error)
    {
        error = null;
        if (string.IsNullOrWhiteSpace(raw))
        {
            os = AutoProfileEngineSelector.SelectHostFriendlyOs();
            return true;
        }

        var normalized = raw.Trim().ToLowerInvariant();
        if (normalized.StartsWith("win", StringComparison.Ordinal))
        {
            os = FingerprintOs.Windows;
            return true;
        }

        if (normalized.StartsWith("mac", StringComparison.Ordinal) || normalized is "darwin" or "osx")
        {
            os = FingerprintOs.MacOS;
            return true;
        }

        if (normalized is "linux" or "ubuntu" or "debian" or "mint" or "fedora")
        {
            os = FingerprintOs.Linux;
            return true;
        }

        os = FingerprintOs.Windows;
        error = $"Hệ điều hành '{raw}' không được hỗ trợ (chỉ Windows, macOS, Linux).";
        return false;
    }

    private static bool TryParseRamMode(string? raw, out RamOptimizationMode mode, out string? error)
    {
        error = null;
        if (string.IsNullOrWhiteSpace(raw))
        {
            mode = RamOptimizationMode.Balanced;
            return true;
        }

        var normalized = raw.Trim().ToLowerInvariant().Replace("-", string.Empty).Replace("_", string.Empty).Replace(" ", string.Empty);
        switch (normalized)
        {
            case "standard":
                mode = RamOptimizationMode.Standard;
                return true;
            case "balanced":
                mode = RamOptimizationMode.Balanced;
                return true;
            case "ultralowram":
            case "lowram":
            case "ultra":
                mode = RamOptimizationMode.UltraLowRam;
                return true;
            default:
                mode = RamOptimizationMode.Balanced;
                error = $"Chế độ RAM '{raw}' không hợp lệ (Standard, Balanced, UltraLowRam).";
                return false;
        }
    }

    private static bool IsEmptyOrDirectProxy(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return true;
        }

        var trimmed = raw.Trim();
        return string.Equals(trimmed, "direct", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(trimmed, "none", StringComparison.OrdinalIgnoreCase) ||
               string.Equals(trimmed, "trực tiếp", StringComparison.OrdinalIgnoreCase);
    }

    private static string BuildProxyKey(ProxyServer proxy) =>
        $"{proxy.ProxyType}|{proxy.Host.Trim().ToLowerInvariant()}|{proxy.Port}|{proxy.Username ?? string.Empty}|{proxy.Password ?? string.Empty}";

    private static FingerprintOs TryReadFingerprintOs(string? fingerprintJson)
    {
        if (string.IsNullOrWhiteSpace(fingerprintJson) || string.Equals(fingerprintJson.Trim(), "{}", StringComparison.Ordinal))
        {
            return AutoProfileEngineSelector.SelectHostFriendlyOs();
        }

        try
        {
            return FingerprintProfile.FromJson(fingerprintJson).TargetOs;
        }
        catch
        {
            return FingerprintOs.Windows;
        }
    }

    private static bool TryGetPropertyIgnoreCase(JsonElement obj, string name, out JsonElement value)
    {
        foreach (var prop in obj.EnumerateObject())
        {
            if (string.Equals(prop.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                value = prop.Value;
                return true;
            }
        }

        value = default;
        return false;
    }

    private static bool TryGetFirstProperty(JsonElement obj, IReadOnlySet<string> aliases, out JsonElement value)
    {
        foreach (var prop in obj.EnumerateObject())
        {
            if (aliases.Contains(prop.Name))
            {
                value = prop.Value;
                return true;
            }
        }

        value = default;
        return false;
    }

    private static string? GetFirstStringProperty(JsonElement obj, IReadOnlySet<string> aliases)
    {
        if (!TryGetFirstProperty(obj, aliases, out var el))
        {
            return null;
        }

        return el.ValueKind == JsonValueKind.String ? el.GetString() : null;
    }

    private static IReadOnlyList<string> ReadStringListProperty(
        JsonElement obj,
        IReadOnlySet<string> aliases,
        bool splitCommas)
    {
        if (!TryGetFirstProperty(obj, aliases, out var el))
        {
            return [];
        }

        if (el.ValueKind == JsonValueKind.Array)
        {
            var list = new List<string>();
            foreach (var item in el.EnumerateArray())
            {
                if (item.ValueKind == JsonValueKind.String)
                {
                    var val = item.GetString();
                    if (!string.IsNullOrWhiteSpace(val))
                    {
                        list.Add(val.Trim());
                    }
                }
            }

            return list;
        }

        if (el.ValueKind == JsonValueKind.String)
        {
            var str = el.GetString();
            if (string.IsNullOrWhiteSpace(str))
            {
                return [];
            }

            char[] separators = splitCommas ? [',', ';'] : [';', '\r', '\n'];
            return str.Split(separators, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        }

        return [];
    }

    private sealed record RawImportRow(
        int RowNumber,
        string? Name = null,
        string? BrowserEngine = null,
        string? Os = null,
        string? GroupName = null,
        IReadOnlyList<string>? Tags = null,
        string? Notes = null,
        IReadOnlyList<string>? StartupUrls = null,
        string? Proxy = null,
        string? RamOptimizationMode = null,
        string? RawCookies = null,
        string? ParseError = null)
    {
        public IReadOnlyList<string> Tags { get; } = Tags ?? [];
        public IReadOnlyList<string> StartupUrls { get; } = StartupUrls ?? [];
    }
}
