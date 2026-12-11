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
    private readonly Dictionary<string, TextBlock> _values = new();
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };
    private CancellationTokenSource? _cts;
    private Task? _session;
    private MetricsSampler? _sampler;
    private bool _allowClose;
    private bool _configurationReady;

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
        root.Children.Add(header);
        var right = new StackPanel { Spacing = 16 };
        var controls = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        controls.Children.Add(_start); controls.Children.Add(_stop); controls.Children.Add(_settingsButton); right.Children.Add(controls);
        right.Children.Add(_summary);
        right.Children.Add(_status);
        var cards = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*,*") };
        string[] labels = { "In world", "TCP connected", "Launched", "Elapsed", "Incoming packets/s", "Outgoing packets/s", "Download KiB/s", "Upload KiB/s", "CPU %", "Private RAM MiB", "Disconnects", "Reconnects", "Average drain ms", "Max drain ms" };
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
        var dashboard = new ScrollViewer { Content = right };
        Grid.SetRow(dashboard, 1); root.Children.Add(dashboard);
        Content = root;
        _settingsButton.Click += async (_, _) =>
        {
            var result = await new SettingsWindow(_config, _configPath).ShowDialog<BotConfig?>(this);
            if (result is not null) { _config = result; _configurationReady = true; _start.IsEnabled = true; _status.Text = "Configuration applied"; UpdateSummary(); }
        };
        _start.Click += async (_, _) => await StartAsync();
        _stop.Click += (_, _) => RequestStop();
        _timer.Tick += (_, _) => Refresh();
        Closing += async (_, e) =>
        {
            if (_allowClose || _session is null) return;
            e.Cancel = true;
            RequestStop();
            try { await _session; } catch { }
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
        using var cts = new CancellationTokenSource();
        using var sampler = new MetricsSampler(runner);
        _cts = cts; _sampler = sampler;
        _settingsButton.IsEnabled = false; _start.IsEnabled = false; _stop.IsEnabled = true;
        _status.Text = "Running";
        _session = Task.Run(() => runner.RunAsync(cts.Token));
        _timer.Interval = TimeSpan.FromMilliseconds(_config.DashboardIntervalMs);
        _timer.Start();
        try { await _session; _status.Text = cts.IsCancellationRequested ? "Stopped" : "Completed"; }
        catch (OperationCanceledException) when (cts.IsCancellationRequested) { _status.Text = "Stopped"; }
        catch (Exception ex) { _status.Text = "Benchmark failed: " + ex.Message; }
        finally
        {
            _timer.Stop(); Refresh(); _sampler = null; _cts = null; _session = null;
            _settingsButton.IsEnabled = true; _start.IsEnabled = true; _stop.IsEnabled = false;
        }
    }

    private void RequestStop()
    {
        if (_cts is null) return;
        _stop.IsEnabled = false; _status.Text = "Stopping…"; _cts.Cancel();
    }

    private void Refresh()
    {
        if (_sampler is null) return;
        var s = _sampler.Sample();
        void Set(string key, object value) => _values[key].Text = Convert.ToString(value, CultureInfo.InvariantCulture);
        Set("In world", $"{s.InWorld} / {s.Target}"); Set("TCP connected", s.Connected); Set("Launched", s.Launched);
        Set("Elapsed", s.Elapsed.ToString(@"d\.hh\:mm\:ss")); Set("Incoming packets/s", s.PacketsInPerSecond.ToString("F0"));
        Set("Outgoing packets/s", s.PacketsOutPerSecond.ToString("F0"));
        Set("Download KiB/s", (s.BytesInPerSecond / 1024).ToString("F1")); Set("Upload KiB/s", (s.BytesOutPerSecond / 1024).ToString("F1"));
        Set("CPU %", s.CpuPercent.ToString("F1")); Set("Private RAM MiB", s.PrivateMemoryMb.ToString("F1"));
        Set("Disconnects", s.Disconnects); Set("Reconnects", s.Reconnects);
        Set("Average drain ms", s.AverageDrainMs.ToString("F2")); Set("Max drain ms", s.MaxDrainMs.ToString("F2"));
    }
}
