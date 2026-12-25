using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using System.Globalization;
using System.Text.Json;

namespace StressBotBenchmark.Desktop;

public sealed class MainWindow : Window
{
    private BotConfig _config = new();
    private readonly Button _settingsButton = new() { Content = "Settings" };
    private readonly TextBlock _summary = new() { TextWrapping = TextWrapping.Wrap };
    private readonly string _configPath = File.Exists(BotConfig.DefaultFileName) ? Path.GetFullPath(BotConfig.DefaultFileName) :
        File.Exists(Path.Combine(AppContext.BaseDirectory, BotConfig.DefaultFileName)) ? Path.Combine(AppContext.BaseDirectory, BotConfig.DefaultFileName) : Path.GetFullPath(BotConfig.DefaultFileName);
    private readonly Button _start = new() { Content = "Start benchmark" }, _stop = new() { Content = "Stop", IsEnabled = false };
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap };
    private readonly TextBlock _warning = new() { TextWrapping = TextWrapping.Wrap, Foreground = Brushes.Orange, IsVisible = false };
    private readonly Dictionary<string, TextBlock> _values = new();
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };
    private CancellationTokenSource? _cts;
    private Task? _session;
    private MetricsSampler? _sampler;
    private bool _allowClose;
    private bool _configurationReady;
    private readonly Queue<BenchmarkSnapshot> _history = new();
    private readonly List<TrendChart> _charts = new();
    private readonly TextBlock _errors = new() { TextWrapping = TextWrapping.Wrap };
    private readonly ComboBox _range = new() { ItemsSource = new[] { "1 minute", "5 minutes", "15 minutes" }, SelectedIndex = 1 };
    private readonly CheckBox _pause = new() { Content = "Pause charts" };
    private readonly TextBox _filter = new() { Watermark = "Filter error categories" };
    private BenchmarkDiagnostics? _diagnostics;
    private SessionAccumulator? _recording;
    private Task? _completion;
    private void UpdateCharts()
    {
        if (_pause.IsChecked == true) return;
        var seconds = _range.SelectedIndex switch { 0 => 60, 2 => 900, _ => 300 };
        var cutoff = (_history.LastOrDefault()?.Elapsed.TotalSeconds ?? 0) - seconds;
        var samples = _history.Where(s => s.Elapsed.TotalSeconds >= cutoff).ToArray();
        foreach (var chart in _charts) chart.Update(samples);
    }
    private void UpdateErrors()
    {
        var entries = _diagnostics?.Snapshot() ?? [];
        var filtered = entries.Where(e => e.Reason.Contains(_filter.Text ?? "", StringComparison.OrdinalIgnoreCase));
        _errors.Text = $"Total failures: {entries.Sum(e => e.Count):N0}\n" + string.Join("\n", filtered.Select(e => $"{e.LastSeen.ToLocalTime():HH:mm:ss}   {e.Count,8:N0}   {e.Reason}"));
    }

    public MainWindow()
    {
        Title = "StressBotBenchmark";
        Width = 1120; Height = 760; MinWidth = 720; MinHeight = 520;
        try { _config = BotConfig.Load(); _configurationReady = true; }
        catch (Exception ex) { _status.Text = "Config load failed: " + ex.Message; }
        _start.IsEnabled = _configurationReady;
        UpdateSummary();
        var root = new Grid { Margin = new Thickness(24), RowDefinitions = new RowDefinitions("Auto,*") };
        var header = new TextBlock { Text = "StressBotBenchmark  /  Live session", FontSize = 25, FontWeight = FontWeight.SemiBold, Margin = new Thickness(0,0,0,20) };
        root.Background = new SolidColorBrush(Color.Parse("#111923"));
        root.Children.Add(header);
        var right = new StackPanel { Spacing = 16 };
        var controls = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        controls.Children.Add(_start); controls.Children.Add(_stop); controls.Children.Add(_settingsButton); var historyButton = new Button { Content = "History" };
        historyButton.Click += async (_,_) => await new HistoryWindow().ShowDialog(this);
        controls.Children.Add(historyButton); right.Children.Add(controls);
        right.Children.Add(_summary);
        right.Children.Add(_status);
        right.Children.Add(_warning);
        var cards = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*,*") };
        string[] labels = { "In world", "TCP connected", "Launched", "Elapsed", "Incoming packets/s", "Outgoing packets/s", "Download KiB/s", "Upload KiB/s", "CPU %", "Private RAM MiB", "Disconnects", "Reconnects", "Average drain ms", "Max drain ms", "Response p50 ms", "Response p99 ms", "Unanswered probes", "Longest wait now ms" };
        for (int i = 0; i < labels.Length; i++)
        {
            if (i % 3 == 0) cards.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            var value = new TextBlock { Text = "—", FontSize = 24, FontWeight = FontWeight.SemiBold };
            _values.Add(labels[i], value);
            var stack = new StackPanel { Spacing = 6 };
            stack.Children.Add(new TextBlock { Text = labels[i], Opacity = .7 }); stack.Children.Add(value);
            var card = new Border { Background = new SolidColorBrush(Color.Parse("#202833")), CornerRadius = new CornerRadius(8), Padding = new Thickness(14), Margin = new Thickness(0,0,10,10), Child = stack };
            Grid.SetRow(card, i / 3); Grid.SetColumn(card, i % 3); cards.Children.Add(card);
        }
        right.Children.Add(cards);
        var chartControls = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 12 };
        chartControls.Children.Add(new TextBlock { Text = "Live trends", FontSize = 20 });
        chartControls.Children.Add(_range); chartControls.Children.Add(_pause); right.Children.Add(chartControls);
        var chartGrid = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*") };
        var cyan = Color.Parse("#39C5CF"); var blue = Color.Parse("#81A9FF"); var green = Color.Parse("#73D69A");
        void AddChart(string title, double max, params (string, Color, Func<BenchmarkSnapshot,double>)[] series)
        {
            int index = _charts.Count;
            if (index % 2 == 0) chartGrid.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            var chart = new TrendChart(max, series); _charts.Add(chart);
            var stack = new StackPanel { Spacing = 6 };
            stack.Children.Add(new TextBlock { Text = title, FontSize = 16, FontWeight = FontWeight.SemiBold });
            stack.Children.Add(chart);
            var card = new Border { Background = new SolidColorBrush(Color.Parse("#202833")), CornerRadius = new CornerRadius(8), Padding = new Thickness(12), Margin = new Thickness(0,0,10,10), Child = stack };
            Grid.SetRow(card,index/2); Grid.SetColumn(card,index%2); chartGrid.Children.Add(card);
        }
        AddChart("Bot population", 1, ("Launched",blue,s=>s.Launched),("TCP",cyan,s=>s.Connected),("In world",green,s=>s.InWorld));
        AddChart("Packets / second", 1, ("RX",cyan,s=>s.PacketsInPerSecond),("TX",blue,s=>s.PacketsOutPerSecond));
        AddChart("Network (KiB/s)", 1, ("RX",cyan,s=>s.BytesInPerSecond/1024),("TX",blue,s=>s.BytesOutPerSecond/1024));
        AddChart("Process CPU (%)", 100, ("CPU",green,s=>s.CpuPercent));
        AddChart("Private memory (MiB)", 1, ("RAM",blue,s=>s.PrivateMemoryMb));
        AddChart("Send drain (ms)", 1, ("Average",cyan,s=>s.AverageDrainMs),("Session max",blue,s=>s.MaxDrainMs));
        AddChart("Bot activity", 1, ("Attacking",green,s=>s.ActiveAttackers),("Taking damage",blue,s=>s.TakingDamage));
        AddChart("Connection failures", 1, ("Failures",Color.Parse("#FF8B82"),s=>s.Disconnects),("Retries",blue,s=>s.Reconnects));
        AddChart("Response time, 5 s window (ms)", 1, ("p50",cyan,s=>s.Response?.P50Ms ?? 0),("p99",blue,s=>s.Response?.P99Ms ?? 0));
        AddChart("Longest unanswered probe (ms)", 1, ("Waiting",Color.Parse("#FF8B82"),s=>s.LongestWaitMs));
        right.Children.Add(chartGrid);
        right.Children.Add(new TextBlock { Text = "Diagnostics — grouped failures", FontSize = 20 });
        right.Children.Add(_filter); right.Children.Add(_errors);
        _range.SelectionChanged += (_,_) => UpdateCharts();
        _pause.IsCheckedChanged += (_,_) => UpdateCharts();
        _filter.TextChanged += (_,_) => UpdateErrors();
        var dashboard = new ScrollViewer { Content = right };
        Grid.SetRow(dashboard, 1); root.Children.Add(dashboard);
        Content = root;
        _settingsButton.Click += async (_, _) =>
        {
            var result = await new SettingsWindow(_config, _configPath).ShowDialog<BotConfig?>(this);
            if (result is not null) { _config = result; _configurationReady = true; _start.IsEnabled = true; _status.Text = "Configuration applied"; UpdateSummary(); }
        };
        _start.Click += async (_, _) => { _completion = StartAsync(); await _completion; };
        _stop.Click += (_, _) => RequestStop();
        _timer.Tick += (_, _) => Refresh();
        Closing += async (_, e) =>
        {
            if (_allowClose || _session is null) return;
            e.Cancel = true;
            RequestStop();
            try { await (_completion ?? _session); } catch { }
            _allowClose = true;
            Close();
        };
    }

    private void UpdateSummary() => _summary.Text = $"{_config.Host}:{_config.Port}  |  {_config.BotCount:N0} bots  |  Burst {_config.BurstSize}  |  Refresh {_config.DashboardIntervalMs} ms";

    private async Task StartAsync()
    {
        if (_session is not null || !_configurationReady) return;
        try { SettingsWindow.Validate(_config); }
        catch (Exception ex) { _status.Text = ex.Message; return; }
        var runner = new BenchmarkRunner(_config);
        _diagnostics = runner.Metrics.Diagnostics;
        _recording = new SessionAccumulator(_config);
        _history.Clear();
        foreach (var chart in _charts) chart.Update([]);
        UpdateErrors();
        using var cts = new CancellationTokenSource();
        using var sampler = new MetricsSampler(runner);
        _cts = cts; _sampler = sampler;
        _settingsButton.IsEnabled = false; _start.IsEnabled = false; _stop.IsEnabled = true;
        _status.Text = "Running";
        _session = Task.Run(() => runner.RunAsync(cts.Token));
        _timer.Interval = TimeSpan.FromMilliseconds(_config.DashboardIntervalMs);
        _timer.Start();
        string outcome = "Completed";
        try { await _session; outcome = cts.IsCancellationRequested ? "Stopped" : "Completed"; _status.Text = cts.IsCancellationRequested ? "Stopped" : "Completed"; }
        catch (OperationCanceledException) when (cts.IsCancellationRequested) { outcome = "Stopped"; _status.Text = "Stopped"; }
        catch (Exception ex) { outcome = "Failed"; _status.Text = "Benchmark failed: " + ex.Message; }
        finally
        {
            _timer.Stop();
            _stop.IsEnabled = false;
            try
            {
                Refresh();
                var record = _recording!.Finish(outcome, _diagnostics!.Snapshot());
                await SessionHistory.SaveAsync(record);
            }
            catch (Exception ex) { _status.Text += " | History save failed: " + ex.Message; }
            finally { _recording = null; _sampler = null; _cts = null; _session = null; }
            _settingsButton.IsEnabled = true; _start.IsEnabled = true; _stop.IsEnabled = false;
        }
    }

    private void RequestStop()
    {
        if (_cts is null || _session?.IsCompleted == true) return;
        _stop.IsEnabled = false; _status.Text = "Stopping…"; _cts.Cancel();
    }

    private void Refresh()
    {
        if (_sampler is null) return;
        var s = _sampler.Sample();
        _recording?.Observe(s, !_timer.IsEnabled);
        if (_history.Count == 0 || s.Elapsed - _history.Last().Elapsed >= TimeSpan.FromMilliseconds(500) || !_timer.IsEnabled)
        {
            _history.Enqueue(s);
            while (_history.Count > 1802 || s.Elapsed - _history.Peek().Elapsed > TimeSpan.FromMinutes(15)) _history.Dequeue();
        }
        UpdateCharts(); UpdateErrors();
        void Set(string key, object value) => _values[key].Text = Convert.ToString(value, CultureInfo.InvariantCulture);
        Set("In world", $"{s.InWorld} / {s.Target}"); Set("TCP connected", s.Connected); Set("Launched", s.Launched);
        Set("Elapsed", s.Elapsed.ToString(@"d\.hh\:mm\:ss")); Set("Incoming packets/s", s.PacketsInPerSecond.ToString("F0"));
        Set("Outgoing packets/s", s.PacketsOutPerSecond.ToString("F0"));
        Set("Download KiB/s", (s.BytesInPerSecond / 1024).ToString("F1")); Set("Upload KiB/s", (s.BytesOutPerSecond / 1024).ToString("F1"));
        Set("CPU %", $"{s.CpuPercent:F1} ({s.CpuCores:F1} cores)"); Set("Private RAM MiB", s.PrivateMemoryMb.ToString("F1"));
        Set("Disconnects", s.Disconnects); Set("Reconnects", s.Reconnects);
        Set("Average drain ms", s.AverageDrainMs.ToString("F2")); Set("Max drain ms", s.MaxDrainMs.ToString("F2"));
        bool answered = s.Response is { Samples: > 0 };
        Set("Response p50 ms", answered ? s.Response!.P50Ms.ToString("F0") : "—"); Set("Response p99 ms", answered ? s.Response!.P99Ms.ToString("F0") : "—");
        Set("Unanswered probes", s.ProbeTimeouts); Set("Longest wait now ms", s.LongestWaitMs.ToString("F0"));
        _warning.Text = s.Warning is null ? "" : "Warning: " + s.Warning; _warning.IsVisible = s.Warning is not null;
    }
}
