using ManagerProfile.Core.Entities;
using ManagerProfile.Core.Enums;
using ManagerProfile.Core.Interfaces;
using ManagerProfile.Core.Models;

namespace ManagerProfile.Infrastructure.Proxies;

/// <summary>
/// Automatically assigns <see cref="ProxyStatus.Online"/> non-Direct proxies to active profiles
/// using either <see cref="ProxyAssignStrategy.UnusedOnly"/> or <see cref="ProxyAssignStrategy.LeastUsedBalanced"/>.
/// </summary>
public sealed class ProxyAutoAssignService : IProxyAutoAssignService
{
    private readonly IProfileRepository _profileRepository;
    private readonly IProxyRepository _proxyRepository;

    public ProxyAutoAssignService(
        IProfileRepository profileRepository,
        IProxyRepository proxyRepository)
    {
        ArgumentNullException.ThrowIfNull(profileRepository);
        ArgumentNullException.ThrowIfNull(proxyRepository);

        _profileRepository = profileRepository;
        _proxyRepository = proxyRepository;
    }

    public async Task<ProxyAutoAssignResult> AutoAssignAsync(
        ProxyAutoAssignRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var activeProfiles = await _profileRepository.GetAllAsync(cancellationToken).ConfigureAwait(false);
        var allProxies = await _proxyRepository.GetAllAsync(cancellationToken).ConfigureAwait(false);

        IReadOnlyList<Profile> targets;
        if (request.ProfileIds is null)
        {
            targets = activeProfiles
                .OrderBy(p => p.CreatedAt)
                .ThenBy(p => p.Name, StringComparer.OrdinalIgnoreCase)
                .ToArray();
        }
        else
        {
            var idOrder = request.ProfileIds
                .Where(id => id != Guid.Empty)
                .Distinct()
                .ToArray();
            if (idOrder.Length == 0)
            {
                return new ProxyAutoAssignResult(0, 0, 0);
            }

            var activeById = activeProfiles.ToDictionary(p => p.Id);
            targets = idOrder
                .Where(activeById.ContainsKey)
                .Select(id => activeById[id])
                .ToArray();
        }

        if (targets.Count == 0)
        {
            return new ProxyAutoAssignResult(0, 0, 0);
        }

        var usage = new Dictionary<Guid, int>();
        foreach (var profile in activeProfiles)
        {
            if (profile.ProxyId.HasValue)
            {
                var pid = profile.ProxyId.Value;
                usage[pid] = usage.TryGetValue(pid, out var count) ? count + 1 : 1;
            }
        }

        var candidates = allProxies
            .Where(p => p.Status == ProxyStatus.Online && p.ProxyType != ProxyType.Direct)
            .OrderBy(p => p.LatencyMs ?? int.MaxValue)
            .ThenBy(p => p.CreatedAt)
            .ToArray();

        var assignedCount = 0;
        var skippedAlreadyHasProxy = 0;
        var unassignedDueToNoProxy = 0;

        foreach (var profile in targets)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if ((profile.ProxyId.HasValue || profile.NetworkMode == ProfileNetworkMode.Vpn) && !request.OverwriteExistingProxy)
            {
                skippedAlreadyHasProxy++;
                continue;
            }

            var chosen = PickCandidate(candidates, usage, request.Strategy);
            if (chosen is null)
            {
                unassignedDueToNoProxy++;
                continue;
            }

            if (profile.ProxyId.HasValue && request.OverwriteExistingProxy)
            {
                var oldId = profile.ProxyId.Value;
                if (usage.TryGetValue(oldId, out var oldCount) && oldCount > 0)
                {
                    usage[oldId] = oldCount - 1;
                }
            }

            profile.ProxyId = chosen.Id;
            profile.NetworkMode = ProfileNetworkMode.Proxy;
            profile.VpnProfileId = null;
            await _profileRepository.UpdateAsync(profile, cancellationToken).ConfigureAwait(false);
            usage[chosen.Id] = usage.TryGetValue(chosen.Id, out var newCount) ? newCount + 1 : 1;
            assignedCount++;
        }

        return new ProxyAutoAssignResult(assignedCount, skippedAlreadyHasProxy, unassignedDueToNoProxy);
    }

    private static ProxyServer? PickCandidate(
        IReadOnlyList<ProxyServer> candidates,
        IReadOnlyDictionary<Guid, int> usage,
        ProxyAssignStrategy strategy)
    {
        if (candidates.Count == 0)
        {
            return null;
        }

        if (strategy == ProxyAssignStrategy.UnusedOnly)
        {
            foreach (var proxy in candidates)
            {
                if (!usage.TryGetValue(proxy.Id, out var count) || count == 0)
                {
                    return proxy;
                }
            }

            return null;
        }

        // LeastUsedBalanced: always selects unused (count == 0) first, then lowest usage count,
        // tie-breaking by latency and creation time (candidates are already sorted that way).
        ProxyServer? best = null;
        var bestCount = int.MaxValue;
        foreach (var proxy in candidates)
        {
            var count = usage.TryGetValue(proxy.Id, out var c) ? c : 0;
            if (count < bestCount)
            {
                best = proxy;
                bestCount = count;
                if (bestCount == 0)
                {
                    break;
                }
            }
        }

        return best;
    }
}
