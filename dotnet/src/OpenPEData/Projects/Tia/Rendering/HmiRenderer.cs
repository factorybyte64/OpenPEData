using System.Text;
using System.Text.Json.Nodes;
using OpenPEData.Projects.Tia.Rendering.Elements;
using OpenPEData.Projects.Tia.Rendering.Layout;
using OpenPEData.Graphics;

namespace OpenPEData.Projects.Tia.Rendering;

/// <summary>Options of <see cref="HmiRenderer"/>.</summary>
public sealed record ImageOptions
{
    /// <summary>Pixels per screen pixel of the SVG document, 0.1 to 8; default 1 (one screen pixel is one pixel).</summary>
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

/// <summary>An image drawn by <see cref="HmiRenderer"/>.</summary>
/// <param name="Svg">The image as an SVG document.</param>
/// <param name="Width">Width of the image in pixels.</param>
/// <param name="Height">Height of the image in pixels.</param>
/// <param name="NotRendered">Items that are drawn as a placeholder (a frame with the item name).</param>
public sealed record RenderedImage(string Svg, int Width, int Height, IReadOnlyList<string> NotRendered)
{
    /// <summary>Writes the SVG document to a file (UTF-8; folders are created).</summary>
    public void Save(string file)
    {
        if (Path.GetDirectoryName(Path.GetFullPath(file)) is { Length: > 0 } dir)
            Directory.CreateDirectory(dir);
        File.WriteAllText(file, Svg, new UTF8Encoding(false));
    }
}

/// <summary>A screen that <see cref="HmiRenderer"/> can draw.</summary>
/// <param name="Hmi">Name of the HMI software (as in the JSON result, for example HMI_1).</param>
/// <param name="Screen">Name of the screen.</param>
/// <param name="Group">Screen group path, empty for a screen outside a group.</param>
public sealed record ScreenRef(string Hmi, string Screen, string Group);

/// <summary>A faceplate type version that <see cref="HmiRenderer"/> can draw.</summary>
/// <param name="Type">Name of the faceplate type.</param>
/// <param name="Version">Version, for example 0.0.1.</param>
/// <param name="IsDefault">The default version of the type.</param>
public sealed record FaceplateRef(string Type, string Version, bool IsDefault);

/// <summary>Draws the screens (WinCC Unified and WinCC Classic) and the faceplate types of a project read with
/// <see cref="TiaProject"/> as static images, on every platform. <see cref="LoadScreen"/> gives a screen as a tree of
/// its items with its drawing, <see cref="RenderScreen"/> the drawing as SVG. Text is measured with the fonts
/// installed on the system. Calls of all instances run one after the other.</summary>
public sealed class HmiRenderer
{
    static readonly object Gate = new();
    readonly JsonObject root;

    /// <summary>Reads the structure of the project (<see cref="TiaProject.GetStructure"/>) once for all later calls.</summary>
    public HmiRenderer(TiaProject project, CancellationToken cancellationToken = default)
        : this(project.GetStructure(false, cancellationToken))
    {
    }

    /// <summary>Uses a structure that <see cref="TiaProject.GetStructure"/> returned.</summary>
    public HmiRenderer(JsonObject structure) => root = structure ?? throw new ArgumentNullException(nameof(structure));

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

    (JsonObject Hmi, JsonObject Screen) FindScreen(string? hmi, string screen)
    {
        var found = Hmis().Where(h => hmi == null || JsonValues.Str(h["name"]) == hmi)
            .SelectMany(h => JsonValues.Arr(h["screens"]).OfType<JsonObject>().Where(s => JsonValues.Str(s["name"]) == screen).Select(s => (h, s)))
            .ToList();
        if (found.Count != 1)
            throw new KeyNotFoundException(found.Count == 0 ? $"screen {hmi}/{screen} not found" : $"screen {screen} exists in more than one HMI");
        return found[0];
    }

    JsonObject FindFaceplate(string type, string? version)
    {
        var t = JsonValues.Arr(root["faceplates"]).FirstOrDefault(x => JsonValues.Str(x["name"]) == type)
            ?? throw new KeyNotFoundException($"faceplate type {type} not found");
        var versions = JsonValues.Arr(t["versions"]).Where(HasContent).ToList();
        var v = version != null
            ? versions.FirstOrDefault(x => JsonValues.Str(x["version"]) == version)
            : versions.FirstOrDefault(x => x["isDefault"] is JsonValue d && d.TryGetValue<bool>(out var b) && b)
              ?? versions.OrderBy(x => Version.TryParse(JsonValues.Str(x["version"]), out var pv) ? pv : new Version()).LastOrDefault();
        return v?["content"] as JsonObject ?? throw new KeyNotFoundException($"faceplate type {type} has no version {version ?? ""} with content");
    }

    /// <summary>A screen as a tree of its items with its drawing. <paramref name="hmi"/> is the name of the HMI
    /// software; null if the project has only one screen of this name.</summary>
    /// <exception cref="KeyNotFoundException">No such screen, or the name is ambiguous without <paramref name="hmi"/>.</exception>
    public ScreenElement LoadScreen(string? hmi, string screen, ImageOptions? options = null)
    {
        var (h, s) = FindScreen(hmi, screen);
        return Draw(screen, options, () =>
        {
            ScreenRenderer.UseHmi(h);
            return options?.InScreenWindow == true
                ? ScreenRenderer.RenderInWindows(s, JsonValues.Arr(s["items"]))
                : ScreenRenderer.Render(s, JsonValues.Arr(s["items"]));
        });
    }

    /// <summary>The content of a faceplate type version as a tree of its items with its drawing;
    /// <paramref name="version"/> null: the default version, or the highest version with content.</summary>
    /// <exception cref="KeyNotFoundException">No such type or version with content.</exception>
    public ScreenElement LoadFaceplate(string type, string? version = null, ImageOptions? options = null)
    {
        var content = FindFaceplate(type, version);
        return Draw(type, options, () => ScreenRenderer.Render(content, JsonValues.Arr(content["items"])));
    }

    /// <summary>Draws a screen as SVG. <paramref name="hmi"/> is the name of the HMI software; null if the project has
    /// only one screen of this name.</summary>
    /// <exception cref="KeyNotFoundException">No such screen, or the name is ambiguous without <paramref name="hmi"/>.</exception>
    public RenderedImage RenderScreen(string? hmi, string screen, ImageOptions? options = null) =>
        Image(LoadScreen(hmi, screen, options), options);

    /// <summary>Draws the content of a faceplate type version as SVG; <paramref name="version"/> null: the default
    /// version, or the highest version with content.</summary>
    /// <exception cref="KeyNotFoundException">No such type or version with content.</exception>
    public RenderedImage RenderFaceplate(string type, string? version = null, ImageOptions? options = null) =>
        Image(LoadFaceplate(type, version, options), options);

    static RenderedImage Image(ScreenElement screen, ImageOptions? options)
    {
        var scale = options?.Scale ?? 1;
        return new RenderedImage(screen.Drawing.ToSvg(scale), (int)Math.Ceiling(screen.Width * scale), (int)Math.Ceiling(screen.Height * scale), screen.NotRendered);
    }

    ScreenElement Draw(string name, ImageOptions? options, Func<FrameworkElement> draw)
    {
        options ??= new ImageOptions();
        if (!(options.Scale is >= 0.1 and <= 8))
            throw new ArgumentOutOfRangeException(nameof(options), "Scale must be between 0.1 and 8");
        lock (Gate)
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
            var collector = new ElementCollector();
            ScreenRenderer.NotRendered = notRendered;
            ScreenRenderer.Collector = collector;
            try
            {
                var drawing = draw().ToDrawing();
                return new ScreenElement(name, drawing, collector.Finish(), notRendered.Distinct().ToList());
            }
            catch (Exception e)
            {
                throw new InvalidOperationException("The screen could not be drawn: " + e.Message, e);
            }
            finally
            {
                ScreenRenderer.NotRendered = null;
                ScreenRenderer.Collector = null;
            }
        }
    }
}
