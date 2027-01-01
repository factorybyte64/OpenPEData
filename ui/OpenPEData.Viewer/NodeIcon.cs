using System.Globalization;
using System.Windows;
using System.Windows.Media;

namespace OpenPEData.Viewer;

/// <summary>The icon of a tree node: a coloured tile with the block type for OB, FB, FC, DB and data types, a symbol for
/// everything else.</summary>
public sealed class NodeIcon : FrameworkElement
{
    public static readonly DependencyProperty NodeProperty = DependencyProperty.Register(nameof(Node), typeof(TreeNode), typeof(NodeIcon),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));
    /// <summary>A symbol in place of that of the node.</summary>
    public static readonly DependencyProperty GlyphProperty = DependencyProperty.Register(nameof(Glyph), typeof(string), typeof(NodeIcon),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.AffectsRender));

    public TreeNode? Node { get => (TreeNode?)GetValue(NodeProperty); set => SetValue(NodeProperty, value); }
    public string? Glyph { get => (string?)GetValue(GlyphProperty); set => SetValue(GlyphProperty, value); }

    private static readonly Typeface Letters = new(new FontFamily("Segoe UI"), FontStyles.Normal, FontWeights.Bold, FontStretches.Condensed);
    private static readonly Typeface Symbols = new("Segoe Fluent Icons, Segoe MDL2 Assets");

    public NodeIcon()
    {
        Width = 19;
        Height = 15;
        VerticalAlignment = VerticalAlignment.Center;
    }

    private static Brush Tile(string type) => LadDiagram.Fill(type switch
    {
        "OB" => "#7A55A8", "FB" or "SFB" => "#2F6DB5", "FC" or "SFC" => "#2B8A6B", "DB" => "#B5761B", _ => "#64717F",
    });

    protected override void OnRender(DrawingContext dc)
    {
        if (Node is not { } node) return;
        var scale = VisualTreeHelper.GetDpi(this).PixelsPerDip;
        FormattedText Text(string text, Typeface face, double size, Brush brush) => new(text, CultureInfo.InvariantCulture, FlowDirection.LeftToRight, face, size, brush, scale);
        var tile = Glyph is null ? node.Tile : null;
        var shown = tile is null ? Text(Glyph ?? node.Glyph, Symbols, 13, (Brush)Application.Current.FindResource("Accent"))
            : Text(tile, Letters, tile.Length > 2 ? 7.5 : 9.5, Brushes.White);
        if (tile is not null) dc.DrawRoundedRectangle(Tile(tile), null, new Rect(0, 0, 18, 15), 2.5, 2.5);
        dc.DrawText(shown, new Point(((tile is null ? 14 : 18) - shown.Width) / 2, (15 - shown.Height) / 2));
    }
}
