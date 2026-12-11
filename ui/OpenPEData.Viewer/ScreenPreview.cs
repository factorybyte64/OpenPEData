using System.IO;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using OpenPEData.Rendering;

namespace OpenPEData.Viewer;

/// <summary>Preview tab of a screen or faceplate type: the drawing of <see cref="ScreenRenderer"/> with the switches of
/// the viewer and the PNG export.</summary>
public static class ScreenPreview
{
    /// <summary>Called when the switch "Like runtime" of a preview changes (the main window draws the screen again).</summary>
    public static Action? RuntimeVisibilityChanged { get; set; }

    /// <summary>Sets <see cref="ScreenRenderer.InScreenWindows"/> and keeps the choice in the viewer settings.</summary>
    public static void SetInScreenWindows(bool on)
    {
        ScreenRenderer.InScreenWindows = on;
        if (ViewerSettings.Current.ScreensInWindows == on) return;
        var s = ViewerSettings.Current.Clone();
        s.ScreensInWindows = on;
        s.Save();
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
            Child = ScreenRenderer.RenderInWindows(screen, list),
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
            RuntimeVisibilityChanged?.Invoke();
        };
        var export = new Button
        {
            Content = "Export PNG…",
            ToolTip = "Save the screen at its original size (1 screen pixel = 1 image pixel) as PNG",
            Padding = new Thickness(10, 3, 10, 3),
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
                RuntimeVisibilityChanged?.Invoke();
            };
            tools.Children.Add(inWindow);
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
            ScreenRenderer.SavePng(ScreenRenderer.ToBitmap(ScreenRenderer.RenderInWindows(screen, items)), dlg.FileName);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            if (App.Batch) App.BatchFail($"The PNG could not be saved: {e.Message}");
            else MessageBox.Show($"The PNG could not be saved: {e.Message}", "Export PNG", MessageBoxButton.OK, MessageBoxImage.Warning);
        }
    }
}
