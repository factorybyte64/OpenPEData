using System.Buffers.Binary;
using System.Globalization;
using System.Text;
using OpenPEData.Online.S7CommPlus.Protocol;

namespace OpenPEData.Online.S7CommPlus.Hardware;

/// <summary>The certificate manager of the CPU: where its services take their certificates from, and the store of each service.</summary>
internal static class CertificateStores
{
    public const uint Root = 0x2C, StoreClass = 8615, Name = 233, Service = 8619, StoreName = 8625, ApplicationUri = 8618;

    const string Group = "Certificate manager";

    /// <summary>The stores with the number of their service, their name and the application URI.</summary>
    public static List<HardwareParameter> Read(IEnumerable<PObject> objects)
    {
        var result = new List<HardwareParameter>();
        foreach (var o in objects.SelectMany(WithChildren).Where(o => o.ClassId == StoreClass).OrderBy(o => o.Number(Service)))
        {
            string service = o.Number(Service)?.ToString(CultureInfo.InvariantCulture) ?? "", name = Encoding.UTF8.GetString(o.Bytes(StoreName));
            var uris = o.SparseBytes(ApplicationUri).Select(u => Uri(u.Data)).ToList();
            string value = uris.Count == 0 ? name : $"{name}, application URI {string.Join(", ", uris.Select(u => u ?? PlainTextGaps.Mark))}";
            result.Add(new(Group, $"Certificate store {service}", value, "", $"CertificateStore[{service}]", value));
        }
        return result;
    }

    /// <summary>
    /// The CPU with the source of the certificates of its services. It has no value of its own: certificates provided at runtime and GDS push only exist together.
    /// </summary>
    public static HardwareModule WithUsage(HardwareModule cpu)
    {
        int at = cpu.Parameters.ToList().FindIndex(p => p.Id == "CertificateExpirationEventActivated");
        if (at < 0) return cpu;
        bool runtime = cpu.WithSubmodules().SelectMany(m => m.Parameters).Any(p => p is { Id: "OpcUaServerGDSPushActive", RawValue: "True" });
        List<HardwareParameter> parameters = [.. cpu.Parameters];
        parameters.Insert(at, new(Group, ParameterTexts.Name("CertificateUsage"), runtime ? "Provided at runtime" : "Configured in the project", "", "CertificateUsage", runtime ? "Runtime" : "TIAPortal"));
        return cpu with { Parameters = parameters };
    }

    static IEnumerable<PObject> WithChildren(PObject o) => o.Children.SelectMany(WithChildren).Prepend(o);

    /// <summary>The text behind a header of type, length and number.</summary>
    static string? Uri(byte[] data) =>
        data.Length > 6 && data[0] == 1 && data[1] == 0 && BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(2)) == data.Length - 4 ? Encoding.UTF8.GetString(data.AsSpan(6)).TrimEnd('\0') : null;
}
