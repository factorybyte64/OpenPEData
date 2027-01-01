using System.Buffers.Binary;
using System.Globalization;
using System.Text.RegularExpressions;
using OpenPEData.Online.S7CommPlus.Protocol;

namespace OpenPEData.Online.S7CommPlus.Hardware;

/// <summary>
/// The technology objects of the program: axes, encoders, cams, measuring inputs and PID controllers. Each is a data block whose start
/// values are the configuration; the motion control objects have a class of their own, a PID controller is an instance of a system block.
/// </summary>
internal static class TechnologyObjects
{
    /// <summary>Class of the data blocks of the motion control objects.</summary>
    const uint MotionClass = 4600;

    const uint DataBlockClass = 2574, SystemBlockArea = 0x8A20;

    /// <summary>Kind of a motion control object, objects assigned to it, its unit table (starts with the version) and the type of an instance.</summary>
    public const uint Kind = 4670, Assignments = 8060, UnitTable = 4652, InstanceType = 7833;

    /// <summary>The start values of a data block.</summary>
    public const uint StartValues = 2548;

    static readonly Dictionary<long, string> Kinds = new()
    {
        [1] = "TO_SpeedAxis", [2] = "TO_ExternalEncoder", [3] = "TO_PositioningAxis", [7] = "TO_SynchronousAxis", [9] = "TO_MeasuringInput", [10] = "TO_OutputCam", [11] = "TO_CamTrack", [12] = "TO_Cam", [16] = "TO_Cam_10k",
    };

    static readonly string[] BasicControllers = ["CONT_C", "CONT_S", "PULSEGEN", "TCONT_CP", "TCONT_S"];

    static readonly string[] Controllers = ["PID_Compact", "PID_3Step", "PID_Temp", .. BasicControllers];

    /// <summary>Counters and encoders that are used through an instance of a block of the system; their settings have no texts yet.</summary>
    static readonly string[] Counters = ["High_Speed_Counter", "SSI_Absolute_Encoder"];

    /// <summary>The members that hold states, actual values and memory of the running object, not settings.</summary>
    static readonly Regex MotionState = new(@"^(Status|Error|Warning|Actual|ControlPanel|Internal|(Velocity|Acceleration|VelocitySetpoint|Position|OperativeSensor|ModuloCycle|CamOutput|TrackOutput|SingleCamState|TrackPosition|MatchPosition|Extrapolation\.LeadingAxisDependentTime)$)",
        RegexOptions.CultureInvariant);

    static readonly Regex ControllerState = new(@"Old$|^(Space_\d+|ESData_?\d|FirstCycleFinished|InternalMode(Activate)?|LastValidInput|CurrentTime|ActiveSet|SetValueByEmergency|SignChange|FreezeOutput|Sign|InactiveMode|ValidMode)$"
        + @"|^PIDCtrl\.(?!(IntegralSum|PIDInit)$)|^(Heat|Cool)\.(?!EnableTuning$)|^CycleTime\.(?!(StartEstimation|EnEstimation|EnMonitoring|Value)$)|^GetTransitTime\.(InternalOutput|TempValue|ActDiff)$"
        + @"|^PIDSelfTune\.(?!(SUT|TIR)\.(CalculateParams|TuneRule|State$|RunIn$|ProcPar|AdaptDelayTime$|CoolingMode$|OutputOffset|WaitForControlIn$|ControlInReady$|FinishControlIn$))",
        RegexOptions.CultureInvariant);

    static readonly Regex BasicControllerState = new("^s", RegexOptions.CultureInvariant);

    static readonly Regex Index = new(@"\[[^\]]*\]", RegexOptions.CultureInvariant);

    static readonly Regex Address = new(@"^(.*)\.(RID|AREA|DB_NUMBER|OFFSET)$", RegexOptions.CultureInvariant);

    /// <summary>The technology objects among the blocks of the program, without their settings.</summary>
    public static List<(HardwareTechnologyObject Object, uint RelationId)> Find(IEnumerable<PObject> program)
    {
        var all = program.SelectMany(WithChildren).ToList();
        var systemBlocks = all.Where(o => o.RelationId >> 16 == SystemBlockArea).GroupBy(o => o.RelationId & 0xFFFF).ToDictionary(g => g.Key, g => g.First().Text(S7Ids.ObjectVariableTypeName));
        var result = new List<(HardwareTechnologyObject, uint)>();
        var names = all.Where(o => o.ClassId is MotionClass or DataBlockClass).GroupBy(NumberOf).ToDictionary(g => g.Key, g => g.First().Text(S7Ids.ObjectVariableTypeName));
        foreach (var o in all)
        {
            string? type = null;
            if (o.ClassId == MotionClass) type = o.Number(Kind) is { } kind ? Kinds.GetValueOrDefault(kind, $"technology object, kind {kind}") : "technology object";
            else if (o.ClassId == DataBlockClass && o.Number(InstanceType) is { } instance && systemBlocks.TryGetValue((uint)instance & 0xFFFF, out string? block) && (Controllers.Contains(block) || Counters.Contains(block))) type = block;
            if (type is null) continue;
            result.Add((new HardwareTechnologyObject
            {
                Number = NumberOf(o), Name = o.Text(S7Ids.ObjectVariableTypeName), TypeName = type,
                AssignedObjects = [.. Assigned(o.Bytes(Assignments)).Select(n => names.GetValueOrDefault(n) is { Length: > 0 } name ? name : $"DB{n}")],
            }, o.RelationId));
        }
        return [.. result.OrderBy(r => r.Item1.Number)];
    }

    static IEnumerable<PObject> WithChildren(PObject o) => o.Children.SelectMany(WithChildren).Prepend(o);

    static int NumberOf(PObject o) => (int)(o.Number(S7Ids.BlockNumber) ?? o.RelationId & 0xFFFF);

    /// <summary>The numbers of the data blocks of the assigned objects: a header, the count, then four words each with the number in the second.</summary>
    static IEnumerable<int> Assigned(byte[] data)
    {
        if (data.Length < 8) yield break;
        int count = BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(4));
        for (int i = 0; i < count && 8 + 16 * i + 16 <= data.Length; i++) yield return BinaryPrimitives.ReadInt32LittleEndian(data.AsSpan(8 + 16 * i + 4));
    }

    /// <summary>Whether the settings of the type were compared with TIA Portal; those of any other are given out without texts and units.</summary>
    public static bool IsKnown(string typeName) => Kinds.ContainsValue(typeName) || Controllers.Contains(typeName);

    /// <summary>The settings among the variables of the data block, with units and texts.</summary>
    public static List<HardwareParameter> Settings(string typeName, IReadOnlyList<(string Name, string Value)> variables)
    {
        bool controller = Controllers.Contains(typeName), known = IsKnown(typeName);
        var state = BasicControllers.Contains(typeName) ? BasicControllerState : controller ? ControllerState : MotionState;
        var units = variables.Where(v => IsUnit(v.Name)).ToDictionary(v => v.Name[6..], v => TechnologyTexts.Unit(v.Value) ?? "");
        var result = new List<HardwareParameter>();
        for (int i = 0; i < variables.Count; i++)
        {
            var (name, value) = variables[i];
            if (state.IsMatch(name)) continue;
            string shape = Index.Replace(name, "");
            if (Address.Match(name) is { Success: true } part)
            {
                // an address is four members in a row
                string path = part.Groups[1].Value;
                var members = new Dictionary<string, string>();
                for (; i < variables.Count && Address.Match(variables[i].Name) is { Success: true } m && m.Groups[1].Value == path; i++) members[m.Groups[2].Value] = variables[i].Value;
                i--;
                string raw = string.Join(" ", members.Select(m => $"{m.Key}={m.Value}"));
                result.Add(new HardwareParameter(Group(path), path, AddressText(members) ?? raw, "", path, raw));
                continue;
            }
            string? text = known ? TechnologyTexts.Value(shape, value) : null;
            result.Add(new HardwareParameter(Group(name), name, text ?? value, text is null && known && !controller ? TechnologyTexts.UnitOf(shape, units) : "", name, value));
        }
        // PID_Compact keeps in a reserved byte that the parameters were entered by hand
        if (typeName == "PID_Compact" && variables.FirstOrDefault(v => v.Name == "ESData_2").Value is "16#00" or "16#01")
        {
            const string Id = "Retain.CtrlParams.SetByUser";
            string raw = variables.First(v => v.Name == "ESData_2").Value;
            int last = result.FindLastIndex(p => p.Name.StartsWith("Retain.CtrlParams.", StringComparison.Ordinal));
            result.Insert(last < 0 ? result.Count : last + 1, new HardwareParameter(Group(Id), Id, raw == "16#01" ? "TRUE" : "FALSE", "", Id, raw));
        }
        // and in another one the output it is connected to
        if (typeName == "PID_Compact" && variables.FirstOrDefault(v => v.Name == "ESData_1").Value is { } select
            && select switch { "16#00" => "Output_PER (analog)", "16#01" => "Output", "16#02" => "Output_PWM", _ => null } is { } output)
        {
            const string Id = "Config.OutputSelect";
            int last = result.FindLastIndex(p => p.Name.StartsWith("Config.", StringComparison.Ordinal));
            result.Insert(last < 0 ? result.Count : last + 1, new HardwareParameter(Group(Id), Id, output, "", Id, select));
        }
        // the high resolution of the position values has no variable of its own: it goes with the units of six decimals
        if (typeName is ("TO_PositioningAxis" or "TO_SynchronousAxis" or "TO_ExternalEncoder") && result.Find(p => p.Id == "Units.LengthUnit") is { } length)
        {
            const string Id = "Properties.UseHighResolutionPositionValues";
            int last = result.FindLastIndex(p => p.Group == Group(Id));
            result.Insert(last < 0 ? result.Count : last + 1, new HardwareParameter(Group(Id), Id, TechnologyTexts.IsFine(length.RawValue) ? "True" : "False", "", Id, length.RawValue));
        }
        return result;
    }

    static readonly Regex InputAddress = new(@"^%I(\d+)\.0$", RegexOptions.CultureInvariant);
    static readonly Regex Telegram = new(@"\btelegram (\d+)\b", RegexOptions.CultureInvariant | RegexOptions.IgnoreCase);

    /// <summary>The object with the module, and its PROFIdrive telegram, at each input address of a drive or encoder.</summary>
    public static HardwareTechnologyObject WithModules(HardwareTechnologyObject o, HardwareConfiguration configuration)
    {
        const string Input = ".Interface.AddressIn";
        var result = new List<HardwareParameter>();
        foreach (var p in o.Parameters)
        {
            result.Add(p);
            if (!p.Name.EndsWith(Input, StringComparison.Ordinal) || InputAddress.Match(p.Value) is not { Success: true } address) continue;
            int start = int.Parse(address.Groups[1].Value, CultureInfo.InvariantCulture);
            var (path, module) = Places(configuration).FirstOrDefault(m => m.Module.Inputs?.Start == start);
            if (module is null) continue;
            string of = p.Name[..^"AddressIn".Length];
            result.Add(new HardwareParameter(p.Group, of + "Module", module.TypeName.Length > 0 ? $"{path} ({module.TypeName})" : path, "", of + "Module", path));
            if (Telegram.Match(module.TypeName) is { Success: true } telegram)
                result.Add(new HardwareParameter(p.Group, of + "Telegram", telegram.Groups[1].Value, "", of + "Telegram", telegram.Groups[1].Value));
        }
        return o with { Parameters = result };
    }

    static IEnumerable<(string Path, HardwareModule Module)> Places(HardwareConfiguration configuration) =>
        configuration.Modules.SelectMany(m => m.WithSubmodules().Select(s => (s == m ? m.Name : $"{m.Name}, {s.Name}", s)))
            .Concat(configuration.IoSystems.SelectMany(s => s.Devices).SelectMany(d => d.Modules.SelectMany(m => m.WithSubmodules().Select(s => (s == m || s.Name == m.Name ? $"{d.Name}, {s.Name}" : $"{d.Name}, {m.Name}, {s.Name}", s)))));

    static readonly Regex Element = new(@"^([^\[]*)\[(\d+)\](.*)$", RegexOptions.CultureInvariant);

    /// <summary>The settings with neighbouring array elements of the same content written once, e.g. Point[11..1000].x.</summary>
    public static List<HardwareParameter> Folded(IReadOnlyList<HardwareParameter> parameters)
    {
        var result = new List<HardwareParameter>();
        List<HardwareParameter> first = [];
        int from = 0, to = 0;
        for (int i = 0; i < parameters.Count;)
        {
            var (array, index) = Of(parameters[i]);
            if (array is null) { Flush(); result.Add(parameters[i++]); continue; }
            var element = new List<HardwareParameter>();
            for (; i < parameters.Count && Of(parameters[i]) == (array, index); i++) element.Add(parameters[i]);
            if (first.Count > 0 && index == to + 1 && Of(first[0]).Array == array && element.Select(Content).SequenceEqual(first.Select(Content))) { to = index; continue; }
            Flush();
            (first, from, to) = (element, index, index);
        }
        Flush();
        return result;

        void Flush()
        {
            result.AddRange(from == to ? first : first.Select(p => p with { Name = Element.Replace(p.Name, $"$1[{from}..{to}]$3") }));
            first = [];
        }

        static (string? Array, int Index) Of(HardwareParameter p) => Element.Match(p.Name) is { Success: true } m ? (m.Groups[1].Value, int.Parse(m.Groups[2].Value, CultureInfo.InvariantCulture)) : (null, 0);

        static (string, string, string) Content(HardwareParameter p) => (Element.Replace(p.Name, "$3"), p.Value, p.Unit);
    }

    /// <summary>True for the units of a motion control object.</summary>
    public static bool IsUnit(string name) => name.StartsWith("Units.", StringComparison.Ordinal);

    static string Group(string name) => name.IndexOf('.') is > 0 and var dot ? Index.Replace(name[..dot], "") : "General";

    /// <summary>The address in the notation of the program; null when the area is not known.</summary>
    static string? AddressText(Dictionary<string, string> members)
    {
        long N(string key) => members.TryGetValue(key, out string? s) ? s.StartsWith("16#", StringComparison.Ordinal) ? long.Parse(s[3..], NumberStyles.HexNumber, CultureInfo.InvariantCulture)
            : long.Parse(s, CultureInfo.InvariantCulture) : 0;
        long offset = N("OFFSET");
        string bit = $"{offset / 8}.{offset % 8}";
        return N("AREA") switch
        {
            0 when N("RID") == 0 && offset == 0 => "not set",
            0x81 => "%I" + bit, 0x82 => "%Q" + bit, 0x83 => "%M" + bit, 0x84 => $"%DB{N("DB_NUMBER")}.DBX{bit}",
            _ => null,
        };
    }
}
