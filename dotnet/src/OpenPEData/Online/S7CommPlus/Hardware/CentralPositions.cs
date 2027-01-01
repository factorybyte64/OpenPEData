using System.Collections.Generic;
using System.Linq;
using OpenPEData.Online.S7CommPlus.Protocol;
using Ids = OpenPEData.Online.S7CommPlus.Hardware.HardwareIds;

namespace OpenPEData.Online.S7CommPlus.Hardware;

/// <summary>
/// The positions of the modules of an S7-1200. The CPU delivers them, the load data of a project do not hold them. There the modules are in
/// the order of their slots, and a rack with a gap cannot be compiled, so the order gives the slots.
/// </summary>
internal static class CentralPositions
{
    const int CpuSlot = 1, FirstModule = 2, FirstCommunicationModule = 101;
    const int InputsAndOutputs = 1, AnalogChannels = 2, SignalBoard = 3, CardReader = 4, Common = 5, Execution = 6, FirstCounter = 16, FirstPulseGenerator = 32, OpcUa = 254, FirstInterface = 0x8000;

    /// <summary>Adds the positions when the CPU is an S7-1200 and has none.</summary>
    public static void Complete(PObject station)
    {
        if (station.Children.FirstOrDefault(o => o.ClassId == Ids.Cpu) is not { } cpu || cpu.Children.Any(HasPosition)
            || !cpu.Children.Any(c => c.ClassId == Ids.CpuSubmodule && IsS71200(c.Identification().OrderNumber))) return;

        int counters = FirstCounter, generators = FirstPulseGenerator;
        foreach (var part in cpu.Children)
            if (part.ClassId switch
            {
                Ids.CpuSubmodule => 0,
                Ids.OnboardIo when part.Identification().OrderNumber.Length > 0 => SignalBoard,
                Ids.OnboardIo => IsAnalog(part) ? AnalogChannels : InputsAndOutputs,
                Ids.OnboardTechnology => part.Text(Ids.TypeName) == SettingRecords.CounterType ? counters++ : generators++,
                Ids.CardReader => CardReader,
                Ids.CpuCommon => Common,
                Ids.CpuExecution => Execution,
                Ids.OpcUa => OpcUa,
                _ => (int?)null,
            } is { } place) Set(part, CpuSlot, place);
        Interfaces(cpu, CpuSlot);

        int module = FirstModule, communication = FirstCommunicationModule;
        foreach (var o in station.Children.Where(o => o.ClassId is Ids.Module or Ids.CommunicationProcessor))
        {
            int slot = o.Children.Any(c => IsCommunication(c.Identification().OrderNumber)) ? communication++ : module++, place = 1;
            foreach (var part in o.Children.Where(c => c.ClassId is Ids.IoSubmodule or Ids.Submodule or Ids.CpSubmodule)) Set(part, slot, place++);
            Interfaces(o, slot);
        }
    }

    /// <summary>Whether the article number is the one of an S7-1200 CPU.</summary>
    public static bool IsS71200(string orderNumber) => orderNumber.StartsWith("6ES7 21", System.StringComparison.Ordinal) || orderNumber.StartsWith("6AG1 21", System.StringComparison.Ordinal);

    /// <summary>The modules to the left of the CPU: CM 1241 to CM 1243 and the communication processors.</summary>
    static bool IsCommunication(string orderNumber) =>
        orderNumber.StartsWith("6ES7 24", System.StringComparison.Ordinal) || orderNumber.StartsWith("6GK7 24", System.StringComparison.Ordinal);

    /// <summary>An analog channel takes 26 or 6 bytes in the record, which starts with this size, a digital one 2.</summary>
    static bool IsAnalog(PObject part) => part.Records().Any(r => r.Number == SplitModules.ModuleRecord && r.Data is [0, > 2, ..]);

    static void Interfaces(PObject module, int slot)
    {
        int place = FirstInterface;
        foreach (var part in module.Children.Where(c => c.ClassId is Ids.Interface or Ids.Port))
        {
            if (part.ClassId == Ids.Interface && place != FirstInterface) place = (place & 0xFF00) + 0x100;
            Set(part, slot, place++);
        }
    }

    static bool HasPosition(PObject o) => o.Attributes.ContainsKey(Ids.Position);

    static void Set(PObject o, int slot, int place) => o.Attributes[Ids.Position] = new PValue
    {
        Datatype = S7Datatype.Struct,
        Members = new Dictionary<uint, PValue> { [Ids.PositionSlot] = Number(slot), [Ids.PositionSubSlot] = Number(place) },
    };

    static PValue Number(int value) => new() { Datatype = S7Datatype.UInt, Scalar = (ushort)value };
}
