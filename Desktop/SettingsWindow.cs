using Avalonia;
using Avalonia.Controls;
using Avalonia.Layout;
using Avalonia.Media;
using System.Globalization;
using System.Reflection;
using System.Text.Json;

namespace StressBotBenchmark.Desktop;

public sealed class SettingsWindow : Window
{
    private readonly Dictionary<PropertyInfo, Control> _fields = new();
    private readonly TextBlock _error = new() { TextWrapping = TextWrapping.Wrap };
    private readonly string _path;

    public SettingsWindow(BotConfig config, string path)
    {
        _path = path;
        Title = "Benchmark settings"; Width = 680; Height = 680; MinWidth = 460; MinHeight = 420;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        var root = new DockPanel { Margin = new Thickness(20) };
        var footer = new StackPanel { Spacing = 8 };
        footer.Children.Add(_error);
        var buttons = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Spacing = 8 };
        foreach (var label in new[] { "Reset defaults", "Cancel", "Apply", "Save & apply" })
        {
            var button = new Button { Content = label };
            button.Click += (_, _) =>
            {
                if (label == "Cancel") { Close(null); return; }
                if (label == "Reset defaults") { Populate(new BotConfig()); return; }
                try
                {
                    var result = Read();
                    if (label == "Save & apply")
                        File.WriteAllText(_path, JsonSerializer.Serialize(result, new JsonSerializerOptions { WriteIndented = true }));
                    Close(result);
                }
                catch (Exception ex) { _error.Text = ex.Message; }
            };
            buttons.Children.Add(button);
        }
        footer.Children.Add(buttons); DockPanel.SetDock(footer, Dock.Bottom); root.Children.Add(footer);
        var tabs = new TabControl();
        var groups = new (string Name, string[] Fields)[]
        {
            ("Connection", new[] { "Host", "Port", "UseApiLogin", "ApiLoginUrl", "Reconnect" }),
            ("Accounts", new[] { "BotCount", "Prefix", "Password", "AccountWidth" }),
            ("Load", new[] { "LoginDelayMs", "BurstSize", "BurstPauseMs" }),
            ("Behavior", new[] { "EnableRandomWalk", "WalkIntervalMs", "EnableChat", "ChatIntervalMs", "EnableSpell", "SpellIntervalMs", "SpellText", "EnableAttack", "AttackScanIntervalMs", "EnableChaseMode", "FightMode", "SafeFight", "LoginOnly" }),
            ("Advanced", new[] { "DashboardIntervalMs", "EnableLatencyProbe", "LatencyProbeIntervalMs", "LatencyProbeTimeoutMs", "QueueSize", "MaxSendLagMsToDrop" })
        };
        var properties = typeof(BotConfig).GetProperties().Where(p => p.CanRead && p.CanWrite).ToDictionary(p => p.Name);
        var items = new List<TabItem>();
        void AddGroup(string name, IEnumerable<string> names)
        {
            var panel = new StackPanel { Spacing = 10, Margin = new Thickness(4,12,12,12) };
            foreach (var key in names)
            {
                var property = properties[key];
                Control field = property.PropertyType == typeof(bool) ? new CheckBox { Content = key } : new TextBox { PasswordChar = key == "Password" ? '●' : '\0' };
                if (field is not CheckBox) panel.Children.Add(new TextBlock { Text = key });
                panel.Children.Add(field); _fields.Add(property, field);
                if (key is "LoginOnly" or "QueueSize" or "MaxSendLagMsToDrop")
                    panel.Children.Add(new TextBlock { Text = "Stored in config; not currently implemented by the engine.", Opacity = .7, TextWrapping = TextWrapping.Wrap });
            }
            items.Add(new TabItem { Header = name, Content = new ScrollViewer { Content = panel } });
        }
        foreach (var group in groups) AddGroup(group.Name, group.Fields);
        var remaining = properties.Values.Where(p => !_fields.ContainsKey(p)).Select(p => p.Name).ToArray();
        if (remaining.Length > 0) AddGroup("Other", remaining);
        tabs.ItemsSource = items; root.Children.Add(tabs); Content = root;
        Populate(config);
    }

    private void Populate(BotConfig config)
    {
        foreach (var (property, field) in _fields)
        {
            if (field is CheckBox check) check.IsChecked = (bool)property.GetValue(config)!;
            else ((TextBox)field).Text = Convert.ToString(property.GetValue(config), CultureInfo.InvariantCulture);
        }
        _error.Text = "";
    }

    private BotConfig Read()
    {
        var config = new BotConfig();
        foreach (var (property, field) in _fields)
        {
            try
            {
                object? value = field is CheckBox check ? check.IsChecked == true :
                    Convert.ChangeType(((TextBox)field).Text ?? "", property.PropertyType, CultureInfo.InvariantCulture);
                property.SetValue(config, value);
            }
            catch (Exception) { throw new ArgumentException("Invalid value: " + property.Name); }
        }
        Validate(config);
        return config;
    }

    public static void Validate(BotConfig c)
    {
        if (string.IsNullOrWhiteSpace(c.Host) || string.IsNullOrWhiteSpace(c.Prefix)) throw new ArgumentException("Host and Prefix are required.");
        if (c.Port is < 1 or > 65535 || c.BotCount < 1 || c.BurstSize < 1 || c.AccountWidth is < 1 or > 99)
            throw new ArgumentException("Invalid Port, BotCount, BurstSize or AccountWidth (1–99).");
        if (c.UseApiLogin && (!Uri.TryCreate(c.ApiLoginUrl, UriKind.Absolute, out var uri) || (uri.Scheme != "http" && uri.Scheme != "https")))
            throw new ArgumentException("ApiLoginUrl must be HTTP or HTTPS.");
        foreach (var p in typeof(BotConfig).GetProperties().Where(p => p.PropertyType == typeof(double)))
        {
            var n = (double)p.GetValue(c)!;
            var min = p.Name is "LoginDelayMs" or "BurstPauseMs" ? 0 : 1;
            if (!double.IsFinite(n) || n < min || n > int.MaxValue) throw new ArgumentException("Invalid interval: " + p.Name);
        }
        if (c.FightMode is < 1 or > 3 || c.QueueSize < 1 || c.MaxSendLagMsToDrop < 0)
            throw new ArgumentException("Invalid FightMode, QueueSize or MaxSendLagMsToDrop.");
    }
}
