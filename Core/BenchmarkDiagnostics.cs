using System.Net.Sockets;
namespace StressBotBenchmark;
public sealed record DiagnosticEntry(string Reason, long Count, DateTimeOffset LastSeen);
public sealed class BenchmarkDiagnostics
{
    private readonly object _gate = new();
    private readonly Dictionary<string, DiagnosticEntry> _entries = new();
    public void Record(Exception error)
    {
        var socket = error as SocketException ?? error.InnerException as SocketException;
        string reason = socket is not null ? $"Socket: {socket.SocketErrorCode}" : error switch
        {
            HttpRequestException http => $"HTTP: {http.StatusCode?.ToString() ?? http.HttpRequestError.ToString()}",
            EndOfStreamException => "Remote closed connection",
            OperationCanceledException => "Operation timed out or canceled",
            IOException when error.Message == "API login failed" => "API login failed",
            _ when error.Message == "Invalid challenge received" => "Invalid challenge received",
            _ => error.GetType().Name
        };
        lock (_gate)
        {
            if (!_entries.ContainsKey(reason) && _entries.Count >= 63) reason = "Other errors";
            _entries.TryGetValue(reason, out var previous);
            _entries[reason] = new(reason, (previous?.Count ?? 0) + 1, DateTimeOffset.UtcNow);
        }
    }
    public DiagnosticEntry[] Snapshot()
    {
        lock (_gate) return _entries.Values.OrderByDescending(x => x.Count).ToArray();
    }
}
