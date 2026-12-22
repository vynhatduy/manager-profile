using System.Net;
using System.Net.Sockets;

namespace ManagerProfile.Infrastructure.Launching;

public sealed class DebugPortAllocator
{
    private readonly object _lock = new();
    private readonly HashSet<int> _allocatedPorts = [];

    public int AllocatedCount
    {
        get
        {
            lock (_lock)
            {
                return _allocatedPorts.Count;
            }
        }
    }

    public int Allocate()
    {
        for (var attempt = 0; attempt < 32; attempt++)
        {
            int candidate;
            using (var listener = new TcpListener(IPAddress.Loopback, 0))
            {
                listener.Start();
                candidate = ((IPEndPoint)listener.LocalEndpoint).Port;
            }

            lock (_lock)
            {
                if (_allocatedPorts.Add(candidate))
                {
                    return candidate;
                }
            }
        }

        throw new InvalidOperationException("Failed to allocate a unique remote debugging port on 127.0.0.1.");
    }

    public void Release(int port)
    {
        if (port <= 0)
        {
            return;
        }

        lock (_lock)
        {
            _allocatedPorts.Remove(port);
        }
    }
}
