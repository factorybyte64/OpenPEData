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

/// <summary>"Connect to CPU": address and optional password. The password is used for this connection and not saved.</summary>
public sealed class ConnectDialog : Window
{
    private readonly TextBox _host = new() { Padding = new Thickness(4, 3, 4, 3) };
    private readonly PasswordBox _password = new() { Padding = new Thickness(4, 3, 4, 3) };

    public string Host => _host.Text.Trim();

    public string Password => _password.Password;

    public ConnectDialog(string? lastHost)
    {
        Title = "Connect to CPU";
        Width = 420;
        SizeToContent = SizeToContent.Height;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        WindowStartupLocation = WindowStartupLocation.CenterOwner;
        Background = Brushes.White;
        FontFamily = new FontFamily("Segoe UI");
        FontSize = 13;
        _host.Text = lastHost ?? "";

        var grid = new Grid { Margin = new Thickness(18, 16, 18, 14) };
        grid.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(96) });
        grid.ColumnDefinitions.Add(new ColumnDefinition());
        for (var i = 0; i < 4; i++) grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        void Row(int row, string label, Control box)
        {
            var text = new TextBlock { Text = label, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 0, 8) };
            Grid.SetRow(text, row);
            box.Margin = new Thickness(0, 0, 0, 8);
            Grid.SetRow(box, row);
            Grid.SetColumn(box, 1);
            grid.Children.Add(text);
            grid.Children.Add(box);
        }
        Row(0, "Address", _host);
        Row(1, "Password", _password);
        var hint = new TextBlock
        {
            Text = "IP address or host name of an S7-1200 or S7-1500 CPU. The password is only needed if the CPU asks for one; it is not saved. " +
                   "The viewer only reads from the CPU.",
            TextWrapping = TextWrapping.Wrap, FontSize = 12, Foreground = (Brush)Application.Current.FindResource("Muted"),
        };
        Grid.SetRow(hint, 2);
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
        Grid.SetRow(buttons, 3);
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
