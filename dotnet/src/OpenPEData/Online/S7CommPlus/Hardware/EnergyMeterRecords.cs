using System.Buffers.Binary;
using System.Globalization;

namespace OpenPEData.Online.S7CommPlus.Hardware;

/// <summary>
/// The records of the ET 200SP energy meters that hold a list: the monitored limits, the variables of the user data, the recordings. A limit that is switched off has no entry, some
/// firmware versions fill the record up with zeros instead.
/// </summary>
internal static class EnergyMeterRecords
{
    const int Limits = 129, MostLimits = 16, LimitSize = 10;

    /// <summary>Records with the user data (two of them), the recording of measured values and the content of data record 151; each starts with its kind.</summary>
    const int UserData = 130, FurtherUserData = 131, Recording = 134, DataRecord = 135, Recordings = 2, RecordingSize = 8, MostVariables = 64;

    /// <summary>Whether a record is one of these lists.</summary>
    static bool IsList(byte[] data, int kind, int size, int most, out int count)
    {
        count = data.Length >= 4 ? data[2] : 0;
        return data.Length >= 4 && BinaryPrimitives.ReadUInt16BigEndian(data) == kind && data[3] == 0 && count <= most
            && data.Length >= 4 + count * size && (data.Length - 4) % size == 0 && data.AsSpan(4 + count * size).IndexOfAnyExcept((byte)0) < 0;
    }

    /// <summary>A list without entries: nothing is assigned or recorded.</summary>
    static bool EmptyList(int number, byte[] data, List<HardwareParameter> parameters)
    {
        int kind = number switch { UserData => 1, FurtherUserData => 2, Recording => 0xAD, _ => 0x97 };
        if (data.Length < 4 || BinaryPrimitives.ReadUInt16BigEndian(data) != kind || data.AsSpan(2).ContainsAnyExcept((byte)0)) return false;
        if (number == UserData && IsConnected(parameters)) parameters.Add(ParameterTexts.Create("Module", "UserDataMappingActive", "False"));
        for (int i = 1; number == Recording && i <= Recordings; i++)
            parameters.Add(ParameterTexts.Create($"Recording {i}", "RecordingActive", "False") with { Id = $"MeasuredValueRecording{i}.RecordingActive" });
        return true;
    }

    /// <summary>The variables of the user data or of data record 151, one after the other behind two bytes with the state.</summary>
    static bool DecodeVariables(int number, bool simple, byte[] data, List<HardwareParameter> parameters)
    {
        int kind = number switch { UserData => 1, FurtherUserData => 2, _ => 0x97 };
        if (!IsList(data, kind, 2, MostVariables, out int count)) return false;
        var (id, group) = number switch
        {
            UserData when simple => ("UserDataMapping", "User data"),
            UserData => ("UserDataMapping1", "User data 1"),
            FurtherUserData => ("UserDataMapping2", "User data 2"),
            _ => ("DatasetMapping", "Data record 151"),
        };
        if (number == UserData) parameters.Add(ParameterTexts.Create("Module", "UserDataMappingActive", "True"));
        int offset = 2;
        for (int i = 0; i < count; i++)
        {
            int variable = BinaryPrimitives.ReadUInt16BigEndian(data.AsSpan(4 + i * 2));
            var known = EnergyMeterVariables.Find(variable, simple);
            string type = EnergyMeterVariables.TypeOf(variable);
            parameters.Add(new(group, known is null ? $"Variable {i + 1}" : $"From byte {offset}, {type}", known is not { } v ? $"Number {variable}" : v.Unit.Length > 0 ? $"{v.Name} ({v.Unit})" : v.Name, "",
                $"{id}[{i}].MappingId", variable.ToString(CultureInfo.InvariantCulture)));
            offset += EnergyMeterVariables.SizeOf(type);
        }
        return true;
    }

    /// <summary>The recordings of measured values: variable, interval in ms, mode and interrupt, what starts and stops them.</summary>
    static bool DecodeRecordings(byte[] data, List<HardwareParameter> parameters)
    {
        if (!IsList(data, 0xAD, RecordingSize, Recordings, out int count)) return false;
        var read = new List<HardwareParameter>();
        for (int i = 0; i < Recordings; i++)
        {
            void Add(string id, string raw, string? text = null)
            {
                var p = ParameterTexts.Create($"Recording {i + 1}", id, raw);
                read.Add(p with { Id = $"MeasuredValueRecording{i + 1}.{id}", Value = text ?? p.Value });
            }
            Add("RecordingActive", i < count ? "True" : "False");
            if (i >= count) continue;
            var e = data.AsSpan(4 + i * RecordingSize, RecordingSize);
            if (e[4] > 1 || (e[5] & 0x7F) != 0) return false; // not the known form
            int variable = BinaryPrimitives.ReadUInt16BigEndian(e);
            string start = Trigger(e[6]), stop = Trigger(e[7]);
            Add("MeasurementID", variable.ToString(CultureInfo.InvariantCulture), EnergyMeterVariables.Find(variable, false)?.Name ?? $"Number {variable}");
            Add("RecordingInterval", BinaryPrimitives.ReadUInt16BigEndian(e[2..]).ToString(CultureInfo.InvariantCulture));
            Add("RecordingMode", e[4] == 1 ? "1" : "2");
            Add("StartTrigger", e[6].ToString(CultureInfo.InvariantCulture), start);
            Add("StopTrigger", e[7].ToString(CultureInfo.InvariantCulture), stop);
            Add("HardwareInterruptMeasuredValueRecordingActive", (e[5] & 0x80) != 0 ? "True" : "False");
        }
        parameters.AddRange(read);
        return true;

        static string Trigger(int number) => EnergyMeterVariables.Trigger(number) ?? $"Number {number}";
    }

    /// <summary>A meter that is switched off has neither limits nor user data.</summary>
    static bool IsConnected(List<HardwareParameter> parameters) => parameters.Any(p => p.Id == "ConnectionType" && p.RawValue != "0");

    /// <summary>Decodes a record of an energy meter; false when it is none of these.</summary>
    public static bool Decode(string orderNumber, int number, byte[] data, List<HardwareParameter> parameters)
    {
        if (!ModuleNames.StandardType(orderNumber).StartsWith("6ES7 134-6PA", StringComparison.Ordinal)) return false;
        bool simple = orderNumber.EndsWith("-0BD0", StringComparison.Ordinal);
        if (number is UserData or FurtherUserData or Recording or DataRecord)
            return EmptyList(number, data, parameters) || (number == Recording ? DecodeRecordings(data, parameters) : DecodeVariables(number, simple, data, parameters));
        if (number != Limits || !IsList(data, 10, LimitSize, MostLimits, out int count)) return false;
        var read = new List<HardwareParameter>();
        for (int i = 0; i < count; i++)
        {
            var e = data.AsSpan(4 + i * LimitSize, LimitSize);
            byte flags = e[2];
            if ((flags & 0x80) == 0 || (flags & 0x0F) != i || e[9] != 0) return false; // not the known form
            int variable = BinaryPrimitives.ReadUInt16BigEndian(e);
            var known = EnergyMeterVariables.Find(variable, simple);
            string unit = known?.Unit ?? "";
            string head = $"Limit{i + 1}.", group = $"Limit {i + 1}";
            float limit = BinaryPrimitives.ReadSingleBigEndian(e[4..]);
            void Add(string id, string raw, string? text = null, string? unitText = null)
            {
                var p = ParameterTexts.Create(group, id, raw);
                read.Add(p with { Id = head + id, Value = text ?? p.Value, Unit = unitText ?? p.Unit });
            }
            Add("LimitMonitoringActive", "True");
            Add("MeasurementID", variable.ToString(CultureInfo.InvariantCulture), known?.Name ?? $"Number {variable}");
            Add("LimitValueType", (flags & 0x10) != 0 ? "1" : "0");
            Add("LimitValue", limit.ToString("0.#######", CultureInfo.InvariantCulture), null, unit);
            Add("HysteresisForLimitMonitoring", (simple ? e[3] / 10.0 : e[3]).ToString("0.#", CultureInfo.InvariantCulture));
            Add("DelayTimeForLimitMonitoring", e[8].ToString(CultureInfo.InvariantCulture));
            Add("LimitMonitoringGateActive", (flags & 0x40) != 0 ? "True" : "False");
            Add("HardwareInterruptLimitActive", (flags & 0x20) != 0 ? "True" : "False");
        }
        parameters.AddRange(read);
        if (IsConnected(parameters))
            for (int i = count; i < MostLimits; i++)
                parameters.Add(ParameterTexts.Create($"Limit {i + 1}", "LimitMonitoringActive", "False") with { Id = $"Limit{i + 1}.LimitMonitoringActive" });
        return true;
    }
}
