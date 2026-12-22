using ManagerProfile.Core.Models;

namespace ManagerProfile.Core.Windows;

public static class WindowCoordinateMapper
{
    public static bool TryMapScreenToSlaveClient(
        int screenX,
        int screenY,
        WindowBounds masterClient,
        WindowBounds slaveClient,
        out int slaveClientX,
        out int slaveClientY)
    {
        slaveClientX = 0;
        slaveClientY = 0;

        if (masterClient.Width <= 0 || masterClient.Height <= 0 ||
            slaveClient.Width <= 0 || slaveClient.Height <= 0)
        {
            return false;
        }

        var relX = screenX - masterClient.X;
        var relY = screenY - masterClient.Y;
        if (relX < 0 || relX >= masterClient.Width || relY < 0 || relY >= masterClient.Height)
        {
            return false;
        }

        var normX = masterClient.Width == 1 ? 0.0 : (double)relX / (masterClient.Width - 1);
        var normY = masterClient.Height == 1 ? 0.0 : (double)relY / (masterClient.Height - 1);

        slaveClientX = Math.Clamp((int)Math.Round(normX * (slaveClient.Width - 1)), 0, slaveClient.Width - 1);
        slaveClientY = Math.Clamp((int)Math.Round(normY * (slaveClient.Height - 1)), 0, slaveClient.Height - 1);
        return true;
    }
}
