using System.Text.Json;
using System.Globalization;
namespace StressBotBenchmark;

public sealed record SessionRecord(Guid Id, DateTimeOffset Started, string Host, int Port, int Target, string Outcome, BenchmarkSnapshot Final, int PeakBots, double PeakCpu, double PeakMemory, double PeakRx, double PeakTx, DiagnosticEntry[] Errors);
public sealed class SessionAccumulator
{
    private readonly Guid _id = Guid.NewGuid();
    private readonly DateTimeOffset _started = DateTimeOffset.UtcNow;
    private readonly string _host;
    private readonly int _port, _target;
    private int _bots;
    private double _cpu, _memory, _rx, _tx;
    private BenchmarkSnapshot? _last;
    public SessionAccumulator(BotConfig config) { _host = config.Host; _port = config.Port; _target = config.BotCount; }
    public void Observe(BenchmarkSnapshot s, bool final = false)
    {
        bool first = _last is null;
        _last = s;
        _memory = Math.Max(_memory,s.PrivateMemoryMb);
        _bots = Math.Max(_bots,s.InWorld);
        if (!final || first) { _cpu = Math.Max(_cpu,s.CpuPercent); _memory = Math.Max(_memory,s.PrivateMemoryMb); _rx = Math.Max(_rx,s.PacketsInPerSecond); _tx = Math.Max(_tx,s.PacketsOutPerSecond); }
    }
    public SessionRecord Finish(string outcome, DiagnosticEntry[] errors) =>
        new(_id,_started,_host,_port,_target,outcome,_last ?? throw new InvalidOperationException("No samples"),_bots,_cpu,_memory,_rx,_tx,errors);
}
public static class SessionHistory
{
    public static string DirectoryPath => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),"StressBotBenchmark","sessions");
    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true };
    public static string ToJson(SessionRecord record) => JsonSerializer.Serialize(record,Options);
    public static async Task SaveAsync(SessionRecord record)
    {
        Directory.CreateDirectory(DirectoryPath);
        var path = Path.Combine(DirectoryPath,record.Id.ToString("N")+".json");
        var temp = path+".tmp";
        try { await File.WriteAllTextAsync(temp,ToJson(record)); File.Move(temp,path,true); }
        finally { if(File.Exists(temp)) File.Delete(temp); }
    }
    public static SessionRecord[] Load(out int skipped)
    {
        skipped = 0;
        if(!Directory.Exists(DirectoryPath)) return [];
        var records = new List<SessionRecord>();
        foreach(var path in Directory.EnumerateFiles(DirectoryPath,"*.json"))
        {
            try { var r = JsonSerializer.Deserialize<SessionRecord>(File.ReadAllText(path)); if(r is null || r.Final is null || r.Errors is null || r.Errors.Any(e => e is null) || r.Host is null || r.Outcome is null) skipped++; else records.Add(r); }
            catch (Exception ex) when (ex is IOException or JsonException or UnauthorizedAccessException) { skipped++; }
        }
        return records.OrderByDescending(r=>r.Started).ToArray();
    }
    public static string ToCsv(IEnumerable<SessionRecord> records)
    {
        static string Cell(object value)
        {
            var s = Convert.ToString(value,CultureInfo.InvariantCulture) ?? "";
            if(value is string && s.Length>0 && "=+-@\t\r\n".Contains(s[0])) s="'"+s;
            return "\"" + s.Replace("\"","\"\"") + "\"";
        }
        var rows = records.Select(r=>string.Join(",",new object[]{r.Id,r.Started.ToString("O"),r.Host,r.Port,r.Target,r.Outcome,r.Final.Elapsed.TotalSeconds,r.PeakBots,r.Final.PacketsIn,r.Final.PacketsOut,r.Final.BytesIn,r.Final.BytesOut,r.PeakRx,r.PeakTx,r.PeakCpu,r.PeakMemory,r.Final.Disconnects,r.Final.Reconnects,r.Final.ResponseSession?.P50Ms ?? 0,r.Final.ResponseSession?.P99Ms ?? 0,r.Final.ProbeTimeouts}.Select(Cell)));
        return "id,started_utc,host,port,target,outcome,duration_seconds,peak_bots,packets_in,packets_out,bytes_in,bytes_out,peak_rx_pps,peak_tx_pps,peak_cpu_percent,peak_memory_mib,disconnects,reconnects,response_p50_ms,response_p99_ms,probe_timeouts\n"+string.Join("\n",rows)+"\n";
    }
}
