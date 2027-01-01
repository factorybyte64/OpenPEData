using System.Text.RegularExpressions;

namespace OpenPEData.Online.S7CommPlus.Hardware;

/// <summary>Texts and units of the settings of technology objects.</summary>
internal static class TechnologyTexts
{
    static readonly Dictionary<string, string> Units = new()
    {
        ["1004"] = "rad", ["1005"] = "°", ["1010"] = "m", ["1011"] = "km", ["1013"] = "mm", ["1014"] = "µm", ["1015"] = "nm", ["1018"] = "ft", ["1019"] = "in", ["1021"] = "mi",
        ["1054"] = "s", ["1056"] = "ms", ["1061"] = "m/s", ["1062"] = "mm/s", ["1063"] = "m/h", ["1082"] = "1/s", ["1083"] = "1/min", ["1086"] = "rad/s",
        ["1093"] = "ozf", ["1094"] = "lbf", ["1120"] = "N", ["1122"] = "kN", ["1126"] = "Nm", ["1128"] = "kNm",
        ["1521"] = "°/s", ["1522"] = "°/min", ["1523"] = "rad/min", ["1524"] = "mm/min", ["1525"] = "m/min", ["1526"] = "mm/h", ["1527"] = "km/min", ["1528"] = "1/h",
        ["1529"] = "lbf in", ["1530"] = "lbf ft", ["1531"] = "ozf in", ["1532"] = "ozf ft", ["1533"] = "pdl in", ["1534"] = "pdl ft", ["1535"] = "pdl",
        ["1536"] = "mm", ["1537"] = "°", ["1538"] = "mm/s", ["1539"] = "°/s",
    };

    // the units with six decimals
    static readonly string[] Fine = ["1536", "1537", "1538", "1539"];

    const string Homing = "0 Zero mark in the PROFIdrive telegram|1 Zero mark in the PROFIdrive telegram and proximity switch|2 Reference mark at a digital input";

    const string Adaption = "0 Values entered by hand|1 Values taken from the drive or encoder at runtime";

    const string Side = "FALSE Negative side|TRUE Positive side", Level = "FALSE Low|TRUE High";

    const string PidMode = "0 Inactive|1 Pretuning|2 Fine tuning|3 Automatic|4 Manual|5 Substitute output value|6 Measuring the travel time|7 Error monitoring|8 Substitute output value with error monitoring|10 Manual without end stop signals";

    const string TemperaturePretuning = "0 PID, Chien-Hrones-Reswick|1 PI, Chien-Hrones-Reswick|2 PID for temperature, Chien-Hrones-Reswick";

    const string FineTuning = "0 PID, automatic|1 PID, fast|2 PID, slow|3 PID, Ziegler-Nichols|4 PI, Ziegler-Nichols|5 P, Ziegler-Nichols";

    static readonly Dictionary<string, Dictionary<string, string>> Texts = new Dictionary<string, string>
    {
        ["Actor.Type"] = "0 Analog output|1 PROFIdrive telegram",
        ["Actor.DataAdaption"] = Adaption,
        ["Actor.MotorType"] = "0 Rotary motor|1 Linear motor",
        ["TorqueLimiting.LimitBase"] = "0 At the motor|1 At the load",
        ["TorqueLimiting.PositionBasedMonitorings"] = "0 Off|1 On",
        ["VirtualAxis.Mode"] = "0 Real axis|1 Virtual axis",
        ["Simulation.Mode"] = "0 Off|1 On",
        ["Sensor.Type"] = "0 Incremental|1 Absolute|2 Cyclic absolute",
        ["Sensor.System"] = "0 Linear encoder|1 Rotary encoder",
        ["Sensor.MountingMode"] = "0 At the motor shaft|1 At the load|2 External measuring system",
        ["Sensor.DataAdaption"] = Adaption,
        ["Sensor.ActualVelocityMode"] = "0 From the change of the position|1 From the speed value of the telegram",
        ["Sensor.Parameter.BehaviorGx_XIST1"] = "0 As many bits as the encoder resolution|1 32 bits",
        ["Sensor.Backlash.DirectionAbsoluteHoming"] = "0 Positive|1 Negative",
        ["Sensor.ActiveHoming.Mode"] = Homing,
        ["Sensor.ActiveHoming.Direction"] = "0 Positive|1 Negative",
        ["Sensor.PassiveHoming.Mode"] = Homing,
        ["Sensor.PassiveHoming.Direction"] = "0 Positive|1 Negative|2 Current direction",
        ["Extrapolation.Settings.SystemDefinedExtrapolation"] = "0 Off|1 On",
        ["Extrapolation.Settings.ExtrapolatedVelocityMode"] = "0 Filtered actual velocity|1 Derived from the extrapolated position",
        ["Properties.MotionType"] = "0 Linear|1 Rotary",
        ["PositionLimits_SW.LimitReachedBehavior"] = "0 Stop with maximum dynamics|1 Stop with current dynamics",
        ["PositionLimits_SW.LimitExceededBehavior"] = "0 Disable the axis|1 Emergency stop, axis stays enabled",
        ["PositionLimits_HW.Mode"] = "0 Cannot be passed|1 Can be passed",
        ["PositionLimits_HW.ApproachBehavior"] = "0 Disable the axis|1 Emergency stop, axis stays enabled",
        ["PositionControl.ControlDifferenceQuantization.Mode"] = "0 Off|1 As the encoder resolution|2 Direct value",
        ["Mode"] = PidMode,
        ["Config.Cascade.AntiWindUpMode"] = "0 Off|1 By the share of slaves in limitation|2 Hold while a slave is in limitation",
        ["IntegralResetMode"] = "0 Smooth|1 Delete|2 Hold|3 Preassign|4 As after a change of the setpoint",
        ["PIDSelfTune.SUT.TuneRule"] = "0 PID, Chien-Hrones-Reswick|1 PI, Chien-Hrones-Reswick",
        ["PIDSelfTune.SUT.TuneRuleHeat"] = TemperaturePretuning,
        ["PIDSelfTune.SUT.TuneRuleCool"] = TemperaturePretuning,
        ["PIDSelfTune.TIR.TuneRule"] = FineTuning,
        ["PIDSelfTune.TIR.TuneRuleHeat"] = FineTuning,
        ["PIDSelfTune.TIR.TuneRuleCool"] = FineTuning,
        ["PIDSelfTune.SUT.AdaptDelayTime"] = "0 Delay time kept|1 Delay time adapted to the setpoint",
        ["PIDSelfTune.SUT.CoolingMode"] = "0 Cooling instead of heating|1 Cooling added to heating|2 Decided during tuning",
        ["Parameter.OutputCamType"] = "0 By position|1 By time|2 Switching",
        ["Parameter.CamTrackType"] = "0 By position|1 By time",
        ["Parameter.PositionType"] = "0 Setpoint|1 Actual value",
        ["InterpolationSettings.InterpolationMode"] = "0 Straight lines|1 C-splines|2 B-splines",
        ["InterpolationSettings.BoundaryConditions"] = "0 None|1 Same slope at start and end",
        ["Interface.LogicOperation"] = "0 OR|1 AND",
        ["Config.Output.Heat.Select"] = "0 Value only|1 Value and pulse width|2 Value and analog output",
        ["Config.Output.Cool.Select"] = "0 Value only|1 Value and pulse width|2 Value and analog output",
        ["Sensor.ActiveHoming.SideInput"] = Side,
        ["Sensor.PassiveHoming.SideInput"] = Side,
        ["Sensor.ActiveHoming.SwitchLevel"] = Level,
        ["Sensor.PassiveHoming.SwitchLevel"] = Level,
        ["PositionLimits_HW.MinSwitchLevel"] = Level,
        ["PositionLimits_HW.MaxSwitchLevel"] = Level,
        ["Homing.ApproachDirection"] = "FALSE Positive|TRUE Negative",
    }.ToDictionary(t => t.Key, t => t.Value.Split('|').ToDictionary(v => v[..v.IndexOf(' ')], v => v[(v.IndexOf(' ') + 1)..]));

    // the quantity a setting has: v velocity, a acceleration, j jerk, l position, t time, c time in the unit of the object, m torque, f force, p percent
    static readonly (Regex Name, char Quantity)[] Quantities =
    [
        (Of(@"^Dynamic(Limits|Defaults)\.(Max|Min)?Velocity$"), 'v'),
        (Of(@"^Dynamic(Limits|Defaults)\.(Max|Min)?(Acceleration|Deceleration|EmergencyDeceleration)$|^DynamicDefaults\.EmergencyDeceleration$"), 'a'),
        (Of(@"^Dynamic(Limits|Defaults)\.(Max)?Jerk$"), 'j'),
        (Of(@"^TorqueLimiting\.LimitDefaults\.Torque$"), 'm'),
        (Of(@"^TorqueLimiting\.LimitDefaults\.Force$"), 'f'),
        (Of(@"^PositionLimits_SW\.(Min|Max)Position$|^Modulo\.(Length|StartValue)$|^Homing\.HomePosition$|^PositioningMonitoring\.Window$|^FollowingError\.(Min|Max)Value$|^Mechanics\.LeadScrew$|^Clamping\.|^Sensor\.ActiveHoming\.HomePositionOffset$|^Parameter\.(Hysteresis|ReferencePosition|CamTrackLength|Cam\.O(n|ff)Position)$"), 'l'),
        (Of(@"^PositioningMonitoring\.(ToleranceTime|MinDwellTime)$|^StandstillSignal\.MinDwellTime$"), 't'),
        (Of(@"^Parameter\.(O(n|ff)Compensation|Cam\.Duration)$"), 'c'),
        (Of(@"^Homing\.(Approach|Referencing)Velocity$|^StandstillSignal\.VelocityThreshold$|^FollowingError\.MinVelocity$"), 'v'),
        (Of(@"^Override\.Velocity$|^FollowingError\.WarningLevel$"), 'p'),
    ];

    static Regex Of(string pattern) => new(pattern, RegexOptions.CultureInvariant);

    /// <summary>The unit with this number; null when it is not known.</summary>
    public static string? Unit(string number) => Units.GetValueOrDefault(number);

    /// <summary>True for a unit with six decimals.</summary>
    public static bool IsFine(string number) => Fine.Contains(number);

    /// <summary>The text of a coded setting; null when the value is a number of its own.</summary>
    /// <param name="name">The name without the numbers of array elements.</param>
    public static string? Value(string name, string value)
    {
        if (name.StartsWith("Units.", StringComparison.Ordinal))
            return name.EndsWith("Factor", StringComparison.Ordinal) ? null : value == "0" ? "none" : Unit(value) is { } unit ? unit + (IsFine(value) ? " (six decimals)" : "") : null;
        return Texts.GetValueOrDefault(name)?.GetValueOrDefault(value);
    }

    /// <summary>The unit of a setting of a motion control object; empty when it has none or it is not certain.</summary>
    /// <param name="units">The units of the object.</param>
    public static string UnitOf(string name, IReadOnlyDictionary<string, string> units)
    {
        string U(string of, string suffix = "") => units.GetValueOrDefault(of) is { Length: > 0 } u ? u + suffix : "";
        foreach (var (pattern, quantity) in Quantities)
            if (pattern.IsMatch(name))
                return quantity switch
                {
                    'v' => U("VelocityUnit"), 'a' => Derived(U("VelocityUnit"), 1), 'j' => Derived(U("VelocityUnit"), 2), 'm' => U("TorqueUnit"), 'f' => U("ForceUnit"), 'l' => U("LengthUnit"), 'c' => U("TimeUnit"), 'p' => "%", _ => "s",
                };
        return "";
    }

    /// <summary>The unit of the acceleration or jerk: always per second, or per second squared, on top of the unit of the velocity.</summary>
    static string Derived(string velocity, int order) => velocity.Length == 0 ? ""
        : velocity.EndsWith("/s", StringComparison.Ordinal) ? velocity + (order == 1 ? "²" : "³") : $"{velocity}/s{(order == 1 ? "" : "²")}";
}
