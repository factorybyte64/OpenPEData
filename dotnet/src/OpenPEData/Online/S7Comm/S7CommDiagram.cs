using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using OpenPEData.Graphics;

namespace OpenPEData.Online.S7Comm;

/// <summary>Drawings of a station read from the CPU: the hardware as HW Config shows it (rack table, DP master systems
/// and PROFINET IO systems with their stations) and the networks (the CPU with its interfaces on their subnets and the
/// stations on them).</summary>
public static class S7CommDiagram
{
    const double FontSize = 12;
    const double CharWidth = 6.6;
    const double Row = 18;
    static readonly SceneFont Font = new("Segoe UI, Arial, DejaVu Sans, sans-serif", FontSize);
    static readonly SceneFont Bold = Font with { Weight = 700 };
    static readonly Paint Ink = new SolidPaint(new ArgbColor(255, 0x20, 0x20, 0x20));
    static readonly Paint Grey = new SolidPaint(new ArgbColor(255, 0x70, 0x70, 0x70));
    static readonly Paint Face = new SolidPaint(new ArgbColor(255, 0xF4, 0xF6, 0xF9));
    static readonly Paint Head = new SolidPaint(new ArgbColor(255, 0xDD, 0xE3, 0xEC));
    static readonly Paint White = new SolidPaint(new ArgbColor(255, 0xFF, 0xFF, 0xFF));
    static readonly Stroke Pen = new(new SolidPaint(new ArgbColor(255, 0x50, 0x50, 0x50)), 1);
    static readonly Paint Ok = new SolidPaint(new ArgbColor(255, 0x1E, 0x9E, 0x3A));
    static readonly Paint Bad = new SolidPaint(new ArgbColor(255, 0xD0, 0x2B, 0x2B));
    static readonly Paint Unknown = new SolidPaint(new ArgbColor(255, 0xB0, 0xB0, 0xB0));
    static readonly ArgbColor Profibus = new(255, 0x6A, 0x2C, 0x91);
    static readonly ArgbColor Ethernet = new(255, 0x1E, 0x8C, 0x3A);

    static readonly (string Title, double Width)[] Columns =
        [("Slot", 52), ("Module", 210), ("Type", 70), ("I address", 90), ("Q address", 90), ("Diagnostics", 80), ("State", 90)];

    /// <summary>The hardware of the station as HW Config shows it: each rack as a table of its slots (slot, module, type
    /// code, input and output addresses, diagnostic address, state), below it the DP master systems and PROFINET IO
    /// systems as a line from the master interface with a box for each station and its number.</summary>
    public static SceneDrawing DrawHardware(S7CommStation station)
    {
        ArgumentNullException.ThrowIfNull(station);
        const double margin = 10;
        var nodes = new List<SceneNode>();
        double tableWidth = Columns.Sum(c => c.Width);
        double y = margin;
        foreach (var rack in station.Racks)
        {
            nodes.Add(Text($"({rack.Number}) Rack", margin, y + 13, Bold));
            y += Row + 2;
            nodes.Add(Box(margin, y, tableWidth, Row, Head));
            double x = margin;
            foreach (var (title, width) in Columns)
            {
                nodes.Add(Text(title, x + 4, y + 13, Bold));
                x += width;
            }
            y += Row;
            foreach (var m in rack.Modules)
            {
                nodes.Add(ModuleRow(m, margin, y, m.SubSlot == 0 ? White : Face));
                y += Row;
            }
            nodes.Add(new ScenePath(Rect(margin, y - Row * (rack.Modules.Count + 1), tableWidth, Row * (rack.Modules.Count + 1))) { Stroke = Pen });
            y += 16;
        }

        foreach (var system in station.Subsystems)
        {
            var color = new SolidPaint(system.Kind == "PROFINET IO" ? Ethernet : Profibus);
            nodes.Add(Text($"{system.Name}" + (system.Master.Length > 0 ? $"  master {system.Master}" : ""), margin, y + 13, Bold));
            y += Row + 6;
            double lineY = y;
            const double boxWidth = 150, gap = 16;
            double right = margin + Math.Max(tableWidth, system.Stations.Count * (boxWidth + gap));
            nodes.Add(new ScenePath(F($"M {margin} {lineY} H {right}")) { Stroke = new Stroke(color, 3) });
            double bx = margin + 20;
            double tallest = 0;
            foreach (var d in system.Stations)
            {
                var lines = new List<string> { d.Name.Length > 0 ? $"({d.Number}) {d.Name}" : $"({d.Number})" };
                if (d.IpAddress.Length > 0) lines.Add(d.IpAddress);
                if (d.DiagnosticAddress is { } da) lines.Add($"diagnostics {da}");
                double h = 10 + lines.Count * 16;
                nodes.Add(new ScenePath(F($"M {bx + boxWidth / 2} {lineY} V {lineY + 14}")) { Stroke = new Stroke(color, 2) });
                var group = new List<SceneNode>
                {
                    Box(bx, lineY + 14, boxWidth, h, Face),
                    StateDot(d.State, bx + boxWidth - 9, lineY + 23),
                };
                for (int i = 0; i < lines.Count; i++)
                    group.Add(Text(Fit(lines[i], boxWidth - 22), bx + 6, lineY + 28 + i * 16, i == 0 ? Bold : Font));
                nodes.Add(new SceneGroup
                {
                    Children = group,
                    Name = $"{system.Kind} {system.Number} station {d.Number}",
                    Title = string.Join("\n", lines) + (d.State.Length > 0 ? "\n" + d.State : ""),
                    Area = new SceneRect(bx, lineY + 14, boxWidth, h),
                });
                tallest = Math.Max(tallest, h);
                bx += boxWidth + gap;
            }
            y = lineY + 14 + tallest + 10;
            // modules of the DP slaves as tables below the line
            foreach (var d in system.Stations.Where(d => d.Modules.Count > 0))
            {
                nodes.Add(Text($"({d.Number})" + (d.Name.Length > 0 ? " " + d.Name : ""), margin, y + 13, Bold));
                y += Row + 2;
                foreach (var m in d.Modules)
                {
                    nodes.Add(ModuleRow(m, margin, y, White));
                    y += Row;
                }
                nodes.Add(new ScenePath(Rect(margin, y - Row * d.Modules.Count, tableWidth, Row * d.Modules.Count)) { Stroke = Pen });
                y += 10;
            }
            y += 6;
        }
        double widthAll = margin * 2 + Math.Max(tableWidth, station.Subsystems.Select(s => s.Stations.Count * 166.0 + 20).DefaultIfEmpty(0).Max());
        return new SceneDrawing(Math.Ceiling(widthAll), Math.Ceiling(y + margin), new SceneGroup { Children = nodes });
    }

    /// <summary>The networks of the station: the CPU with its interfaces, a line for each subnet (PROFIBUS, Industrial
    /// Ethernet) with the address of the interface, and the DP slaves and IO devices on it. Null when the CPU told no
    /// interface address.</summary>
    public static SceneDrawing? DrawNetwork(S7CommStation station)
    {
        ArgumentNullException.ThrowIfNull(station);
        var nets = station.Interfaces.Where(i => i.Kind.Length > 0).ToList();
        if (nets.Count == 0) return null;
        const double margin = 10, top = 10, pitch = 120;
        var nodes = new List<SceneNode>();
        string name = station.Status.StationName ?? station.Status.ModuleName ?? "CPU";
        double cpuWidth = Math.Max(140, nets.Count * 110);
        nodes.Add(Box(margin, top, cpuWidth, 44, Face));
        nodes.Add(Text(Fit(name, cpuWidth - 10), margin + cpuWidth / 2, top + 17, Bold, TextAnchor.Middle));
        double right = margin + cpuWidth;
        double lineY = top + 44 + 34;
        for (int n = 0; n < nets.Count; n++)
        {
            var i = nets[n];
            var color = new SolidPaint(i.Kind == "PROFIBUS" ? Profibus : Ethernet);
            double ix = margin + (n + 0.5) * cpuWidth / nets.Count;
            nodes.Add(Text(i.Position, ix, top + 36, Font, TextAnchor.Middle));
            var subsystem = station.Subsystems.FirstOrDefault(s => s.Master.EndsWith(i.Position, StringComparison.Ordinal));
            var devices = subsystem?.Stations ?? [];
            double first = margin + cpuWidth + 30;
            double lineRight = Math.Max(first + 200, first + devices.Count * pitch);
            right = Math.Max(right, lineRight);
            nodes.Add(new ScenePath(F($"M {margin} {lineY} H {lineRight}")) { Stroke = new Stroke(color, 4) });
            nodes.Add(new ScenePath(F($"M {ix} {top + 44} V {lineY}")) { Stroke = new Stroke(color, 2) });
            string address = i.Kind == "PROFIBUS" ? i.Address?.ToString(CultureInfo.InvariantCulture) ?? "" : i.IpAddress;
            string label = i.Kind + (i.BaudRate.Length > 0 ? ", " + i.BaudRate : i.SubnetMask.Length > 0 ? ", " + i.SubnetMask : "");
            nodes.Add(Text(label, first, lineY - 6, Font) with { Fill = color });
            if (address.Length > 0)
                nodes.Add(Text(address, ix + 5, lineY - 6 - 14, Font));
            double dx = first;
            foreach (var d in devices)
            {
                nodes.Add(new ScenePath(F($"M {dx + 50} {lineY} V {lineY + 16}")) { Stroke = new Stroke(color, 2) });
                nodes.Add(Box(dx, lineY + 16, 100, 34, Face));
                nodes.Add(Text(Fit(d.Name.Length > 0 ? d.Name : $"Station {d.Number}", 92), dx + 50, lineY + 30, Font, TextAnchor.Middle));
                nodes.Add(Text(d.IpAddress.Length > 0 ? d.IpAddress : d.Number.ToString(CultureInfo.InvariantCulture), dx + 50, lineY + 45, Font, TextAnchor.Middle) with { Fill = Grey });
                dx += pitch;
            }
            lineY += devices.Count > 0 ? 80 : 44;
        }
        return new SceneDrawing(Math.Ceiling(right + margin), Math.Ceiling(lineY - 20 + margin), new SceneGroup { Children = nodes });
    }

    static SceneGroup ModuleRow(S7CommStationModule m, double x0, double y, Paint fill)
    {
        string[] cells =
        [
            m.Position,
            m.Kind,
            m.TypeCode is { } t ? "16#" + t.ToString("X4", CultureInfo.InvariantCulture) : "",
            m.Inputs?.ToString() ?? "",
            m.Outputs?.ToString() ?? "",
            m.DiagnosticAddress?.ToString(CultureInfo.InvariantCulture) ?? "",
            m.State,
        ];
        var children = new List<SceneNode> { Box(x0, y, Columns.Sum(c => c.Width), Row, fill) };
        double x = x0;
        for (int i = 0; i < cells.Length; i++)
        {
            double w = Columns[i].Width;
            if (i == cells.Length - 1 && m.State.Length > 0)
            {
                children.Add(StateDot(m.State, x + 9, y + Row / 2));
                children.Add(Text(Fit(cells[i], w - 22), x + 18, y + 13, Font));
            }
            else
                children.Add(Text(Fit(cells[i], w - 8), x + 4, y + 13, i == 1 && m.SubSlot > 0 ? Font with { Italic = true } : Font));
            x += w;
        }
        return new SceneGroup
        {
            Children = children,
            Name = "slot " + m.Position,
            Title = $"{m.Position}  {m.Kind}" + (m.Source.Length > 0 ? $"\nsource: {m.Source}" : ""),
            Area = new SceneRect(x0, y, Columns.Sum(c => c.Width), Row),
        };
    }

    static ScenePath StateDot(string state, double cx, double cy) =>
        new(F($"M {cx - 4} {cy} a 4 4 0 1 0 8 0 a 4 4 0 1 0 -8 0 Z"))
        {
            Fill = state switch { "OK" => Ok, "" => Unknown, _ => Bad },
        };

    static ScenePath Box(double x, double y, double w, double h, Paint fill) => new(Rect(x, y, w, h)) { Fill = fill, Stroke = Pen };

    static string Rect(double x, double y, double w, double h) => F($"M {x} {y} H {x + w} V {y + h} H {x} Z");

    static SceneText Text(string text, double x, double y, SceneFont font, TextAnchor anchor = TextAnchor.Start) =>
        new(text, x, y, font) { Fill = Ink, Anchor = anchor, Width = text.Length * CharWidth };

    static string Fit(string text, double width)
    {
        int max = Math.Max(1, (int)(width / CharWidth));
        return text.Length <= max ? text : text[..Math.Max(1, max - 1)] + "…";
    }

    static string F(FormattableString s) => s.ToString(CultureInfo.InvariantCulture);
}
