using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Threading.Tasks;
using Windows.Devices.WiFi;
using Windows.Security.Credentials;

namespace Taskbar.Services;

public readonly record struct WifiNetworkItem(
    string Ssid,
    int SignalBars,
    bool IsConnected,
    bool IsSecured);

public readonly record struct WifiConnectResult(
    bool Success,
    bool NeedsPassword,
    string ErrorMessage);

public static class WifiService
{
    public static async Task<List<WifiNetworkItem>> ScanAsync()
    {
        var results = new List<WifiNetworkItem>();
        try
        {
            var adapters = await WiFiAdapter.FindAllAdaptersAsync();
            var adapter = adapters.FirstOrDefault();
            if (adapter == null) return results;

            await adapter.ScanAsync();

            string? connectedSsid = null;
            try
            {
                var profile = await adapter.NetworkAdapter.GetConnectedProfileAsync();
                connectedSsid = profile?.WlanConnectionProfileDetails?.GetConnectedSsid();
            }
            catch
            {
                // Ignore if not connected
            }

            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var net in adapter.NetworkReport.AvailableNetworks
                         .Where(n => !string.IsNullOrWhiteSpace(n.Ssid))
                         .OrderByDescending(n => string.Equals(n.Ssid, connectedSsid, StringComparison.OrdinalIgnoreCase))
                         .ThenByDescending(n => n.SignalBars))
            {
                if (!seen.Add(net.Ssid)) continue;
                bool isConn = string.Equals(net.Ssid, connectedSsid, StringComparison.OrdinalIgnoreCase);
                bool isSecured = net.SecuritySettings.NetworkAuthenticationType !=
                                 Windows.Networking.Connectivity.NetworkAuthenticationType.Open80211;
                results.Add(new WifiNetworkItem(net.Ssid, net.SignalBars, isConn, isSecured));
            }
        }
        catch
        {
            // Fallback to empty if Wi-Fi adapter is disabled or unavailable
        }
        return results;
    }

    public static async Task<WifiConnectResult> ConnectAsync(string ssid, string? password = null)
    {
        try
        {
            var adapters = await WiFiAdapter.FindAllAdaptersAsync();
            var adapter = adapters.FirstOrDefault();
            if (adapter == null)
                return new WifiConnectResult(false, false, "No Wi-Fi adapter");

            var net = adapter.NetworkReport.AvailableNetworks
                .FirstOrDefault(n => string.Equals(n.Ssid, ssid, StringComparison.OrdinalIgnoreCase));
            if (net == null)
                return new WifiConnectResult(false, false, "Network not in range");

            bool isSecured = net.SecuritySettings.NetworkAuthenticationType !=
                             Windows.Networking.Connectivity.NetworkAuthenticationType.Open80211;

            // Try saved profile first if no password was supplied
            if (string.IsNullOrEmpty(password))
            {
                var res = await adapter.ConnectAsync(net, WiFiReconnectionKind.Automatic);
                if (res.ConnectionStatus == WiFiConnectionStatus.Success)
                    return new WifiConnectResult(true, false, "");

                if (isSecured)
                    return new WifiConnectResult(false, true, "Password required");

                return new WifiConnectResult(false, false, res.ConnectionStatus.ToString());
            }

            var cred = new PasswordCredential { Password = password };
            var credRes = await adapter.ConnectAsync(net, WiFiReconnectionKind.Automatic, cred);
            if (credRes.ConnectionStatus == WiFiConnectionStatus.Success)
                return new WifiConnectResult(true, false, "");

            bool badPass = credRes.ConnectionStatus == WiFiConnectionStatus.InvalidCredential;
            return new WifiConnectResult(false, badPass, badPass ? "Incorrect password" : credRes.ConnectionStatus.ToString());
        }
        catch (Exception ex)
        {
            return new WifiConnectResult(false, false, ex.Message);
        }
    }

    public static async Task DisconnectAsync()
    {
        await Task.Run(() =>
        {
            try
            {
                var psi = new ProcessStartInfo("netsh", "wlan disconnect")
                {
                    CreateNoWindow = true,
                    UseShellExecute = false
                };
                using var p = Process.Start(psi);
                p?.WaitForExit(2000);
            }
            catch
            {
                // Ignore
            }
        });
        await Task.Delay(500);
    }
}
