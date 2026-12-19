using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Xml.Linq;

namespace OpenPEData.Online.S7CommPlus.Monitoring;

/// <summary>
/// Evaluates an SCL expression of the block body (BodyDescription XML) from known operand values. Used to show
/// temp variables, which live in registers and are never read from the CPU:
/// their value is computed from the values recorded for the other operands and shown as "(computed)".
/// Values are <see cref="bool"/>, <see cref="long"/> or <see cref="double"/>; anything that cannot be computed
/// (unknown operand, block call, function with memory such as RUNTIME, array index) yields null.
/// </summary>
internal static class SclExpression
{
    /// <param name="value">Value of an operand by its symbol id (SymVa SyId), or null when unknown.</param>
    public static object? Evaluate(XElement? expr, Func<string, object?> value)
    {
        if (expr is null) return null;
        try { return Eval(expr, value); }
        catch (Exception e) when (e is InvalidCastException or OverflowException or FormatException or DivideByZeroException) { return null; }
    }

    private static IEnumerable<XElement> Kids(XElement e, string name) => e.Elements().Where(x => x.Name.LocalName == name);

    private static object? Eval(XElement e, Func<string, object?> value)
    {
        string si = (string?)e.Attribute("SI") ?? "";
        var subs = Kids(e, "Expression").ToList();
        switch (si)
        {
            case "ExprPrimD":
            {
                if (Kids(e, "SymVa").FirstOrDefault() is { } v) return (string?)v.Attribute("SyId") is { } id ? value(id) : null;
                if (Kids(e, "FctCa").FirstOrDefault() is { } f) return Call(f, value);
                return null;
            }
            case "ExprDot":
            {
                // "DB".member / #struct.member: the value of the last member
                var last = e.Descendants().LastOrDefault(x => x.Name.LocalName == "SymVa");
                return (string?)last?.Attribute("SyId") is { } id ? value(id) : null;
            }
            case "ExprPrimC": return Const((string?)Kids(e, "Const").FirstOrDefault()?.Attribute("TE"));
            case "ExprPrimE": return subs.Count == 1 ? Eval(subs[0], value) : null;
            case "ExprUnaryN":
                return subs.Count == 1 && Eval(subs[0], value) is { } n ? n switch { bool nb => !nb, long l => ~l, _ => null } : null;
            case "ExprUnaryM":
                return subs.Count == 1 && Eval(subs[0], value) is { } m ? m switch { long l => -l, double d => -d, _ => null } : null;
        }
        if (subs.Count != 2) return null;
        string? op = e.Elements().Select(x => x.Name.LocalName).FirstOrDefault(n => n.StartsWith("Op", StringComparison.Ordinal) && n != "OpdAccess");
        object? a = Eval(subs[0], value), b = Eval(subs[1], value);
        if (op is "OpAND" or "OpOR" or "OpXOR")
        {
            if (a is bool x && b is bool y) return op == "OpAND" ? x && y : op == "OpOR" ? x || y : x ^ y;
            // short-circuit results that do not need the unknown side
            if (op == "OpAND" && (a is false || b is false)) return false;
            if (op == "OpOR" && (a is true || b is true)) return true;
            if (a is long la && b is long lb) return op == "OpAND" ? la & lb : op == "OpOR" ? la | lb : la ^ lb;
            return null;
        }
        if (a is null || b is null) return null;
        if (op is "OpL" or "OpG" or "OpLE" or "OpGE" or "OpE" or "OpNE")
        {
            if (a is bool ba && b is bool bb) return op == "OpE" ? ba == bb : op == "OpNE" ? ba != bb : null;
            double da = Num(a), db = Num(b);
            return op switch { "OpL" => da < db, "OpG" => da > db, "OpLE" => da <= db, "OpGE" => da >= db, "OpE" => da == db, _ => da != db };
        }
        if (a is long ia && b is long ib)
            return op switch
            {
                "OpPl" => ia + ib, "OpMi" => ia - ib, "OpMu" => ia * ib,
                "OpDi" => ib == 0 ? null : ia / ib, "OpMOD" => ib == 0 ? null : ia % ib, _ => null,
            };
        double fa = Num(a), fb = Num(b);
        return op switch { "OpPl" => fa + fb, "OpMi" => fa - fb, "OpMu" => fa * fb, "OpDi" => fa / fb, _ => null };
    }

    private static double Num(object o) => o switch { long l => l, double d => d, bool b => b ? 1 : 0, _ => throw new InvalidCastException() };

    private static object? Const(string? te)
    {
        if (te is null) return null;
        string t = te.Replace("_", "");
        if (t.Equals("TRUE", StringComparison.OrdinalIgnoreCase)) return true;
        if (t.Equals("FALSE", StringComparison.OrdinalIgnoreCase)) return false;
        if (long.TryParse(t, NumberStyles.Integer, CultureInfo.InvariantCulture, out long l)) return l;
        if (t.StartsWith("16#", StringComparison.Ordinal) && long.TryParse(t[3..], NumberStyles.HexNumber, CultureInfo.InvariantCulture, out long h)) return h;
        if (double.TryParse(t, NumberStyles.Float, CultureInfo.InvariantCulture, out double d)) return d;
        return null;   // T#…, strings, typed constants: not computed
    }

    /// <summary>System functions without memory; a block call (FB/FC) or anything else is not computed.</summary>
    private static object? Call(XElement fctCa, Func<string, object?> value)
    {
        var sub = Kids(fctCa, "Sub").FirstOrDefault();
        if ((string?)sub?.Attribute("SI") != "Instruction") return null;
        string name = ((string?)sub.Attribute("ODN") ?? "").ToUpperInvariant();
        var args = fctCa.Descendants().Where(x => x.Name.LocalName == "Param")
            .Select(p => Kids(p, "Expression").FirstOrDefault()).Select(x => x is null ? null : Eval(x, value)).ToList();
        if (args.Count == 0 || args.Any(a => a is null)) return null;
        double x0 = Num(args[0]!);
        switch (name)
        {
            case "SIN": return Math.Sin(x0);
            case "COS": return Math.Cos(x0);
            case "TAN": return Math.Tan(x0);
            case "ASIN": return Math.Asin(x0);
            case "ACOS": return Math.Acos(x0);
            case "ATAN": return Math.Atan(x0);
            case "SQRT": return Math.Sqrt(x0);
            case "SQR": return args[0] is long sl ? sl * sl : x0 * x0;
            case "LN": return Math.Log(x0);
            case "EXP": return Math.Exp(x0);
            case "ABS": return args[0] is long al ? Math.Abs(al) : Math.Abs(x0);
            case "FRAC": return x0 - Math.Truncate(x0);
            case "TRUNC": return (long)Math.Truncate(x0);
            case "ROUND": return (long)Math.Round(x0, MidpointRounding.ToEven);
            case "CEIL": return (long)Math.Ceiling(x0);
            case "FLOOR": return (long)Math.Floor(x0);
            case "MIN" when args.Count == 2: return args.All(a => a is long) ? Math.Min((long)args[0]!, (long)args[1]!) : Math.Min(x0, Num(args[1]!));
            case "MAX" when args.Count == 2: return args.All(a => a is long) ? Math.Max((long)args[0]!, (long)args[1]!) : Math.Max(x0, Num(args[1]!));
        }
        // conversions <SRC>_TO_<DST>: to a floating type → double, to an integer type → rounded like the CPU, to Bool
        int k = name.IndexOf("_TO_", StringComparison.Ordinal);
        if (k > 0 && args.Count == 1)
        {
            string dst = name[(k + 4)..];
            if (dst is "REAL" or "LREAL") return x0;
            if (dst == "BOOL") return x0 != 0;
            if (dst is "SINT" or "INT" or "DINT" or "LINT" or "USINT" or "UINT" or "UDINT" or "ULINT" or "BYTE" or "WORD" or "DWORD")
                return args[0] is long l ? l : (long)Math.Round(x0, MidpointRounding.ToEven);
        }
        return null;   // RUNTIME, timers, strings, block calls …: not computed
    }

    /// <summary>A measured operand value as a number or Bool for <see cref="Evaluate"/>.</summary>
    public static object? Decode(BlockOperand o, OperandValue v)
    {
        if (!v.IsValid) return null;
        if (o.IsBool) return v.AsBool;
        return o.TypeName switch
        {
            "Real" when v.Raw.Length == 4 => (double)BitConverter.Int32BitsToSingle((int)v.AsSigned!.Value),
            "LReal" when v.Raw.Length == 8 => BitConverter.Int64BitsToDouble(v.AsSigned!.Value),
            "USInt" or "Byte" => (long)((ulong)(v.AsSigned ?? 0) & 0xFF),
            "UInt" or "Word" or "HW_ANY" or "CONN_OUC" => (long)((ulong)(v.AsSigned ?? 0) & 0xFFFF),
            "UDInt" or "DWord" => (long)((ulong)(v.AsSigned ?? 0) & 0xFFFFFFFF),
            "SInt" or "Int" or "DInt" or "LInt" or "Time" => v.AsSigned,
            _ => null,
        };
    }

    /// <summary>Text of a computed value, cast to the operand's type.</summary>
    public static string Format(BlockOperand o, object value)
    {
        string t = o.TypeName;
        return value switch
        {
            bool b => b ? "TRUE" : "FALSE",
            double d when t is "Real" => ((float)d).ToString(CultureInfo.InvariantCulture),
            double d when t is "LReal" => d.ToString(CultureInfo.InvariantCulture),
            double d => ((long)Math.Round(d, MidpointRounding.ToEven)).ToString(CultureInfo.InvariantCulture),
            long l when t is "Real" or "LReal" => ((double)l).ToString(CultureInfo.InvariantCulture),
            long l when t == "Time" => $"T#{l}MS",
            long l => l.ToString(CultureInfo.InvariantCulture),
            _ => value.ToString() ?? "?",
        };
    }
}
