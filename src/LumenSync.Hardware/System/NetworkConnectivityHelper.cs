using System.Net.NetworkInformation;
using Windows.Networking.Connectivity;

namespace LumenSync.Hardware.System;

/// <summary>
/// Native Windows OS-level internet connectivity probe using NetworkInterface + WinRT NCSI
/// (<see cref="NetworkInformation.GetInternetConnectionProfile"/>) so offline machines never
/// initiate DNS or HTTP requests during background update checks.
/// </summary>
public static class NetworkConnectivityHelper
{
    public static bool IsInternetAvailable()
    {
        try
        {
            if (!NetworkInterface.GetIsNetworkAvailable())
            {
                return false;
            }
        }
        catch
        {
            return false;
        }

        try
        {
            ConnectionProfile? profile = NetworkInformation.GetInternetConnectionProfile();
            if (profile is null) return false;
            return profile.GetNetworkConnectivityLevel() == NetworkConnectivityLevel.InternetAccess;
        }
        catch
        {
            // Fallback to adapter availability if WinRT connectivity broker is temporarily unavailable
            try { return NetworkInterface.GetIsNetworkAvailable(); }
            catch { return false; }
        }
    }

    public static bool IsMeteredConnection()
    {
        try
        {
            ConnectionProfile? profile = NetworkInformation.GetInternetConnectionProfile();
            ConnectionCost? cost = profile?.GetConnectionCost();
            if (cost is null) return false;

            return cost.NetworkCostType is NetworkCostType.Fixed or NetworkCostType.Variable
                || cost.Roaming
                || cost.OverDataLimit
                || cost.ApproachingDataLimit;
        }
        catch
        {
            return false;
        }
    }

    public static bool IsSuitableForAutomaticUpdateCheck()
        => IsInternetAvailable() && !IsMeteredConnection();
}
