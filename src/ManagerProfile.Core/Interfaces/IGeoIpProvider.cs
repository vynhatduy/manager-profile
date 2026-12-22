using ManagerProfile.Core.Models;

namespace ManagerProfile.Core.Interfaces;

public interface IGeoIpProvider
{
    Task<GeoIpInfo> LookupAsync(HttpClient httpClient, CancellationToken cancellationToken = default);
}
