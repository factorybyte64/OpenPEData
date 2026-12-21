using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace OpenPEData.Viewer;

/// <summary>A question with English buttons (the system message box labels its buttons in the language of Windows).
/// "Cancel" is the default button.</summary>
public static class ConfirmDialog
{
    public static bool Ask(Window owner, string title, string text, string confirm)
    {
        var w = OnlineDialogs.Window(owner, title, 520);
        var result = false;
        var panel = new DockPanel { Margin = new Thickness(18, 16, 18, 14) };
        var ok = new Button { Content = confirm, MinWidth = 90, Padding = new Thickness(12, 4, 12, 4), Margin = new Thickness(0, 0, 8, 0) };
        var cancel = new Button { Content = "Cancel", MinWidth = 90, Padding = new Thickness(12, 4, 12, 4), IsDefault = true, IsCancel = true };
        ok.Click += (_, _) =>
        {
            result = true;
            w.Close();
        };
        var buttons = OnlineDialogs.Buttons(ok, cancel);
        DockPanel.SetDock(buttons, Dock.Bottom);
        panel.Children.Add(buttons);
        var icon = new TextBlock
        {
            Text = "", FontFamily = new FontFamily("Segoe Fluent Icons, Segoe MDL2 Assets"), FontSize = 26,
            Foreground = new SolidColorBrush(Color.FromRgb(0xC9, 0x82, 0x04)), Margin = new Thickness(0, 0, 14, 0), VerticalAlignment = VerticalAlignment.Top,
        };
        DockPanel.SetDock(icon, Dock.Left);
        panel.Children.Add(icon);
        panel.Children.Add(new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap });
        w.Content = panel;
        w.ShowDialog();
        return result;
    }
}

/// <summary>"Connect to CPU": address, protocol, rack and slot, optional password. The password is used for this
/// connection and not saved.</summary>
public sealed class ConnectDialog : Window
{
    private readonly TextBox _host = new() { Padding = new Thickness(4, 3, 4, 3) };
    private readonly ComboBox _protocol = new() { Padding = new Thickness(6, 3, 4, 3) };
    private readonly TextBox _rack = new() { Padding = new Thickness(4, 3, 4, 3), Width = 48 };
    private readonly TextBox _slot = new() { Padding = new Thickness(4, 3, 4, 3), Width = 48 };
    private readonly PasswordBox _password = new() { Padding = new Thickness(4, 3, 4, 3) };

    /// <summary>The protocols of the list, in its order.</summary>
    internal static readonly (string Key, string Text)[] Protocols =
    [
        ("auto", "Automatic (from the identification of the CPU)"),
        ("s7commplus", "S7-1200 / S7-1500 (S7CommPlus)"),
        ("s7comm", "S7-300 / S7-400, ET 200 CPU (S7comm)"),
    ];

    public string Host => _host.Text.Trim();

    public string Password => _password.Password;

    /// <summary>auto, s7commplus or s7comm.</summary>
    public string Protocol => Protocols[Math.Max(0, _protocol.SelectedIndex)].Key;

    /// <summary>Rack of an S7comm CPU (default 0).</summary>
    public int Rack => int.TryParse(_rack.Text.Trim(), out var r) && r is >= 0 and < 8 ? r : 0;

    /// <summary>Slot of an S7comm CPU; null tries slot 2, then 3.</summary>
    public int? Slot => int.TryParse(_slot.Text.Trim(), out var s) && s is >= 0 and < 32 ? s : null;

    public ConnectDialog(string? lastHost, string? lastProtocol = null)
    {
        Title = "Connect to CPU";
        Width = 460;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = Brushes.White;
        FontFamily = new FontFamily("Segoe UI");
        FontSize = 13;
        _host.Text = lastHost ?? "";
        foreach (var (_, text) in Protocols) _protocol.Items.Add(text);
        _protocol.SelectedIndex = Math.Max(0, Array.FindIndex(Protocols, p => p.Key == lastProtocol));

        var grid = new Grid { Margin = new Thickness(18, 16, 18, 14) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(96) });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        for (var i = 0; i < 6; i++) grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        void Row(int row, string label, FrameworkElement box)
        {
            var text = new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 0, 8) };
            Grid.SetRow(text, row);
            box.Margin = new Thickness(0, 0, 0, 8);
            Grid.SetRow(box, row);
            Grid.SetColumn(box, 1);
            grid.Children.Add(text);
            grid.Children.Add(box);
        }
        var muted = (Brush)Application.Current.FindResource("Muted");
        var rackSlot = new StackPanel { Orientation = Orientation.Horizontal };
        rackSlot.Children.Add(_rack);
        rackSlot.Children.Add(new TextBlock { Text = "/", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(6, 0, 6, 0) });
        rackSlot.Children.Add(_slot);
        rackSlot.Children.Add(new TextBlock
        {
            Text = "S7comm; empty: slot 2 or 3", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(10, 0, 0, 0),
            FontSize = 12, Foreground = muted,
        });
        Row(0, "Address", _host);
        Row(1, "CPU", _protocol);
        Row(2, "Rack / slot", rackSlot);
        Row(3, "Password", _password);
        void Enable() => rackSlot.IsEnabled = Protocol != "s7commplus";
        _protocol.SelectionChanged += (_, _) => Enable();
        Enable();
        var hint = new TextBlock
        {
            Text = "IP address or host name of the CPU (with :port if it is not 102). The password is only needed if the CPU asks for one; " +
                   "it is not saved. The viewer only reads from the CPU.",
            TextWrapping = TextWrapping.Wrap, FontSize = 12, Foreground = muted,
        };
        Grid.SetRow(hint, 4);
        Grid.SetColumnSpan(hint, 2);
        grid.Children.Add(hint);
        var ok = new Button { Content = "Connect", MinWidth = 90, Padding = new Thickness(12, 4, 12, 4), Margin = new Thickness(0, 0, 8, 0), IsDefault = true };
        var cancel = new Button { Content = "Cancel", MinWidth = 90, Padding = new Thickness(12, 4, 12, 4), IsCancel = true };
        ok.Click += (_, _) =>
        {
            if (Host.Length == 0)
            {
                _host.Focus();
                return;
            }
            DialogResult = true;
        };
        var buttons = OnlineDialogs.Buttons(ok, cancel);
        Grid.SetRow(buttons, 5);
        Grid.SetColumnSpan(buttons, 2);
        grid.Children.Add(buttons);
        Content = grid;
        Loaded += (_, _) =>
        {
            _host.Focus();
            _host.SelectAll();
        };
    }
}

static class OnlineDialogs
{
    public static Window Window(Window owner, string title, double width) => new()
    {
        Title = title, Owner = owner, WindowStartupLocation = WindowStartupLocation.CenterOwner, SizeToContent = SizeToContent.Height,
        Width = width, ResizeMode = ResizeMode.NoResize, ShowInTaskbar = false, Background = Brushes.White,
        FontFamily = new FontFamily("Segoe UI"), FontSize = 13,
    };

    public static StackPanel Buttons(params Button[] buttons)
    {
        var panel = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 16, 0, 0) };
        foreach (var b in buttons) panel.Children.Add(b);
        return panel;
    }
}
