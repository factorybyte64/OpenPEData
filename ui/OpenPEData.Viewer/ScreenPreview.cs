using System.IO;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using OpenPEData.Projects.Tia.Rendering;

namespace OpenPEData.Viewer;

/// <summary>Preview tab of a screen or faceplate type: the drawing of <see cref="ScreenRenderer"/> with the switches of
/// the viewer and the PNG export.</summary>
public static class ScreenPreview
{
    /// <summary>Called when a switch or the language of a preview changes (the main window draws the screen again).</summary>
    public static Action? ViewChanged { get; set; }

    /// <summary>The runtime languages of the HMI devices of the project.</summary>
    public static IReadOnlyList<string> Languages { get; set; } = [];

    /// <summary>Sets <see cref="ScreenRenderer.InScreenWindows"/> and keeps the choice in the viewer settings.</summary>
    public static void SetInScreenWindows(bool on)
    {
        ScreenRenderer.InScreenWindows = on;
        if (ViewerSettings.Current.ScreensInWindows == on) return;
        var s = ViewerSettings.Current.Clone();
        s.ScreensInWindows = on;
        s.Save();
    }

    /// <summary>The screen (inside its screen window when that is switched on) as a drawing.</summary>
    public static OpenPEData.Graphics.SceneDrawing Draw(JsonObject screen, IEnumerable<JsonNode> items) =>
        ScreenRenderer.RenderInWindows(screen, items).ToDrawing();

    /// <summary>The screen at 1:1 as a bitmap.</summary>
    public static System.Windows.Media.Imaging.BitmapSource Bitmap(JsonObject screen, IEnumerable<JsonNode> items) =>
        ScenePainter.ToBitmap(Draw(screen, items));

    /// <summary>Preview tab of a graphic (project graphic, library image type or version): the image at its size,
    /// scaled down to the available space; a note when it cannot be drawn (unknown format or unreadable file).</summary>
    public static UIElement GraphicPreview(JsonNode g)
    {
        if (ScreenRenderer.GraphicDrawing(g) is not { } drawing)
            return new TextBlock
            {
                Text = $"Graphic {TreeBuilder.Str(g["extension"]) ?? "without file type"} cannot be drawn.",
                Margin = new Thickness(12),
            };
        return new Border
        {
            BorderBrush = Brushes.Gray,
            BorderThickness = new Thickness(1),
            Child = new Viewbox { Child = ScenePainter.Element(drawing), Stretch = Stretch.Uniform, StretchDirection = StretchDirection.DownOnly },
            Margin = new Thickness(12),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
        };
    }

    /// <summary>Preview tab: the screen in a frame, scaled to the available space, with a button that saves the screen
    /// at 1:1 as PNG (the same image as the command line option --screen-png).</summary>
    public static UIElement Preview(JsonObject screen, IEnumerable<JsonNode> items)
    {
        var list = items.ToList();
        var frame = new Border
        {
            BorderBrush = Brushes.Gray,
            BorderThickness = new Thickness(1),
            Child = ScenePainter.Element(Draw(screen, list)),
            Margin = new Thickness(12),
        };
        // display mode of this view: like the TIA screen editor (hidden objects drawn) or like the runtime
        var runtime = new CheckBox
        {
            Content = "Like runtime (respect Visible)",
            IsChecked = ScreenRenderer.RuntimeVisibility,
            VerticalAlignment = VerticalAlignment.Center,
            Margin = new Thickness(0, 0, 16, 0),
            ToolTip = "Off: like the TIA screen editor, objects with Visible=false are drawn. On: like the runtime, they are missing.",
        };
        runtime.Click += (_, _) =>
        {
            ScreenRenderer.RuntimeVisibility = runtime.IsChecked == true;
            ViewChanged?.Invoke();
        };
        var export = new Button
        {
            Content = "Export PNG…",
            ToolTip = "Save the screen at its original size (1 screen pixel = 1 image pixel) as PNG",
            Padding = new Thickness(10, 0, 10, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        export.Click += (_, _) => ExportPng(screen, list);
        var tools = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(12, 8, 12, 0) };
        tools.Children.Add(runtime);
        // a screen that a script loads into a screen window: drawn inside the screen that holds the window
        if (ScreenRenderer.WindowOf(screen) is { } win)
        {
            var inWindow = new CheckBox
            {
                Content = $"In screen window ({win.Host} / {win.Window})",
                IsChecked = ScreenRenderer.InScreenWindows,
                VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 16, 0),
                ToolTip = "On: the screen is drawn inside the screen window it is loaded into (static Screen of the window or ChangeScreen in a script).",
            };
            inWindow.Click += (_, _) =>
            {
                SetInScreenWindows(inWindow.IsChecked == true);
                ViewChanged?.Invoke();
            };
            tools.Children.Add(inWindow);
        }
        if (Languages.Count > 1)
        {
            var language = new ComboBox
            {
                ItemsSource = Languages, SelectedItem = ScreenRenderer.Language, MinWidth = 80, VerticalAlignment = VerticalAlignment.Center,
                Margin = new Thickness(0, 0, 16, 0), ToolTip = "Runtime language of the texts. A text that is missing in this language is shown as the default text.",
            };
            language.SelectionChanged += (_, _) =>
            {
                if (language.SelectedItem is not string chosen || chosen == ScreenRenderer.Language) return;
                ScreenRenderer.Language = chosen;
                ViewChanged?.Invoke();
            };
            tools.Children.Add(new TextBlock { Text = "Language", VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 6, 0) });
            tools.Children.Add(language);
        }
        tools.Children.Add(export);
        var panel = new DockPanel { LastChildFill = true };
        DockPanel.SetDock(tools, Dock.Top);
        panel.Children.Add(tools);
        panel.Children.Add(new Viewbox { Child = frame, Stretch = Stretch.Uniform, StretchDirection = StretchDirection.Both });
        return panel;
    }

    /// <summary>Asks for a file name and saves the screen at 1:1 as PNG.</summary>
    private static void ExportPng(JsonObject screen, IReadOnlyList<JsonNode> items)
    {
        var name = TreeBuilder.Str(screen["name"]) ?? "screen";
        var dlg = new Microsoft.Win32.SaveFileDialog
        {
            Title = "Export screen as PNG",
            FileName = string.Concat(name.Select(ch => Path.GetInvalidFileNameChars().Contains(ch) ? '_' : ch)) + ".png",
            DefaultExt = ".png",
            Filter = "PNG image (*.png)|*.png",
            AddExtension = true,
        };
        if (dlg.ShowDialog() != true) return;
        try
        {
            ScenePainter.SavePng(Bitmap(screen, items), dlg.FileName);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            if (App.Batch) App.BatchFail($"The PNG could not be saved: {e.Message}");
            else MessageBox.Show($"The PNG could not be saved: {e.Message}", "Export PNG", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }
}
