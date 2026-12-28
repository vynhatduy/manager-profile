using System.Text.Json;
using ManagerProfile.Core.Interfaces;
using ManagerProfile.Core.Models;
using ManagerProfile.Core.Security;

namespace ManagerProfile.Infrastructure.Data.Repositories;

public sealed class SqliteAppSettingsRemoteNodeRepository : IRemoteNodeRepository
{
    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = false,
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
    };

    private readonly IAppSettingsRepository _settingsRepository;
    private readonly ISecretProtector? _secretProtector;
    private readonly SemaphoreSlim _writeLock = new(1, 1);

    public SqliteAppSettingsRemoteNodeRepository(
        IAppSettingsRepository settingsRepository,
        ISecretProtector? secretProtector = null)
    {
        ArgumentNullException.ThrowIfNull(settingsRepository);
        _settingsRepository = settingsRepository;
        _secretProtector = secretProtector;
    }

    public async Task<IReadOnlyList<RemoteNode>> GetAllAsync(CancellationToken cancellationToken = default)
    {
        var raw = await _settingsRepository.GetAsync(RemoteNode.SettingsKey, cancellationToken).ConfigureAwait(false);
        if (string.IsNullOrWhiteSpace(raw))
        {
            return [];
        }

        try
        {
            var list = JsonSerializer.Deserialize<List<RemoteNode>>(raw, JsonOptions) ?? [];
            if (_secretProtector is not null)
            {
                foreach (var item in list)
                {
                    if (!string.IsNullOrEmpty(item.ApiKey))
                    {
                        item.ApiKey = _secretProtector.Unprotect(item.ApiKey);
                    }
                }
            }

            return list.OrderBy(n => n.Name, StringComparer.OrdinalIgnoreCase).ToArray();
        }
        catch (JsonException)
        {
            return [];
        }
    }

    public async Task<RemoteNode?> GetByIdAsync(Guid id, CancellationToken cancellationToken = default)
    {
        var all = await GetAllAsync(cancellationToken).ConfigureAwait(false);
        return all.FirstOrDefault(n => n.Id == id);
    }

    public async Task<RemoteNode> UpsertAsync(RemoteNode node, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(node);
        if (string.IsNullOrWhiteSpace(node.Name))
        {
            throw new ArgumentException("Remote node name cannot be empty.", nameof(node));
        }

        if (!Uri.TryCreate(node.BaseUrl?.Trim(), UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            throw new ArgumentException("Remote node BaseUrl must be an absolute HTTP or HTTPS URL.", nameof(node));
        }

        await _writeLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var list = (await GetAllAsync(cancellationToken).ConfigureAwait(false)).ToList();
            var now = DateTimeOffset.UtcNow;
            if (node.Id == Guid.Empty)
            {
                node.Id = Guid.NewGuid();
                node.CreatedAt = now;
            }

            node.Name = node.Name.Trim();
            node.BaseUrl = uri.ToString().TrimEnd('/');
            node.UpdatedAt = now;

            var existingIndex = list.FindIndex(n => n.Id == node.Id);
            if (existingIndex >= 0)
            {
                node.CreatedAt = list[existingIndex].CreatedAt;
                list[existingIndex] = node;
            }
            else
            {
                list.Add(node);
            }

            var toPersist = ProtectForStorage(list);
            var json = JsonSerializer.Serialize(toPersist, JsonOptions);
            await _settingsRepository.SetAsync(RemoteNode.SettingsKey, json, cancellationToken).ConfigureAwait(false);
            return node;
        }
        finally
        {
            _writeLock.Release();
        }
    }

    public async Task<bool> DeleteAsync(Guid id, CancellationToken cancellationToken = default)
    {
        await _writeLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var list = (await GetAllAsync(cancellationToken).ConfigureAwait(false)).ToList();
            var removed = list.RemoveAll(n => n.Id == id) > 0;
            if (removed)
            {
                var toPersist = ProtectForStorage(list);
                var json = JsonSerializer.Serialize(toPersist, JsonOptions);
                await _settingsRepository.SetAsync(RemoteNode.SettingsKey, json, cancellationToken).ConfigureAwait(false);
            }

            return removed;
        }
        finally
        {
            _writeLock.Release();
        }
    }

    private List<RemoteNode> ProtectForStorage(List<RemoteNode> nodes)
    {
        if (_secretProtector is null)
        {
            return nodes;
        }

        return nodes.Select(n => new RemoteNode
        {
            Id = n.Id,
            Name = n.Name,
            BaseUrl = n.BaseUrl,
            ApiKey = string.IsNullOrEmpty(n.ApiKey) ? n.ApiKey : _secretProtector.Protect(n.ApiKey),
            IsEnabled = n.IsEnabled,
            CreatedAt = n.CreatedAt,
            UpdatedAt = n.UpdatedAt,
        }).ToList();
    }
}
