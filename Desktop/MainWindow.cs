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
    private readonly TextBox _host = new(), _port = new(), _count = new(), _prefix = new(), _password = new() { PasswordChar = '●' };
    private readonly TextBox _apiUrl = new(), _delay = new(), _burst = new(), _pause = new();
    private readonly CheckBox _api = new() { Content = "HTTP API login" }, _reconnect = new() { Content = "Reconnect" };
    private readonly CheckBox _walk = new() { Content = "Walk" }, _attack = new() { Content = "Attack" }, _spell = new() { Content = "Spell" }, _chat = new() { Content = "Chat" };
    private readonly Button _start = new() { Content = "Start benchmark" }, _stop = new() { Content = "Stop", IsEnabled = false };
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap };
    private readonly Dictionary<string, TextBlock> _values = new();
    private readonly StackPanel _settings = new() { Spacing = 10 };
    private readonly DispatcherTimer _timer = new() { Interval = TimeSpan.FromSeconds(1) };
    private CancellationTokenSource? _cts;
    private Task? _session;
    private MetricsSampler? _sampler;
    private bool _allowClose;

    public MainWindow()
    {
        Title = "StressBotBenchmark";
        Width = 1120; Height = 760; MinWidth = 720; MinHeight = 520;
        try { _config = BotConfig.Load(); }
        catch (Exception ex) { _status.Text = "Config load failed: " + ex.Message; }
        Populate();
        var root = new Grid { Margin = new Thickness(24), ColumnDefinitions = new ColumnDefinitions("300,*"), RowDefinitions = new RowDefinitions("Auto,*") };
        var header = new TextBlock { Text = "StressBotBenchmark  /  Live session", FontSize = 25, FontWeight = FontWeight.SemiBold, Margin = new Thickness(0,0,0,20) };
        Grid.SetColumnSpan(header, 2); root.Children.Add(header);
        AddField("Host", _host); AddField("Port", _port); AddField("Bot count", _count);
        AddField("Account prefix", _prefix); AddField("Password", _password);
        _settings.Children.Add(_api); AddField("API URL", _apiUrl);
        AddField("Login delay (ms)", _delay); AddField("Burst size", _burst); AddField("Burst pause (ms)", _pause);
        foreach (var check in new[] { _reconnect, _walk, _attack, _spell, _chat }) _settings.Children.Add(check);
        var save = new Button { Content = "Save config.json" };
        save.Click += (_, _) => SaveConfig();
        _settings.Children.Add(save);
        var scroll = new ScrollViewer { Content = _settings, Margin = new Thickness(0,0,24,0) };
        Grid.SetRow(scroll, 1); root.Children.Add(scroll);
        var right = new StackPanel { Spacing = 16 };
        var controls = new StackPanel { Orientation = Orientation.Horizontal, Spacing = 10 };
        controls.Children.Add(_start); controls.Children.Add(_stop); right.Children.Add(controls);
        right.Children.Add(_status);
        var cards = new Grid { ColumnDefinitions = new ColumnDefinitions("*,*") };
        string[] labels = { "In world", "TCP connected", "Launched", "Elapsed", "Incoming packets/s", "Outgoing packets/s", "Download KiB/s", "Upload KiB/s", "CPU %", "Private RAM MiB", "Disconnects", "Reconnects", "Average drain ms", "Max drain ms" };
        for (int i = 0; i < labels.Length; i++)
        {
            if (i % 2 == 0) cards.RowDefinitions.Add(new RowDefinition(GridLength.Auto));
            var value = new TextBlock { Text = "—", FontSize = 24, FontWeight = FontWeight.SemiBold };
            _values.Add(labels[i], value);
            var stack = new StackPanel { Spacing = 6 };
            stack.Children.Add(new TextBlock { Text = labels[i], Opacity = .7 }); stack.Children.Add(value);
            var card = new Border { Background = new SolidColorBrush(Color.Parse("#202833")), CornerRadius = new CornerRadius(8), Padding = new Thickness(14), Margin = new Thickness(0,0,10,10), Child = stack };
            Grid.SetRow(card, i / 2); Grid.SetColumn(card, i % 2); cards.Children.Add(card);
        }
        right.Children.Add(cards);
        var dashboard = new ScrollViewer { Content = right };
        Grid.SetRow(dashboard, 1); Grid.SetColumn(dashboard, 1); root.Children.Add(dashboard);
        Content = root;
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

    private void AddField(string label, TextBox input)
    {
        _settings.Children.Add(new TextBlock { Text = label, Opacity = .8 });
        _settings.Children.Add(input);
    }

    private void Populate()
    {
        _host.Text = _config.Host; _port.Text = _config.Port.ToString(); _count.Text = _config.BotCount.ToString();
        _prefix.Text = _config.Prefix; _password.Text = _config.Password; _apiUrl.Text = _config.ApiLoginUrl;
        _delay.Text = _config.LoginDelayMs.ToString(CultureInfo.InvariantCulture);
        _burst.Text = _config.BurstSize.ToString(); _pause.Text = _config.BurstPauseMs.ToString(CultureInfo.InvariantCulture);
        _api.IsChecked = _config.UseApiLogin; _reconnect.IsChecked = _config.Reconnect;
        _walk.IsChecked = _config.EnableRandomWalk; _attack.IsChecked = _config.EnableAttack;
        _spell.IsChecked = _config.EnableSpell; _chat.IsChecked = _config.EnableChat;
    }

    private BotConfig ReadConfig()
    {
        var c = JsonSerializer.Deserialize<BotConfig>(JsonSerializer.Serialize(_config))!;
        c.Host = _host.Text?.Trim() ?? "";
        if (string.IsNullOrWhiteSpace(c.Host)) throw new ArgumentException("Host is required.");
        c.Port = ReadInt(_port, "Port", 1, 65535);
        c.BotCount = ReadInt(_count, "Bot count", 1, int.MaxValue);
        c.Prefix = _prefix.Text?.Trim() ?? ""; c.Password = _password.Text ?? "";
        if (c.Prefix.Length == 0) throw new ArgumentException("Account prefix is required.");
        c.UseApiLogin = _api.IsChecked == true; c.ApiLoginUrl = _apiUrl.Text?.Trim() ?? "";
        if (c.UseApiLogin && (!Uri.TryCreate(c.ApiLoginUrl, UriKind.Absolute, out var uri) || (uri.Scheme != "http" && uri.Scheme != "https")))
            throw new ArgumentException("API URL must be HTTP or HTTPS.");
        c.LoginDelayMs = ReadDelay(_delay, "Login delay"); c.BurstSize = ReadInt(_burst, "Burst size", 1, int.MaxValue);
        c.BurstPauseMs = ReadDelay(_pause, "Burst pause");
        c.Reconnect = _reconnect.IsChecked == true; c.EnableRandomWalk = _walk.IsChecked == true;
        c.EnableAttack = _attack.IsChecked == true; c.EnableSpell = _spell.IsChecked == true; c.EnableChat = _chat.IsChecked == true;
        return c;
    }

    private static int ReadInt(TextBox box, string name, int min, int max) =>
        int.TryParse(box.Text, out int n) && n >= min && n <= max ? n : throw new ArgumentException($"{name}: enter an integer between {min} and {max}.");
    private static double ReadDelay(TextBox box, string name) =>
        double.TryParse(box.Text, NumberStyles.Float, CultureInfo.InvariantCulture, out double n) && double.IsFinite(n) && n >= 0 && n <= int.MaxValue ? n : throw new ArgumentException($"{name}: enter a non-negative number of milliseconds.");

    private void SaveConfig()
    {
        try
        {
            var c = ReadConfig();
            File.WriteAllText(BotConfig.DefaultFileName, JsonSerializer.Serialize(c, new JsonSerializerOptions { WriteIndented = true }));
            _config = c; _status.Text = "Configuration saved.";
        }
        catch (Exception ex) { _status.Text = ex.Message; }
    }

    private async Task StartAsync()
    {
        if (_session is not null) return;
        try { _config = ReadConfig(); }
        catch (Exception ex) { _status.Text = ex.Message; return; }
        var runner = new BenchmarkRunner(_config);
        using var cts = new CancellationTokenSource();
        using var sampler = new MetricsSampler(runner);
        _cts = cts; _sampler = sampler;
        _settings.IsEnabled = false; _start.IsEnabled = false; _stop.IsEnabled = true;
        _status.Text = "Running";
        _session = Task.Run(() => runner.RunAsync(cts.Token));
        _timer.Start();
        try { await _session; _status.Text = cts.IsCancellationRequested ? "Stopped" : "Completed"; }
        catch (OperationCanceledException) when (cts.IsCancellationRequested) { _status.Text = "Stopped"; }
        catch (Exception ex) { _status.Text = "Benchmark failed: " + ex.Message; }
        finally
        {
            _timer.Stop(); Refresh(); _sampler = null; _cts = null; _session = null;
            _settings.IsEnabled = true; _start.IsEnabled = true; _stop.IsEnabled = false;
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
        Set("Elapsed", s.Elapsed.ToString(@"hh\:mm\:ss")); Set("Incoming packets/s", s.PacketsInPerSecond.ToString("F0"));
        Set("Outgoing packets/s", s.PacketsOutPerSecond.ToString("F0"));
        Set("Download KiB/s", (s.BytesInPerSecond / 1024).ToString("F1")); Set("Upload KiB/s", (s.BytesOutPerSecond / 1024).ToString("F1"));
        Set("CPU %", s.CpuPercent.ToString("F1")); Set("Private RAM MiB", s.PrivateMemoryMb.ToString("F1"));
        Set("Disconnects", s.Disconnects); Set("Reconnects", s.Reconnects);
        Set("Average drain ms", s.AverageDrainMs.ToString("F2")); Set("Max drain ms", s.MaxDrainMs.ToString("F2"));
    }
}
