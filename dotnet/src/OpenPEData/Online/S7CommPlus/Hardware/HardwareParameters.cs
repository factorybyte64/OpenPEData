using OpenPEData.Online.S7CommPlus.Protocol;

namespace OpenPEData.Online.S7CommPlus.Hardware;

/// <summary>What the decoding of the parameter records of a submodule depends on.</summary>
/// <param name="OrderNumber">The order number of the module.</param>
/// <param name="Firmware">The firmware version of the module.</param>
/// <param name="TypeName">The type of the module.</param>
/// <param name="Device">The IO device or DP slave; null for a central module.</param>
/// <param name="Description">The description of the device; null when there is none.</param>
/// <param name="Idents">The module and submodule identifications of the IO device.</param>
/// <param name="AssignedByController">The interface gets its settings and those of its ports from another controller, so the CPU does not hold them.</param>
/// <param name="Part">The number of the submodule, from 1, when the channels of the module may be distributed to several ones; else 0.</param>
/// <param name="Outputs">Whether the submodule has outputs.</param>
internal sealed record ParameterContext(string OrderNumber, string Firmware, string TypeName, HardwareDevice? Device, GsdDevice? Description, ModuleIdents Idents, bool AssignedByController = false, int Part = 0, bool Outputs = false)
{
    /// <summary>Property of the module with settings that are not part of a record, "" without one.</summary>
    public string ModuleProperty { get; init; } = "";
}

/// <summary>The identifications of the modules and submodules of an IO device (expected configuration of the start-up).</summary>
internal sealed class ModuleIdents
{
    public static readonly ModuleIdents None = new();

    readonly Dictionary<int, uint> _modules = [];
    readonly Dictionary<(int Slot, int SubSlot), uint> _submodules = [];

    public void Add(int slot, uint ident) => _modules[slot] = ident;

    public void Add(int slot, int subSlot, uint ident) => _submodules[(slot, subSlot)] = ident;

    public uint? Module(int slot) => _modules.TryGetValue(slot, out uint v) ? v : null;

    public uint? Submodule(int slot, int subSlot) => _submodules.TryGetValue((slot, subSlot), out uint v) ? v : null;
}

/// <summary>Decodes the parameters of a module, an interface or a port.</summary>
internal static class HardwareParameters
{
    /// <summary>Record number of the parameters of a module; for a fail-safe module its PROFIsafe parameters.</summary>
    const int ModuleParameters = 128;

    /// <summary>Property of a fail-safe module: its PROFIsafe source address.</summary>
    const ulong FailsafeSource = 2104;

    /// <summary>Property with settings of the channels that are not part of a record; the layouts have it under its negative number.</summary>
    const ulong ChannelProperty = 15;

    /// <summary>The property of the module itself, also under its negative number.</summary>
    public const ulong ModuleProperty = 14;

    public static (List<HardwareParameter> Parameters, List<HardwareRecord> Records) Decode(PObject o, List<(int Number, byte[] Data)> records, ParameterContext context)
    {
        var parameters = new List<HardwareParameter>();
        var result = new List<HardwareRecord>();
        GeneralParameters.Decode(o, parameters, context.OrderNumber);
        var properties = HardwareObject.Properties(o.Bytes(HardwareIds.SubmoduleProperties));
        bool failsafe = properties.ContainsKey(FailsafeSource);
        int subSlot = (int)(o.Member(HardwareIds.Position, HardwareIds.PositionSubSlot) ?? 0);
        if (subSlot is >= 0x8000 and < 0x8800 && (subSlot & 0xFF) == 0) SettingRecords.Interface(o, records, context.Device?.Network.Kind == "PROFINET" && context.Description is null, context.OrderNumber.StartsWith("6GK7", StringComparison.Ordinal) || CentralPositions.IsS71200(context.OrderNumber), parameters);
        else if (subSlot is > 0x8000 and < 0x8800)
        {
            if (!context.AssignedByController) SettingRecords.Port(o, records, parameters);
        }
        else
        {
            SettingRecords.Module(o, parameters);
            SettingRecords.InputsOnError(o, context.OrderNumber, parameters);
        }
        var parts = context.Part > 0 ? Parts(records, context) : null;
        int offset = parts?.OfType<SplitModules.Part>().FirstOrDefault() is { } part ? SplitModules.Offset(context.OrderNumber, part) : 0;
        HardwareInterrupts.Decode(o, context.OrderNumber, parameters, offset);
        int before = parameters.Count;
        // the properties come last: their state is not of interest, only the settings in them
        List<(int Number, byte[] Data)> sources = [.. records];
        if (failsafe && FailsafeRecords.Decode(context.OrderNumber, records, properties, parameters) is { } individual)
        {
            sources = [.. records.Select(r => r.Number == FailsafeRecords.Individual ? (r.Number, individual) : r)];
        }
        if (properties.TryGetValue(ChannelProperty, out string? text) && text.Length > 0 && Base64(text) is { } property) sources.Add((-(int)ChannelProperty, property));
        if (context.ModuleProperty.Length > 0 && Base64(context.ModuleProperty) is { } settings) sources.Add((-(int)ModuleProperty, settings));
        var bySize = new List<HardwareParameter>();
        ValueStatus.Decode(o, context.OrderNumber, context.Firmware, bySize);
        ValueStatus.AsiStatus(o, context.OrderNumber, context.Firmware, bySize);
        var layouts = ParameterLayouts.Decode(context.OrderNumber, context.Firmware, sources, parameters, parts, bySize);
        parameters.InsertRange(before, bySize.Where(s => !parameters.Any(p => p.Id == s.Id))); // what a record tells comes first
        if (sources.Find(s => s.Number == -(int)ChannelProperty).Data is { Length: > 0 } channels) SettingRecords.PositionInputs(channels, parameters);
        // a counter or pulse generator of a compact CPU that is switched off: its other settings have no effect
        if (context.OrderNumber.StartsWith("onboard ", StringComparison.Ordinal)
            && parameters.Find(p => p is { Id: "ActivateHighSpeedCounter", RawValue: "False" } or { Id: ParameterLayouts.ModeId, RawValue: "281" }) is { } off)
        {
            var other = parameters.Skip(before).Where(p => p.Id != off.Id && !bySize.Contains(p)).ToHashSet();
            parameters.RemoveAll(other.Contains);
        }
        bool profinet = records.Any(r => NetworkRecords.IsAddress(r.Data)), profibus = subSlot >= 0x8000 && records.Any(r => r.Number == NetworkRecords.BusParameterSet);
        for (int i = 0; i < records.Count; i++)
        {
            var (number, data) = records[i];
            var (state, layoutVersion) = layouts[i];
            if (state == HardwareRecordState.Raw && failsafe && number == ModuleParameters && GeneralParameters.ProfisafeParameters(data, parameters)) state = HardwareRecordState.Decoded;
            if (EnergyMeterRecords.Decode(context.OrderNumber, number, data, parameters)) state = HardwareRecordState.Decoded;
            if (number == CommunicationServices.Diagnostics && CommunicationServices.DecodeDiagnostics(data, parameters)) state = HardwareRecordState.Decoded;
            if (state == HardwareRecordState.Raw) state = DecodeByDescription(context, o, number, data, parameters);
            if (state == HardwareRecordState.Raw && context.Device is null && !SettingRecords.IsUnknown(number, data, subSlot) && (SettingRecords.IsNetworkSetting(number, data, profinet) || SettingRecords.Decode(number, data, profibus, parameters))) state = HardwareRecordState.Decoded;
            if (NetworkBlocks.IsIsochronous(data)) parameters.Add(new("Isochronous mode", "Isochronous mode", "Enabled", "", "IsochronousMode", "True"));
            if (state == HardwareRecordState.Raw && (subSlot >= 0x8000 || context.OrderNumber.StartsWith("6GK7 5", StringComparison.Ordinal) || NetworkBlocks.IsIsochronous(data))) state = NetworkBlocks.Decode(data, parameters);
            if (state == HardwareRecordState.Raw && SettingRecords.DeviceSnmp(number, data) is not null) state = HardwareRecordState.Decoded; // shown with the head module
            if (state == HardwareRecordState.Raw && profibus && number is NetworkRecords.BusParameterSet or NetworkRecords.MasterParameterSet && ProfibusTiming.Of(o) is { IsComplete: true }) state = HardwareRecordState.Decoded;
            if (state == HardwareRecordState.Raw && SettingRecords.IsUsed(number, subSlot)) state = HardwareRecordState.Partly;
            if (state == HardwareRecordState.Raw && NetworkRecords.IsEncrypted(number, data)) state = HardwareRecordState.Encrypted;
            if (state == HardwareRecordState.Raw && ParameterLayouts.IsAddressText(number, data)) state = HardwareRecordState.Decoded;
            if (state == HardwareRecordState.Raw && NetworkRecords.IsEmpty(data)) state = HardwareRecordState.Decoded; // a header without content, no setting is given out for it
            result.Add(new HardwareRecord(number, SettingRecords.WithoutPassword(number, ParameterLayouts.WithoutPasswords(context.OrderNumber, context.Firmware, number, data)), state) { LayoutVersion = layoutVersion });
        }
        if (parameters.Find(p => p.Id == "Hostname") is { RawValue.Length: > 0 } host && parameters.FindIndex(p => p.Id == "Domain" && p.RawValue.Length > 0) is >= 0 and var domain)
            parameters.Insert(domain + 1, host with { Id = "FullName", Name = ParameterTexts.Name("FullName"), Value = $"{host.Value}.{parameters[domain].Value}", RawValue = $"{host.RawValue}.{parameters[domain].RawValue}" });
        CommunicationServices.RemoveFixed(context.OrderNumber, context.Firmware, parameters);
        CommunicationServices.AddDiagnosticsOff(context.OrderNumber, context.Firmware, records, parameters);
        return (parameters, result);
    }

    /// <summary>The cut layouts of the records of a submodule that has only a part of the channels.</summary>
    public static List<SplitModules.Part?> Parts(IEnumerable<(int Number, byte[] Data)> records, ParameterContext context) =>
        [.. records.Select(r => ParameterLayouts.FindPart(context.OrderNumber, context.Firmware, r.Number, r.Data.Length, context.Part, context.Outputs))];

    static byte[]? Base64(string text)
    {
        byte[] data = new byte[text.Length];
        return Convert.TryFromBase64String(text, data, out int length) ? data[..length] : null;
    }

    static HardwareRecordState DecodeByDescription(ParameterContext context, PObject o, int number, byte[] data, List<HardwareParameter> parameters)
    {
        int slot = (int)(o.Member(HardwareIds.Position, HardwareIds.PositionSlot) ?? 0), subSlot = (int)(o.Member(HardwareIds.Position, HardwareIds.PositionSubSlot) ?? 0);
        return context.Description is { } d && context.Idents.Module(slot) is { } module
            ? d.Decode(module, context.Idents.Submodule(slot, subSlot), number, data, parameters) : HardwareRecordState.Raw;
    }
}
