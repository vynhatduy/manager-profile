using System.Globalization;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using ManagerProfile.Api.Endpoints;
using ManagerProfile.Api.Models;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace ManagerProfile.Api;

public sealed class LocalApiServer : ILocalApiServer
{
    internal static readonly JsonSerializerOptions JsonOptions = ConfigureSerializer(new JsonSerializerOptions());

    private readonly LocalApiDependencies _dependencies;
    private readonly LocalApiOptions _options;
    private readonly SemaphoreSlim _lifecycleLock = new(1, 1);
    private WebApplication? _app;
    private byte[]? _expectedApiKeyBytes;
    private int _disposed;

    public LocalApiServer(LocalApiDependencies dependencies, LocalApiOptions? options = null)
    {
        ArgumentNullException.ThrowIfNull(dependencies);
        _dependencies = dependencies;
        _options = options ?? new LocalApiOptions();
    }

    public bool IsRunning => _app is not null;
    public string? ListeningUrl { get; private set; }
    public int? ListeningPort { get; private set; }

    public void UpdateAuthConfiguration(bool requireAuth, string? apiKey)
    {
        if (!requireAuth || string.IsNullOrWhiteSpace(apiKey))
        {
            Volatile.Write(ref _expectedApiKeyBytes, null);
            return;
        }

        Volatile.Write(ref _expectedApiKeyBytes, Encoding.UTF8.GetBytes(apiKey.Trim()));
    }

    public async Task<string> StartAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) != 0, this);

        await _lifecycleLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (_app is not null && ListeningUrl is not null)
            {
                return ListeningUrl;
            }

            var ipAddress = ResolveBindAddress(_options.Host, _options.AllowNonLoopbackHost);
            var effectiveApiKey = await ResolveApiKeyAsync(cancellationToken).ConfigureAwait(false);
            if (!IPAddress.IsLoopback(ipAddress) &&
                _options.RequireApiKeyForNonLoopback &&
                string.IsNullOrWhiteSpace(effectiveApiKey))
            {
                throw new InvalidOperationException(
                    "Binding LocalApiServer to a non-loopback address requires ApiKey (X-API-Key authentication).");
            }

            UpdateAuthConfiguration(requireAuth: !string.IsNullOrWhiteSpace(effectiveApiKey), apiKey: effectiveApiKey);

            var port = await ResolvePortAsync(cancellationToken).ConfigureAwait(false);

            var builder = WebApplication.CreateSlimBuilder();
            builder.Logging.ClearProviders();
            builder.Logging.SetMinimumLevel(LogLevel.Warning);

            builder.Services.ConfigureHttpJsonOptions(httpJson =>
            {
                ConfigureSerializer(httpJson.SerializerOptions);
            });

            builder.WebHost.ConfigureKestrel(kestrel =>
            {
                kestrel.AddServerHeader = false;
                kestrel.Listen(ipAddress, port);
            });

            var app = builder.Build();
            app.Use(async (context, next) =>
            {
                try
                {
                    var expectedApiKeyBytes = Volatile.Read(ref _expectedApiKeyBytes);
                    if (expectedApiKeyBytes is not null &&
                        context.Request.Path.StartsWithSegments("/api/v1", StringComparison.OrdinalIgnoreCase))
                    {
                        var providedKey = context.Request.Headers["X-API-Key"].ToString();
                        var providedBytes = Encoding.UTF8.GetBytes(providedKey);
                        if (providedBytes.Length != expectedApiKeyBytes.Length ||
                            !CryptographicOperations.FixedTimeEquals(providedBytes, expectedApiKeyBytes))
                        {
                            await WriteErrorAsync(
                                    context,
                                    StatusCodes.Status401Unauthorized,
                                    "unauthorized",
                                    "Missing or invalid X-API-Key header.")
                                .ConfigureAwait(false);
                            return;
                        }
                    }

                    await next(context).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (context.RequestAborted.IsCancellationRequested)
                {
                }
                catch (BadHttpRequestException ex)
                {
                    await WriteErrorAsync(context, StatusCodes.Status400BadRequest, "bad_request", ex.Message)
                        .ConfigureAwait(false);
                }
                catch (JsonException ex)
                {
                    await WriteErrorAsync(context, StatusCodes.Status400BadRequest, "invalid_json", ex.Message)
                        .ConfigureAwait(false);
                }
                catch (Exception)
                {
                    await WriteErrorAsync(
                            context,
                            StatusCodes.Status500InternalServerError,
                            "internal_error",
                            "An unexpected error occurred while processing the request.")
                        .ConfigureAwait(false);
                }
            });

            ProfileEndpoints.Map(app, _dependencies, this, _options.ForceHeadless);
            VpnEndpoints.Map(app, _dependencies);
            PhoneEndpoints.Map(app, _dependencies);
            UpdateEndpoints.Map(app, _dependencies);

            await app.StartAsync(cancellationToken).ConfigureAwait(false);

            var server = app.Services.GetRequiredService<IServer>();
            var addresses = server.Features.Get<IServerAddressesFeature>();
            var boundAddress = addresses?.Addresses.FirstOrDefault()
                ?? throw new InvalidOperationException("Kestrel started without reporting a listening address.");

            var uri = new Uri(boundAddress);
            _app = app;
            ListeningUrl = boundAddress.TrimEnd('/');
            ListeningPort = uri.Port;
            return ListeningUrl;
        }
        finally
        {
            _lifecycleLock.Release();
        }
    }

    public async Task StopAsync(CancellationToken cancellationToken = default)
    {
        await _lifecycleLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await StopCoreAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _lifecycleLock.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        await _lifecycleLock.WaitAsync(CancellationToken.None).ConfigureAwait(false);
        try
        {
            await StopCoreAsync(CancellationToken.None).ConfigureAwait(false);
        }
        finally
        {
            _lifecycleLock.Release();
            _lifecycleLock.Dispose();
        }
    }

    private async Task StopCoreAsync(CancellationToken cancellationToken)
    {
        var app = _app;
        if (app is null)
        {
            return;
        }

        _app = null;
        ListeningUrl = null;
        ListeningPort = null;

        try
        {
            using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeoutCts.CancelAfter(_options.ShutdownTimeout);
            await app.StopAsync(timeoutCts.Token).ConfigureAwait(false);
        }
        catch
        {
        }
        finally
        {
            await app.DisposeAsync().ConfigureAwait(false);
        }
    }

    private async Task<string?> ResolveApiKeyAsync(CancellationToken cancellationToken)
    {
        if (!string.IsNullOrWhiteSpace(_options.ApiKey))
        {
            return _options.ApiKey.Trim();
        }

        var requireRaw = await _dependencies.AppSettings
            .GetAsync(LocalApiOptions.RequireAuthSettingKey, cancellationToken)
            .ConfigureAwait(false);
        if (!string.Equals(requireRaw, "true", StringComparison.OrdinalIgnoreCase))
        {
            return null;
        }

        var storedKey = await _dependencies.AppSettings
            .GetAsync(LocalApiOptions.ApiKeySettingKey, cancellationToken)
            .ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(storedKey))
        {
            throw new InvalidOperationException(
                "Đã bật yêu cầu xác thực X-API-Key nhưng chưa thiết lập api.key trong Cài đặt.");
        }

        return storedKey.Trim();
    }

    private async Task<int> ResolvePortAsync(CancellationToken cancellationToken)
    {
        if (_options.Port.HasValue)
        {
            var configured = _options.Port.Value;
            if (configured < 0 || configured > 65535)
            {
                throw new ArgumentOutOfRangeException(nameof(_options.Port), configured, "Port must be between 0 and 65535.");
            }

            return configured;
        }

        var raw = await _dependencies.AppSettings
            .GetAsync(LocalApiOptions.PortSettingKey, cancellationToken)
            .ConfigureAwait(false);

        if (int.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) &&
            parsed >= 0 && parsed <= 65535)
        {
            return parsed;
        }

        return LocalApiDefaults.DefaultPort;
    }

    internal static IPAddress ResolveBindAddress(string host, bool allowNonLoopback)
    {
        if (string.IsNullOrWhiteSpace(host))
        {
            throw new InvalidOperationException("Local API host cannot be empty.");
        }

        IPAddress ipAddress;
        if (string.Equals(host.Trim(), "localhost", StringComparison.OrdinalIgnoreCase))
        {
            ipAddress = IPAddress.Loopback;
        }
        else if (!IPAddress.TryParse(host.Trim(), out ipAddress!))
        {
            throw new InvalidOperationException($"Local API host '{host}' must be a valid IP address or 'localhost'.");
        }

        if (!allowNonLoopback && !IPAddress.IsLoopback(ipAddress))
        {
            throw new InvalidOperationException(
                $"Local API host '{host}' must be a loopback address unless AllowNonLoopbackHost is enabled.");
        }

        return ipAddress;
    }

    private static JsonSerializerOptions ConfigureSerializer(JsonSerializerOptions options)
    {
        options.PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower;
        options.DictionaryKeyPolicy = JsonNamingPolicy.SnakeCaseLower;
        options.PropertyNameCaseInsensitive = true;
        options.DefaultIgnoreCondition = JsonIgnoreCondition.Never;
        options.Converters.Add(new JsonStringEnumConverter());
        return options;
    }

    private static async Task WriteErrorAsync(HttpContext context, int statusCode, string error, string message)
    {
        if (context.Response.HasStarted)
        {
            return;
        }

        context.Response.Clear();
        context.Response.StatusCode = statusCode;
        context.Response.ContentType = "application/json; charset=utf-8";
        var payload = new ApiErrorResponse(error, message);
        await JsonSerializer.SerializeAsync(context.Response.Body, payload, JsonOptions).ConfigureAwait(false);
    }
}
