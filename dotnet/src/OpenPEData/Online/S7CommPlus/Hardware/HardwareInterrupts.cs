using System.Globalization;
using OpenPEData.Online.S7CommPlus.Protocol;
using Ids = OpenPEData.Online.S7CommPlus.Hardware.HardwareIds;

namespace OpenPEData.Online.S7CommPlus.Hardware;

/// <summary>The enabled hardware interrupts of a module: each is an object of its own with name, channel, kind of event and priority.</summary>
internal static class HardwareInterrupts
{
    // the kinds of events have their own numbers in digital, analog and counter modules
    static readonly string[] Digital = ["", "RisingEdge", "FallingEdge", "", "", "DQCompare"];
    static readonly string[] Analog = ["", "", "", "LowLimit1", "HighLimit1", "LowLimit2", "HighLimit2"];
    static readonly string[] Counter = ["", "GateStart", "GateStop", "Overflow", "Underflow", "DQ0Compare", "DQ1Compare", "ZeroCrossing", "NewCaptureValueAvailable", "Synchronization", "DirectionReversal"];

    // weighing modules and energy meters have their interrupts once in the module
    static readonly string[] WeighingLimits = ["", "HighLimit1", "LowLimit1", "HighLimit2", "LowLimit2"];
    static readonly string[] Dosing = ["", "CoarseFlowComing", "FineFlowComing", "DischargingComing", "4", "5", "6", "7", "8", "", "", "", "", "", "", "", "", "CoarseFlowGoing", "FineFlowGoing", "DischargingGoing"];
    static readonly string[] Numbered = ["", "1", "2", "3", "4", "5", "6", "7", "8"];

    static string[]? OfModule(string orderNumber) =>
        orderNumber.StartsWith("7MH4 138-6AA", StringComparison.Ordinal) ? WeighingLimits
        : orderNumber.StartsWith("7MH4 138-6BA", StringComparison.Ordinal) ? Dosing
        : orderNumber.StartsWith("7MH4 138-6CA", StringComparison.Ordinal) ? Numbered : null;

    /// <param name="offset">What has to be taken off the channel numbers in a submodule that numbers its channels from 0.</param>
    public static void Decode(PObject o, string orderNumber, List<HardwareParameter> parameters, int offset = 0)
    {
        orderNumber = ModuleNames.StandardType(orderNumber);
        var kinds = orderNumber.StartsWith("6ES7 ", StringComparison.Ordinal) ? orderNumber[5..].Split('-')[0] switch
        {
            "521" or "523" or "131" => Digital,
            "531" or "534" or "134" => Analog,
            "550" or "551" => Counter,
            "138" when orderNumber.Contains("-6AA") || orderNumber.Contains("-6BA") => Counter,
            _ => [],
        } : orderNumber switch
        {
            _ when !orderNumber.StartsWith("onboard ", StringComparison.Ordinal) => [],
            _ when orderNumber.Contains("DI_") => Digital,
            _ when orderNumber.Contains("AI_") => Analog,
            _ => Counter,
        };
        if (orderNumber.StartsWith("7MH4 134-6LB", StringComparison.Ordinal)) kinds = Analog;
        bool energyMeter = orderNumber.StartsWith("6ES7 134-6PA", StringComparison.Ordinal);
        var ofModule = OfModule(orderNumber);
        var found = new HashSet<string>(StringComparer.Ordinal);
        foreach (var i in o.Children.Where(c => c.ClassId == Ids.HardwareInterrupt).OrderBy(c => c.Number(Ids.InterruptChannel)).ThenBy(c => c.Number(Ids.InterruptKind)))
        {
            if (i.Number(Ids.InterruptChannel) is not { } channel || i.Number(Ids.InterruptKind) is not { } kind) continue;
            string group = $"{(kinds == Counter ? "Channel" : "Input")} {channel - offset}";
            string id = kind < kinds.Length ? kinds[kind] : "";
            if (ofModule is not null || energyMeter) (group, id) = ("Module", ofModule is not null && kind < ofModule.Length ? ofModule[kind] : "");
            string priority = (i.Number(Ids.InterruptPriority) ?? 0).ToString(CultureInfo.InvariantCulture);
            if (id.Length == 0 && !(energyMeter && kind == 0))
            {
                parameters.Add(new(group, $"Hardware interrupt, kind {kind}", $"{i.Text(Ids.Name)}, priority {priority}"));
                continue;
            }
            id = "HardwareInterrupt" + id;
            found.Add(id);
            parameters.Add(ParameterTexts.Create(group, id + "Active", "True"));
            string name = ParameterTexts.Name(id + "Active");
            parameters.Add(new(group, name + ", event name", i.Text(Ids.Name), "", id + "EventName", i.Text(Ids.Name)));
            parameters.Add(new(group, name + ", priority", priority, "", id + "Priority", priority));
        }
        // these modules have no switch for them in the record: without the object the interrupt is off
        string[] others = energyMeter ? [""] : ofModule == WeighingLimits ? [.. WeighingLimits.Skip(1)] : [];
        foreach (string id in others.Select(x => "HardwareInterrupt" + x).Where(x => !found.Contains(x))) parameters.Add(ParameterTexts.Create("Module", id + "Active", "False"));
    }
}
