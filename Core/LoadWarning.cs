using System.Net;

namespace StressBotBenchmark;

/// <summary>Tells when the bots themselves, not the server, may be the cause of the measured lag.</summary>
public static class LoadWarning
{
    public const double MachineCpuLimit = 80;
    public const double SharedCpuLimit = 25;
    public const double LateLimitMs = 50;

    public static string? For(string host, double cpuPercent, double cpuCores, double lateP99Ms)
    {
        if (lateP99Ms >= LateLimitMs)
            return $"The bots run {lateP99Ms:F0} ms late (p99), which is included in the response times. Use fewer bots or a faster machine.";
        if (cpuPercent >= MachineCpuLimit)
            return $"The bots use {cpuPercent:F0}% of this machine and may cause the lag themselves.";
        if (IsLocal(host) && cpuPercent >= SharedCpuLimit)
            return $"The bots use {cpuCores:F1} CPU cores on the same machine as the server. Run them on another machine or pin them to other cores.";
        return null;
    }

    private static bool IsLocal(string host) =>
        host.Equals("localhost", StringComparison.OrdinalIgnoreCase) || (IPAddress.TryParse(host, out var ip) && IPAddress.IsLoopback(ip));
}
