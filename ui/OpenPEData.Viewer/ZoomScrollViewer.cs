using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;

namespace OpenPEData.Viewer;

/// <summary>
/// The scroll area of the networks with a zoom like the TIA editor: every content it shows gets the shared scale
/// (the content is replaced with every sample, the zoom stays). Ctrl + mouse wheel zooms.
/// </summary>
public sealed class ZoomScrollViewer : ScrollViewer
{
    public static readonly double[] Steps = [0.5, 0.6, 0.75, 0.9, 1.0, 1.1, 1.25, 1.5, 1.75, 2.0, 2.5, 3.0];

    /// <summary>The zoom shared by all network views of the viewer.</summary>
    public static ScaleTransform Zoom { get; } = new(1, 1);

    /// <summary>Raised when the zoom changes (the zoom boxes follow).</summary>
    public static event Action? ZoomChanged;

    public static double Factor
    {
        get => Zoom.ScaleX;
        set
        {
            double f = Math.Clamp(value, Steps[0], Steps[^1]);
            Zoom.ScaleX = Zoom.ScaleY = f;
            ZoomChanged?.Invoke();
        }
    }

    /// <summary>One step in or out (+1 / -1), 0 resets to 100 %.</summary>
    public static void Step(int dir)
    {
        if (dir == 0) { Factor = 1.0; return; }
        double f = Factor;
        Factor = dir > 0 ? Steps.FirstOrDefault(s => s > f + 0.001, Steps[^1]) : Steps.LastOrDefault(s => s < f - 0.001, Steps[0]);
    }

    /// <summary>A box that shows and sets the zoom (50 % to 300 %).</summary>
    public static ComboBox CreateBox()
    {
        var box = new ComboBox
        {
            Width = 78, IsEditable = true, VerticalContentAlignment = VerticalAlignment.Center, VerticalAlignment = VerticalAlignment.Center,
            ToolTip = "Zoom of the networks (Ctrl + mouse wheel)",
        };
        foreach (double step in Steps) box.Items.Add($"{step * 100:0} %");
        void Show() => box.Text = $"{Factor * 100:0} %";
        void Apply()
        {
            string text = box.Text.Replace("%", "").Trim();
            if (double.TryParse(text, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double percent) && percent > 0)
                Factor = percent / 100;
            else Show();
        }
        Action changed = Show;
        box.Loaded += (_, _) => { ZoomChanged += changed; Show(); };
        box.Unloaded += (_, _) => ZoomChanged -= changed;
        box.SelectionChanged += (_, _) => { if (box.SelectedItem is string s) { box.Text = s; Apply(); } };
        box.LostKeyboardFocus += (_, _) => Apply();
        box.KeyDown += (_, e) => { if (e.Key == Key.Enter) Apply(); };
        Show();
        return box;
    }

    /// <summary>A zoom box for the bar above <paramref name="area"/>, in sight while the area shows networks.</summary>
    internal static ComboBox CreateBox(ContentControl area)
    {
        var box = CreateBox();
        box.Margin = new Thickness(12, 0, 0, 0);
        box.SetBinding(VisibilityProperty, new System.Windows.Data.Binding(nameof(Content)) { Source = area, Converter = new Networks() });
        DockPanel.SetDock(box, Dock.Right);
        return box;
    }

    private sealed class Networks : System.Windows.Data.IValueConverter
    {
        public object Convert(object? value, Type targetType, object? parameter, System.Globalization.CultureInfo culture) => value is ZoomScrollViewer ? Visibility.Visible : Visibility.Collapsed;
        public object ConvertBack(object? value, Type targetType, object? parameter, System.Globalization.CultureInfo culture) => throw new NotSupportedException();
    }

    protected override void OnContentChanged(object oldContent, object newContent)
    {
        base.OnContentChanged(oldContent, newContent);
        if (newContent is FrameworkElement fe) fe.LayoutTransform = Zoom;
    }

    protected override void OnPreviewMouseWheel(MouseWheelEventArgs e)
    {
        if (Keyboard.Modifiers.HasFlag(ModifierKeys.Control))
        {
            Step(e.Delta > 0 ? 1 : -1);
            e.Handled = true;
            return;
        }
        base.OnPreviewMouseWheel(e);
    }
}
