using System.Text.Json.Nodes;
using OpenPEData.Projects.Tia.Rendering.Layout;
using OpenPEData.Graphics;

namespace OpenPEData.Projects.Tia.Rendering.Elements;

/// <summary>A screen item of a <see cref="ScreenElement"/>: its type, its effective properties and what it draws.</summary>
public sealed class ItemElement
{
    internal ItemElement(string name, string type, JsonObject properties) => (Name, Type, Properties) = (name, type, properties);

    /// <summary>Name of the item in its screen or faceplate type.</summary>
    public string Name { get; }

    /// <summary>Type of the item as in the project (for example HmiButton, HmiIOField; for classic screens Button,
    /// IOField).</summary>
    public string Type { get; }

    /// <summary>The properties the item is drawn with: the defaults of its type, the values of the style and the
    /// stored values.</summary>
    public JsonObject Properties { get; }

    /// <summary>The group or faceplate container the item belongs to; null for an item of the screen itself.</summary>
    public ItemElement? Parent { get; internal set; }

    /// <summary>The members of a group, or the items of the faceplate type or of the screen a container shows.</summary>
    public IReadOnlyList<ItemElement> Children => ChildList;

    internal List<ItemElement> ChildList { get; } = [];

    /// <summary>What the item draws, as part of <see cref="ScreenElement.Drawing"/> (the items a container shows
    /// included); null for an item that draws nothing.</summary>
    public SceneGroup? Visual => Element?.Composed;

    internal FrameworkElement? Element { get; set; }

    /// <summary>Name of the group the item is a member of, until the tree is linked.</summary>
    internal string? GroupName { get; init; }
}

/// <summary>A screen or the content of a faceplate type as a tree of items with its drawing.</summary>
public sealed class ScreenElement
{
    internal ScreenElement(string name, SceneDrawing drawing, IReadOnlyList<ItemElement> items, IReadOnlyList<string> notRendered) =>
        (Name, Drawing, Items, NotRendered) = (name, drawing, items, notRendered);

    /// <summary>Name of the screen or of the faceplate type.</summary>
    public string Name { get; }

    /// <summary>Width in screen pixels.</summary>
    public double Width => Drawing.Width;

    /// <summary>Height in screen pixels.</summary>
    public double Height => Drawing.Height;

    /// <summary>The items of the screen in drawing order (the last on top); members of groups and the content of
    /// containers are <see cref="ItemElement.Children"/> of their item.</summary>
    public IReadOnlyList<ItemElement> Items { get; }

    /// <summary>The picture of the screen.</summary>
    public SceneDrawing Drawing { get; }

    /// <summary>Items that are drawn as a placeholder (a frame with the item name).</summary>
    public IReadOnlyList<string> NotRendered { get; }

    /// <summary>All items of the tree, parents before their children.</summary>
    public IEnumerable<ItemElement> Descendants()
    {
        static IEnumerable<ItemElement> Walk(IEnumerable<ItemElement> items) => items.SelectMany(i => Walk(i.ChildList).Prepend(i));
        return Walk(Items);
    }
}

/// <summary>Collects the items while a screen is drawn.</summary>
internal sealed class ElementCollector
{
    private readonly List<ItemElement> _roots = [];
    private readonly Stack<ItemElement> _open = new();

    /// <summary>Starts an item; items started before <see cref="Close"/> become its children.</summary>
    public ItemElement Open(JsonNode item, JsonObject properties)
    {
        var e = new ItemElement(JsonValues.Str(item["name"]) ?? "", JsonValues.Str(item["type"]) ?? "", properties)
            { GroupName = JsonValues.Str(item["parent"]) };
        if (_open.TryPeek(out var parent))
        {
            e.Parent = parent;
            parent.ChildList.Add(e);
        }
        else _roots.Add(e);
        _open.Push(e);
        return e;
    }

    public void Close(FrameworkElement? element)
    {
        var e = _open.Pop();
        e.Element = element;
        if (element != null) element.ItemName ??= e.Name;
    }

    /// <summary>The collected items; members of groups (named by their parent) move below their group.</summary>
    public IReadOnlyList<ItemElement> Finish()
    {
        static void Link(List<ItemElement> list, ItemElement? owner)
        {
            var byName = list.GroupBy(i => i.Name).ToDictionary(g => g.Key, g => g.First());
            foreach (var member in list.Where(i => i.GroupName != null).ToList())
            {
                if (!byName.TryGetValue(member.GroupName!, out var group) || group == member) continue;
                // a group that is a member of its own member stays where it is
                var up = group.Parent;
                for (var depth = 0; up != null && up != member && depth < 32; depth++) up = up.Parent;
                if (up == member) continue;
                list.Remove(member);
                member.Parent = group;
                group.ChildList.Add(member);
            }
            foreach (var i in list) Link(i.ChildList, i);
        }
        Link(_roots, null);
        return _roots;
    }
}
