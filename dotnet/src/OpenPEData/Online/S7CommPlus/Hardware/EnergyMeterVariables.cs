namespace OpenPEData.Online.S7CommPlus.Hardware;

/// <summary>The measured variables of the ET 200SP energy meters by their numbers.</summary>
internal static class EnergyMeterVariables
{
    static readonly string[] Outer = ["L1-L2", "L2-L3", "L3-L1"], Phases = ["L1", "L2", "L3"];

    /// <summary>Variables of the three phases: first number, distance from phase to phase, name with the phase as {0}, unit.</summary>
    static readonly (int First, int Step, string Name, string Unit)[] OfPhases =
    [
        (1, 1, "Voltage {0}-N", "V"), (7, 1, "Current {0}", "A"), (10, 1, "Apparent power {0}", "VA"), (13, 1, "Active power {0}", "W"),
        (16, 1, "Reactive power Qn {0}", "var"), (19, 1, "Power factor {0}", ""), (22, 1, "Reactive power Qtot {0}", "var"),
        (61178, 20, "Phase angle {0}", "°"),
        (62120, 100, "Distortion of the voltage {0}", "%"), (62121, 100, "Distortion of the current {0}", "%"),
        (62122, 100, "Fundamental of the voltage {0}", "V"), (62123, 100, "Fundamental of the current {0}", "A"),
        (62124, 100, "Fundamental of the reactive power {0}", "var"), (62125, 100, "Fundamental of the apparent power {0}", "VA"),
        (62126, 100, "Fundamental of the active power {0}", "W"), (62127, 100, "Cos phi of the fundamental {0}", ""),
        (62130, 100, "Voltage {0}, value over 10 or 12 periods", "V"), (62131, 100, "Voltage {0}, value of a half period", "V"),
        (62132, 100, "Voltage {0}, instantaneous value", "V"), (62135, 100, "Current {0}, instantaneous value", "A"),
        (62133, 100, "Current {0}, value over 10 or 12 periods", "A"), (62134, 100, "Current {0}, value of a half period", "A"),
        (62136, 100, "Cos phi of the fundamental {0}, short format", ""),
        (62193, 100, "Diagnostics {0}", ""), (62194, 100, "Voltage dip {0}: value", "V"), (62195, 100, "Voltage swell {0}: value", "V"), (62196, 100, "Voltage {0}, peak", "V"),
        (62197, 100, "Current {0}, peak", "A"), (62198, 100, "Overcurrent {0}: value", "A"),
        (62199, 100, "Voltage dip {0}: duration", "ms"), (62200, 100, "Voltage swell {0}: duration", "ms"),
        (65500, 1, "Qualifier {0}", ""), (65505, 1, "Operating hours {0}", "h"),
    ];

    /// <summary>Variables of all phases together.</summary>
    static readonly (int Number, string Name, string Unit)[] Others =
    [
        (30, "Frequency", "Hz"), (31, "Mean voltage, phases to neutral", "V"), (32, "Mean voltage, phase to phase", "V"), (33, "Mean current of the phases", "A"),
        (34, "Active power, all phases", "W"), (35, "Reactive power Qn, all phases", "var"), (36, "Apparent power, all phases", "VA"), (37, "Power factor, all phases", ""),
        (38, "Reactive power Qtot, all phases", "var"), (166, "Mean power factor of the phases", ""),
        (61138, "Maximum: reactive power Qtot, all phases", "var"), (61139, "Minimum: reactive power Qtot, all phases", "var"),
        (61146, "Cos phi of the fundamental, all phases", ""), (61147, "Maximum: cos phi of the fundamental, all phases", ""), (61148, "Minimum: cos phi of the fundamental, all phases", ""),
        (61149, "Current of the neutral conductor", "A"), (61150, "Current of the neutral conductor, value over 10 or 12 periods", "A"),
        (61151, "Current of the neutral conductor, value of a half period", "A"), (61153, "Residual current", "A"),
        (61154, "Fundamental of the reactive power, all phases", "var"), (61155, "Maximum: fundamental of the reactive power, all phases", "var"),
        (61156, "Minimum: fundamental of the reactive power, all phases", "var"),
        (61157, "Unbalance of the voltages", "%"), (61158, "Unbalance of the currents", "%"), (61159, "Frequency, instantaneous value", "Hz"),
        (65496, "Qualifier of the power quality analysis", ""), (65497, "Time of the module", "s"), (65503, "Qualifier, all phases", ""),
        (65504, "Operating hours, all phases", "h"), (65508, "Overflows of the energy counters", ""), (65509, "Violated limits", ""),
    ];

    static readonly (string Name, string Unit)[] Energies =
    [
        ("Active energy, inflow", "Wh"), ("Active energy, outflow", "Wh"), ("Reactive energy, inflow", "varh"), ("Reactive energy, outflow", "varh"),
        ("Apparent energy", "VAh"), ("Active energy", "Wh"), ("Reactive energy", "varh"),
    ];

    /// <summary>First numbers of the seven energies: of all phases, and of L1 with 20 or 100 up to the next phase.</summary>
    static readonly int[] TotalEnergies = [200, 210, 220], PhaseEnergies = [61180, 61200, 61220, 62110, 62210, 62310], PhaseOverflows = [61190, 61210, 61230];

    static readonly Lazy<Dictionary<int, (string Name, string Unit)>> All = new(Build);

    /// <summary>
    /// Name and unit of a measured variable, null for an unknown number. The simple meters (last block of the article number 0BD0) count
    /// the unbalance and the energies differently.
    /// </summary>
    public static (string Name, string Unit)? Find(int number, bool simple)
    {
        if (simple)
        {
            if (number is 38 or 39) return (number == 38 ? "Unbalance of the voltages" : "Unbalance of the currents", "%");
            if (number is 62414 or (>= 62417 and <= 62420))
            {
                var (name, unit) = Energies[number == 62414 ? 4 : number - 62417];
                return (name + ", all phases", unit);
            }
            if (number is >= 62110 and < 62400 && (number / 100 % 10, number % 100) is var (phase, rest) && rest is 17 or 19)
                return ($"{(rest == 17 ? "Active" : "Reactive")} energy L{phase}", rest == 17 ? "Wh" : "varh");
        }
        return All.Value.TryGetValue(number, out var found) ? found : null;
    }

    /// <summary>The data type a measured variable has in the user data and in data records.</summary>
    public static string TypeOf(int number) => number switch
    {
        (>= 210 and <= 216) or (>= 61180 and <= 61186) or (>= 61200 and <= 61206) or (>= 61220 and <= 61226) => "LReal",
        (>= 61140 and <= 61144) or (>= 61190 and <= 61196) or (>= 61210 and <= 61216) or (>= 61230 and <= 61236) => "UInt",
        (>= 65500 and <= 65503) or 65508 or 65509 => "UInt",
        62193 or 62293 or 62393 or 65496 or (>= 65510 and <= 65525) => "UDInt",
        62136 or 62236 or 62336 => "SInt",
        65497 => "Date and time",
        _ => "Real",
    };

    /// <summary>The length of a data type in bytes.</summary>
    public static int SizeOf(string type) => type switch { "LReal" or "Date and time" => 8, "UInt" => 2, "SInt" => 1, _ => 4 };

    static readonly string[] Events =
    [
        "Voltage dip {0} occurred", "Voltage swell {0} occurred", "Voltage peak {0} occurred", "Current peak {0} occurred", "Overcurrent {0} occurred",
        "Voltage dip {0} present", "Voltage swell {0} present", "Overcurrent {0} present",
    ];

    /// <summary>What starts or stops a recording of measured values; null for an unknown number.</summary>
    public static string? Trigger(int number)
    {
        string? OfPhase(int n) => n switch // 1 to 16 for each phase
        {
            1 => "Voltage {0} valid", 2 => "Current {0} valid", 15 => "Quadrant {0}, low bit", 16 => "Quadrant {0}, high bit", _ => null,
        };
        string? Diagnosis(int n) => n switch // 1 to 32 for each phase
        {
            3 => "Voltage {0} too low", 4 => "Voltage {0} too high", 5 => "Overload {0}", 8 => "Overflow of calculated values {0}", 17 => "Parameter error {0}",
            18 => "No supply voltage {0}", 23 => "Lost hardware interrupt {0}", 27 => "Poor quality {0}", 32 => "Channel {0} not available for a time", _ => null,
        };
        var (text, phase) = number switch
        {
            0 => ("None", 0),
            <= 6 => ($"Harmonics analysis, status bit {number - 1}", 0),
            >= 9 and <= 32 => (Events[(number - 9) % 8], (number - 9) / 8),
            >= 33 and <= 80 => (OfPhase((number - 33) % 16 + 1), (number - 33) / 16),
            >= 81 and <= 86 => (OfPhase((number - 81) % 2 + 1), (number - 81) / 2),
            >= 87 and <= 92 => (OfPhase((number - 87) % 2 + 15), (number - 87) / 2),
            93 => ("Rotating field, low bit", 0),
            94 => ("Rotating field, high bit", 0),
            95 => ("Harmonics analysis running", 0),
            96 => ("Time synchronized", 0),
            >= 97 and <= 111 => ($"Overflow of the counter: {char.ToLowerInvariant(Energies[(number - 97) % 5].Name[0])}{Energies[(number - 97) % 5].Name[1..]} {{0}}", (number - 97) / 5),
            >= 113 and <= 128 => ($"Limit {number - 112} violated", 0),
            >= 129 and <= 224 => (Diagnosis((number - 129) % 32 + 1), (number - 129) / 32),
            >= 225 and <= 232 => ($"Output bit {number - 225} of the control data", 0),
            _ => (null, 0),
        };
        return text is null ? null : string.Format(text, Phases[phase]);
    }

    static Dictionary<int, (string Name, string Unit)> Build()
    {
        var all = new Dictionary<int, (string Name, string Unit)>();
        foreach (var (first, step, name, unit) in OfPhases)
            for (int p = 0; p < 3; p++) all[first + p * step] = (string.Format(name, Phases[p]), unit);
        foreach (var (number, name, unit) in Others) all[number] = (name, unit);
        for (int p = 0; p < 3; p++) all[4 + p] = ("Voltage " + Outer[p], "V");
        // the highest and the lowest values: 40 to 68 and 70 to 98 follow 1 to 21 and 30 to 37
        foreach (var (start, word) in new[] { (39, "Maximum: "), (69, "Minimum: ") })
        {
            for (int n = 1; n <= 21; n++) all[start + n] = Extreme(all[n]);
            int at = start + 22;
            foreach (int n in new[] { 30, 31, 32, 33, 34, 35, 36, 37 }) all[at++] = Extreme(all[n]);
            for (int p = 0; p < 3; p++)
            {
                int block = 62120 + p * 100, distance = start == 39 ? 30 : 50;
                for (int n = 0; n < 8; n++) all[block + distance + n] = Extreme(all[block + n]);
                all[block + distance + 10] = Extreme(all[22 + p]);
            }
            (string, string) Extreme((string Name, string Unit) v) => (word + char.ToLowerInvariant(v.Name[0]) + v.Name[1..], v.Unit);
        }
        for (int e = 0; e < Energies.Length; e++)
        {
            var (name, unit) = Energies[e];
            foreach (int first in TotalEnergies) all[first + e] = (name + ", all phases", unit);
            for (int i = 0; i < PhaseEnergies.Length; i++) all[PhaseEnergies[i] + e] = ($"{name} {Phases[i % 3]}", unit);
            for (int p = 0; p < 3; p++) all[PhaseOverflows[p] + e] = ($"Overflows of the counter: {char.ToLowerInvariant(name[0])}{name[1..]} {Phases[p]}", "");
            if (e < 5) all[61140 + e] = ($"Overflows of the counter: {char.ToLowerInvariant(name[0])}{name[1..]}, all phases", "");
        }
        for (int p = 0; p < 3; p++)
            for (int h = 0; h < 40; h++)
            {
                all[63000 + p * 400 + h * 2] = ($"Harmonic {h + 1} of the voltage {Phases[p]}", "V");
                all[63001 + p * 400 + h * 2] = ($"Harmonic {h + 1} of the current {Phases[p]}", "A");
            }
        for (int n = 1; n <= 16; n++) all[65509 + n] = ($"Number of violations of limit {n}", "");
        return all;
    }
}
