using System.Globalization;
using System.Text.RegularExpressions;

namespace OpenPEData.Online.S7CommPlus.Hardware;

/// <summary>
/// The modules of a shared device that this PLC has no access to. They are not part of the hardware tree; the device keeps their names, types,
/// slots and addresses as text: entries separated by 00, each with the name of its parent, the kind, the attributes and a number (separated
/// by 01); the attributes are separated by 02, their name, type and value by 03.
/// </summary>
internal static class SharedModules
{
    const ulong Property = HardwareObject.Extended | 8;
    const string ModuleKind = "ModuleLean", HeadKind = "ModuleProxy", InterfaceKind = "Submodule", NameId = "ES_Name", SlotId = "AS_SlotNumber", SubSlotId = "AS_SubSlotNumber", TypeId = "72057594037927937";

    public const string AccessId = "SharedDeviceAccessConfigured";

    public static HardwareParameter Access(bool own) => ParameterTexts.Create("Shared device", AccessId, own ? "True" : "False");

    /// <summary>The modules without access by this PLC.</summary>
    public static List<HardwareModule> Read(Dictionary<ulong, string> properties)
    {
        var result = new List<HardwareModule>();
        foreach (var (parent, kind, values) in Entries(properties))
        {
            if (kind is HeadKind or InterfaceKind) continue;
            var (order, firmware) = Type(values.GetValueOrDefault(TypeId) ?? "");
            if (kind == ModuleKind)
            {
                int slot = Number(values, SlotId) ?? 0;
                List<HardwareParameter> parameters = [];
                var numbered = Numbered(values);
                SettingRecords.Potential(numbered, parameters);
                SettingRecords.Comparison(numbered, parameters);
                result.Add(new HardwareModule
                {
                    Name = values.GetValueOrDefault(NameId) ?? "",
                    TypeName = ModuleNames.OfType(order),
                    OrderNumber = order,
                    Firmware = firmware,
                    Slot = slot,
                    Position = slot.ToString(CultureInfo.InvariantCulture),
                    Parameters = [.. parameters, Access(false)],
                });
                continue;
            }
            int at = result.FindLastIndex(m => m.Name == parent);
            if (at < 0) continue;
            var sub = new HardwareModule
            {
                Name = values.GetValueOrDefault(NameId) ?? "",
                Slot = result[at].Slot,
                SubSlot = Number(values, SubSlotId) ?? 0,
                Position = $"{result[at].Slot}.{Number(values, SubSlotId) ?? 0}",
                HardwareId = Number(values, "AS_LADDR"),
                Inputs = Range(values, "I"),
                Outputs = Range(values, "Q"),
            };
            // the first submodule stands for the module, as in the hardware tree
            result[at] = result[at].HardwareId is null
                ? result[at] with { SubSlot = sub.SubSlot, HardwareId = sub.HardwareId, Inputs = sub.Inputs, Outputs = sub.Outputs }
                : result[at] with { Submodules = [.. result[at].Submodules, sub] };
        }
        return result;
    }

    /// <summary>The interface of the head module with its ports, when this PLC has no access to them; null when it has.</summary>
    public static HardwareModule? Interface(Dictionary<ulong, string> properties, int slot)
    {
        HardwareModule? result = null;
        foreach (var (_, kind, values) in Entries(properties))
        {
            if (kind != InterfaceKind || Number(values, SubSlotId) is not { } subSlot) continue;
            List<HardwareParameter> parameters = [];
            if ((subSlot & 0xFF) == 0) SettingRecords.DeviceInterface(Numbered(values), parameters);
            var part = new HardwareModule
            {
                Name = values.GetValueOrDefault(NameId) ?? "",
                Slot = slot,
                SubSlot = subSlot,
                Position = HardwareReader.PositionText(slot, subSlot),
                HardwareId = Number(values, "AS_LADDR"),
                Parameters = [.. parameters, Access(false)],
            };
            if ((subSlot & 0xFF) == 0) result ??= part;
            else if (result is not null) result = result with { Submodules = [.. result.Submodules, part] };
        }
        return result;
    }

    static IEnumerable<(string Parent, string Kind, Dictionary<string, string> Values)> Entries(Dictionary<ulong, string> properties)
    {
        foreach (string entry in (properties.GetValueOrDefault(Property) ?? "").Split('\0'))
        {
            if (entry.Split('\x01') is not [var parent, var kind, var text, ..]) continue;
            var values = new Dictionary<string, string>();
            foreach (string attribute in text.Split('\x02'))
                if (attribute.Split('\x03') is [var id, _, var value]) values[id] = value;
            yield return (parent, kind, values);
        }
    }

    static Dictionary<ulong, string> Numbered(Dictionary<string, string> values) =>
        values.Where(v => ulong.TryParse(v.Key, NumberStyles.None, CultureInfo.InvariantCulture, out _)).ToDictionary(v => ulong.Parse(v.Key, CultureInfo.InvariantCulture), v => v.Value);

    static int? Number(Dictionary<string, string> values, string id) =>
        values.TryGetValue(id, out string? text) && int.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out int n) ? n : null;

    static HardwareAddressRange? Range(Dictionary<string, string> values, string area) =>
        Number(values, $"AS_Addresses_{area}length") is > 0 and var length && Number(values, $"AS_Addresses_{area}base") is { } start ? new HardwareAddressRange(start, length) : null;

    /// <summary>Article number and version out of the type: as text, or as the value that stands for them.</summary>
    static (string, string) Type(string type) =>
        TypeText.Match(type) is { Success: true } m ? ($"{m.Groups[1].Value} {m.Groups[2].Value}", "V" + m.Groups[3].Value) : ModuleVersions.FindType(type);

    static readonly Regex TypeText = new(@"\\MDD_([0-9][A-Z]{2}[0-9])([0-9]{3}-[0-9A-Z-]+)_([0-9]+\.[0-9]+)(?: |$)", RegexOptions.CultureInvariant);
}
