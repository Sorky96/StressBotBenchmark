using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Platform.Storage;
using Avalonia.Media;
namespace StressBotBenchmark.Desktop;
public sealed class HistoryWindow : Window
{
    private readonly ComboBox _a = new(), _b = new();
    private readonly TextBlock _details = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap };
    private SessionRecord[] _records = [];
    public HistoryWindow()
    {
        Title="Benchmark history"; Width=850; Height=650;
        WindowStartupLocation=WindowStartupLocation.CenterOwner;
        var panel=new StackPanel { Margin=new Thickness(20), Spacing=12 };
        panel.Children.Add(new TextBlock { Text="Compare saved sessions", FontSize=24 });
        panel.Children.Add(new TextBlock { Text="Session A" }); panel.Children.Add(_a);
        panel.Children.Add(new TextBlock { Text="Session B (optional)" }); panel.Children.Add(_b);
        var buttons=new StackPanel { Orientation=Orientation.Horizontal, Spacing=8 };
        foreach(var label in new[]{"Refresh","Export selected JSON","Export all CSV"})
        {
            var button=new Button { Content=label }; buttons.Children.Add(button);
            button.Click+=async (_,_)=> { if(label=="Refresh") Load(); else await ExportAsync(label=="Export all CSV"); };
        }
        panel.Children.Add(buttons); panel.Children.Add(_status); panel.Children.Add(_details);
        Content=new ScrollViewer { Content=panel };
        _a.SelectionChanged+=(_,_)=>Compare(); _b.SelectionChanged+=(_,_)=>Compare(); Load();
    }
    private void Load()
    {
        try
        {
            _records=SessionHistory.Load(out var skipped);
            var names=_records.Select(r=>$"{r.Started.ToLocalTime():yyyy-MM-dd HH:mm:ss} | {r.Host}:{r.Port} | {r.Target} bots | {r.Outcome}").ToArray();
            _a.ItemsSource=names; _b.ItemsSource=new[]{"None"}.Concat(names).ToArray();
            _a.SelectedIndex=names.Length>0?0:-1; _b.SelectedIndex=0;
            _status.Text=$"{names.Length} sessions; {skipped} unreadable files. {SessionHistory.DirectoryPath}";
        }
        catch(Exception ex) { _status.Text="History load failed: "+ex.Message; }
    }
    private void Compare()
    {
        if(_a.SelectedIndex<0 || _a.SelectedIndex>=_records.Length) { _details.Text="No saved sessions."; return; }
        var a=_records[_a.SelectedIndex]; var b=_b.SelectedIndex>0 && _b.SelectedIndex<=_records.Length?_records[_b.SelectedIndex-1]:null;
        var lines=new List<string>();
        void Metric(string name,Func<SessionRecord,double> get)
        {
            var x=get(a); lines.Add(b is null?$"{name}: {x:N2}":$"{name}: A {x:N2} | B {get(b):N2} | B − A {get(b)-x:+0.00;-0.00;0.00}");
        }
        Metric("Duration (s)",r=>r.Final.Elapsed.TotalSeconds); Metric("Peak bots",r=>r.PeakBots);
        Metric("Mean RX packets/s",r=>r.Final.PacketsIn/Math.Max(.001,r.Final.Elapsed.TotalSeconds));
        Metric("Mean TX packets/s",r=>r.Final.PacketsOut/Math.Max(.001,r.Final.Elapsed.TotalSeconds));
        Metric("Peak RX packets/s",r=>r.PeakRx); Metric("Peak TX packets/s",r=>r.PeakTx);
        Metric("Peak CPU (%)",r=>r.PeakCpu); Metric("Peak RAM (MiB)",r=>r.PeakMemory);
        Metric("Response p50 (ms)",r=>r.Final.ResponseSession?.P50Ms ?? 0); Metric("Response p99 (ms)",r=>r.Final.ResponseSession?.P99Ms ?? 0);
        Metric("Unanswered probes",r=>r.Final.ProbeTimeouts);
        Metric("Disconnects",r=>r.Final.Disconnects); Metric("Reconnects",r=>r.Final.Reconnects);
        lines.Add("A errors: "+string.Join(", ",a.Errors.Select(e=>$"{e.Reason}: {e.Count}")));
        if(b is not null) lines.Add("B errors: "+string.Join(", ",b.Errors.Select(e=>$"{e.Reason}: {e.Count}")));
        _details.Text=string.Join("\n",lines);
    }
    private async Task ExportAsync(bool csv)
    {
        try
        {
            if(_records.Length==0 || (!csv && _a.SelectedIndex<0)) return;
            var file=await StorageProvider.SaveFilePickerAsync(new FilePickerSaveOptions { Title="Export benchmark", SuggestedFileName=csv?"sessions.csv":"session.json", DefaultExtension=csv?"csv":"json" });
            if(file is null) return;
            await using var stream=await file.OpenWriteAsync(); stream.SetLength(0);
            await using var writer=new StreamWriter(stream);
            await writer.WriteAsync(csv?SessionHistory.ToCsv(_records):SessionHistory.ToJson(_records[_a.SelectedIndex]));
            _status.Text="Exported.";
        }
        catch(Exception ex) { _status.Text="Export failed: "+ex.Message; }
    }
}
