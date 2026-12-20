using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json.Nodes;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace OpenPEData.Rendering;

/// <summary>Image format of <see cref="ProjectRenderer"/>.</summary>
public enum ImageFormat
{
    /// <summary>PNG image.</summary>
    Png,

    /// <summary>SVG document of the size of the screen that holds the drawing as an embedded PNG image.</summary>
    Svg,
}

/// <summary>Options of <see cref="ProjectRenderer.RenderScreen"/> and <see cref="ProjectRenderer.RenderFaceplate"/>.</summary>
public sealed record ImageOptions
{
    /// <summary>Image format; default PNG.</summary>
    public ImageFormat Format { get; init; } = ImageFormat.Png;

    /// <summary>Pixels per screen pixel, 0.1 to 8; default 1 (one screen pixel is one image pixel).</summary>
    public double Scale { get; init; } = 1;

    /// <summary>Language of the texts (for example en-US); null: the first language that has a text.</summary>
    public string? Language { get; init; }

    /// <summary>Leave out items with Visible false as the runtime does; default false: drawn as in the TIA screen
    /// editor.</summary>
    public bool RuntimeVisibility { get; init; }

    /// <summary>Draw a screen that a script or a screen window loads into a screen window inside the screen that holds
    /// the window; default false: the screen alone.</summary>
    public bool InScreenWindow { get; init; }
}

/// <summary>An image drawn by <see cref="ProjectRenderer"/>.</summary>
/// <param name="Data">The PNG or SVG file content.</param>
/// <param name="Format">The image format.</param>
/// <param name="Width">Width of the image in pixels.</param>
/// <param name="Height">Height of the image in pixels.</param>
/// <param name="NotRendered">Items that are drawn as a placeholder (a frame with the item name), with the reason.</param>
public sealed record RenderedImage(byte[] Data, ImageFormat Format, int Width, int Height, IReadOnlyList<string> NotRendered)
{
    /// <summary>Writes <see cref="Data"/> to a file (folders are created).</summary>
    public void Save(string file)
    {
        if (Path.GetDirectoryName(Path.GetFullPath(file)) is { Length: > 0 } dir)
            Directory.CreateDirectory(dir);
        File.WriteAllBytes(file, Data);
    }
}

/// <summary>A screen that <see cref="ProjectRenderer"/> can draw.</summary>
/// <param name="Hmi">Name of the HMI software (as in the JSON result, for example HMI_1).</param>
/// <param name="Screen">Name of the screen.</param>
/// <param name="Group">Screen group path, empty for a screen outside a group.</param>
public sealed record ScreenRef(string Hmi, string Screen, string Group);

/// <summary>A faceplate type version that <see cref="ProjectRenderer"/> can draw.</summary>
/// <param name="Type">Name of the faceplate type.</param>
/// <param name="Version">Version, for example 0.0.1.</param>
/// <param name="IsDefault">The default version of the type.</param>
public sealed record FaceplateRef(string Type, string Version, bool IsDefault);

/// <summary>Draws the screens (WinCC Unified and WinCC Classic) and the faceplate types of a project read with
/// <see cref="TiaProject"/>, as the OpenPEData viewer shows them in its preview. Windows only: the drawing uses WPF on a
/// thread of its own. Calls of all instances run one after the other.</summary>
public sealed class ProjectRenderer
{
    static readonly object Gate = new();
    readonly JsonObject root;

    /// <summary>Reads the structure of the project (<see cref="TiaProject.GetStructure"/>) once for all later calls.</summary>
    public ProjectRenderer(TiaProject project, CancellationToken cancellationToken = default)
        : this(project.GetStructure(false, cancellationToken))
    {
    }

    /// <summary>Uses a structure that <see cref="TiaProject.GetStructure"/> returned.</summary>
    public ProjectRenderer(JsonObject structure) => root = structure ?? throw new ArgumentNullException(nameof(structure));

    IEnumerable<JsonObject> Hmis() =>
        JsonValues.Arr(root["project"]?["devices"]).SelectMany(d => JsonValues.Arr(d["hmi"])).OfType<JsonObject>();

    /// <summary>The screens of all HMI software of the project.</summary>
    public IReadOnlyList<ScreenRef> Screens() =>
        Hmis().SelectMany(h => JsonValues.Arr(h["screens"]).Select(s => new ScreenRef(JsonValues.Str(h["name"]) ?? "",
            JsonValues.Str(s["name"]) ?? "", JsonValues.Str(s["group"]) ?? ""))).ToList();

    /// <summary>The faceplate type versions of the project library that have content.</summary>
    public IReadOnlyList<FaceplateRef> Faceplates() =>
        JsonValues.Arr(root["faceplates"]).Where(t => JsonValues.Str(t["name"]) != null)
            .SelectMany(t => JsonValues.Arr(t["versions"]).Where(HasContent).Select(v => new FaceplateRef(JsonValues.Str(t["name"])!,
                JsonValues.Str(v["version"]) ?? "", v["isDefault"] is JsonValue d && d.TryGetValue<bool>(out var b) && b))).ToList();

    static bool HasContent(JsonNode v) => v["content"] is JsonObject c && c.Count > 0;

    /// <summary>Draws a screen. <paramref name="hmi"/> is the name of the HMI software; null if the project has only one
    /// screen of this name.</summary>
    /// <exception cref="KeyNotFoundException">No such screen, or the name is ambiguous without <paramref name="hmi"/>.</exception>
    public RenderedImage RenderScreen(string? hmi, string screen, ImageOptions? options = null)
    {
        var found = Hmis().Where(h => hmi == null || JsonValues.Str(h["name"]) == hmi)
            .SelectMany(h => JsonValues.Arr(h["screens"]).OfType<JsonObject>().Where(s => JsonValues.Str(s["name"]) == screen).Select(s => (h, s)))
            .ToList();
        if (found.Count != 1)
            throw new KeyNotFoundException(found.Count == 0 ? $"screen {hmi}/{screen} not found" : $"screen {screen} exists in more than one HMI");
        var (h, s) = found[0];
        return Draw(options, () =>
        {
            ScreenRenderer.UseHmi(h);
            return options?.InScreenWindow == true
                ? ScreenRenderer.RenderInWindows(s, JsonValues.Arr(s["items"]))
                : ScreenRenderer.Render(s, JsonValues.Arr(s["items"]));
        });
    }

    /// <summary>Draws the content of a faceplate type version; <paramref name="version"/> null: the default version, or
    /// the highest version with content.</summary>
    /// <exception cref="KeyNotFoundException">No such type or version with content.</exception>
    public RenderedImage RenderFaceplate(string type, string? version = null, ImageOptions? options = null)
    {
        var t = JsonValues.Arr(root["faceplates"]).FirstOrDefault(x => JsonValues.Str(x["name"]) == type)
            ?? throw new KeyNotFoundException($"faceplate type {type} not found");
        var versions = JsonValues.Arr(t["versions"]).Where(HasContent).ToList();
        var v = version != null
            ? versions.FirstOrDefault(x => JsonValues.Str(x["version"]) == version)
            : versions.FirstOrDefault(x => x["isDefault"] is JsonValue d && d.TryGetValue<bool>(out var b) && b)
              ?? versions.OrderBy(x => Version.TryParse(JsonValues.Str(x["version"]), out var pv) ? pv : new Version()).LastOrDefault();
        if (v?["content"] is not JsonObject content)
            throw new KeyNotFoundException($"faceplate type {type} has no version {version ?? ""} with content");
        return Draw(options, () => ScreenRenderer.Render(content, JsonValues.Arr(content["items"])));
    }

    RenderedImage Draw(ImageOptions? options, Func<FrameworkElement> draw)
    {
        options ??= new ImageOptions();
        if (!(options.Scale is >= 0.1 and <= 8))
            throw new ArgumentOutOfRangeException(nameof(options), "Scale must be between 0.1 and 8");
        RenderedImage? result = null;
        Exception? error = null;
        lock (Gate)
        {
            var thread = new Thread(() =>
            {
                try
                {
                    result = DrawOnThread(options, draw);
                }
                catch (Exception e)
                {
                    error = e;
                }
            });
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            thread.Join();
        }
        if (error != null)
            throw new InvalidOperationException("The screen could not be drawn: " + error.Message, error);
        return result!;
    }

    RenderedImage DrawOnThread(ImageOptions options, Func<FrameworkElement> draw)
    {
        // the renderer keeps the project data in static fields: set them for this project on every call
        ScreenRenderer.SetGraphics(root["project"]?["graphics"], root["library"]);
        ScreenRenderer.SetLibraryTextLists(root["library"]);
        ScreenRenderer.SetLibraryScripts(root["library"]);
        ScreenRenderer.SetFaceplates(root["faceplates"]);
        foreach (var h in Hmis())
        {
            foreach (var s in JsonValues.Arr(h["screens"]))
                ScreenRenderer.SetStyle(s, h["style"] as JsonObject);
            ScreenRenderer.SetScreenWindows(h);
        }
        ScreenRenderer.Language = options.Language;
        ScreenRenderer.RuntimeVisibility = options.RuntimeVisibility;
        ScreenRenderer.InScreenWindows = options.InScreenWindow;
        var notRendered = new List<string>();
        ScreenRenderer.NotRendered = notRendered;
        try
        {
            var el = draw();
            el.Measure(new Size(el.Width, el.Height));
            el.Arrange(new Rect(0, 0, el.Width, el.Height));
            el.UpdateLayout();
            var w = (int)Math.Ceiling(el.Width * options.Scale);
            var h = (int)Math.Ceiling(el.Height * options.Scale);
            var bmp = new RenderTargetBitmap(w, h, 96 * options.Scale, 96 * options.Scale, PixelFormats.Pbgra32);
            bmp.Render(el);
            bmp.Freeze();
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(bmp));
            using var ms = new MemoryStream();
            enc.Save(ms);
            var png = ms.ToArray();
            var data = options.Format == ImageFormat.Png ? png : Svg(png, el.Width, el.Height, w, h);
            return new RenderedImage(data, options.Format, w, h, notRendered.Distinct().ToList());
        }
        finally
        {
            ScreenRenderer.NotRendered = null;
        }
    }

    static byte[] Svg(byte[] png, double width, double height, int w, int h)
    {
        string N(double x) => x.ToString("0.###", CultureInfo.InvariantCulture);
        var svg = $"<svg xmlns=\"http://www.w3.org/2000/svg\" xmlns:xlink=\"http://www.w3.org/1999/xlink\" width=\"{w}\" height=\"{h}\" viewBox=\"0 0 {N(width)} {N(height)}\">"
            + $"<image width=\"{N(width)}\" height=\"{N(height)}\" xlink:href=\"data:image/png;base64,{Convert.ToBase64String(png)}\"/></svg>\n";
        return new UTF8Encoding(false).GetBytes(svg);
    }
}
