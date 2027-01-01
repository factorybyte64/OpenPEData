using System.Buffers.Binary;
using OpenPEData.Online.S7CommPlus.Protocol;

namespace OpenPEData.Online.S7CommPlus.Hardware;

/// <summary>Decodes the hardware configuration a project holds for loading: the same object trees the CPU delivers.</summary>
internal static class LoadDataReader
{
    /// <summary>Number of the certificate of the web server at the CPU, and the record of the OPC UA server that begins with the number of its certificate.</summary>
    const uint WebServerCertificate = 7988, OpcUaSecurity = 1;

    /// <summary>A certificate in the store of the CPU and its text in PEM notation. The private key beside it is never read.</summary>
    const uint CertificateClass = 4713, CertificateText = 4709;

    public static HardwareConfiguration Read(HardwareLoadData data, string? descriptions)
    {
        ArgumentNullException.ThrowIfNull(data);
        if (!data.IsCompiled) throw new InvalidOperationException($"The project holds no compiled hardware configuration for {data.Cpu}: compile the hardware in TIA Portal and save the project.");
        var missing = new List<string>();
        var hardware = Objects(data.Hardware, "the hardware configuration");
        var certificates = Objects(data.Certificates, "the certificates");
        var configuration = HardwareReader.Read(hardware, Objects(data.Connections, "the connections"), Objects(data.Routing, "the routing table"),
            descriptions is null ? GsdCatalog.Of(data.Descriptions) : GsdCatalog.Load(descriptions), missing, CommunicationCertificate(certificates));
        var syslog = Objects(data.Syslog, "the syslog settings");
        configuration = TextLanguages.WithCpuSettings(configuration,
            SyslogSettings.Read(syslog, certificates));
        configuration = FailsafeRecords.WithBlockNames(configuration, n => data.DataBlocks.GetValueOrDefault(n));
        byte[]? web = Certificate(certificates, hardware.SelectMany(All).Select(o => o.Number(WebServerCertificate)).FirstOrDefault(n => n is > 0));
        byte[]? opcUa = Certificate(certificates, OpcUaCertificate(hardware));
        return configuration with
        {
            Modules = [.. configuration.Modules.Select(m => WithoutAccessControl(SettingRecords.WithCertificates(m, web, opcUa)))],
            TechnologyObjects = [.. data.TechnologyBlocks.Select(b => TechnologyObjects.WithModules(new HardwareTechnologyObject
            {
                Number = b.Number, Name = b.Name, TypeName = b.TypeName, AssignedObjects = b.AssignedObjects,
                // a unit that is not known has the start value 0
                Parameters = TechnologyObjects.Settings(b.TypeName, [.. b.Variables.Where(v => !TechnologyObjects.IsUnit(v.Name) || v.Value != "0")]),
            }, configuration))],
        };

        List<PObject> Objects(IReadOnlyList<byte[]> trees, string what)
        {
            var result = new List<PObject>();
            foreach (byte[] tree in trees)
            {
                try
                {
                    var reader = new S7Reader(tree);
                    while (reader.Remaining > 0 && tree[reader.Pos] == 0xA1) result.Add(PObject.Decode(reader));
                }
                catch (Exception e) when (e is IOException or IndexOutOfRangeException or ArgumentException or FormatException or OverflowException or NotSupportedException)
                {
                    throw new InvalidDataException($"The load data of {data.Cpu} cannot be decoded: {what}.", e);
                }
            }
            if (result.Any(o => o.Incomplete)) throw new InvalidDataException($"The load data of {data.Cpu} is not complete: {what}.");
            return result;
        }
    }

    static IEnumerable<PObject> All(PObject o) => o.Children.SelectMany(All).Prepend(o);

    static long? OpcUaCertificate(List<PObject> hardware) => hardware.SelectMany(All).SelectMany(o => o.SparseBytes(HardwareIds.OpcUaSettings))
        .Where(s => s.Key == OpcUaSecurity && s.Data.Length >= 12).Select(s => (long?)BinaryPrimitives.ReadUInt32BigEndian(s.Data.AsSpan(8))).FirstOrDefault();

    /// <summary>
    /// The users and roles of the CPU are not in its load data. Where the access level depends on them, the access control is shown as not in plain
    /// text, as the level is.
    /// </summary>
    internal static HardwareModule WithoutAccessControl(HardwareModule m) =>
        m.WithSubmodules().Any(s => s.Parameters.Any(p => p.Id == "PlcProtectionAccessLevel" && p.Value == PlainTextGaps.Mark))
        && !m.WithSubmodules().Any(s => s.Parameters.Any(p => p.Id == "PlcAccessControlConfiguration"))
            ? m with { Parameters = [.. m.Parameters, new("Access control", ParameterTexts.Name("PlcAccessControlConfiguration"), PlainTextGaps.Mark, "", "PlcAccessControlConfiguration", PlainTextGaps.Mark)] }
            : m;

    /// <summary>The configuration does not hold the number of the certificate for the secure communication: it is known by the name TIA Portal gives it.</summary>
    static byte[]? CommunicationCertificate(List<PObject> store)
    {
        var found = store.SelectMany(All).Where(o => o.ClassId == CertificateClass && o.Text(SyslogSettings.CertificateName).Contains("/Communication-", StringComparison.Ordinal)).ToList();
        return found.Count == 1 ? Encoded(found[0]) : null;
    }

    static byte[]? Certificate(List<PObject> store, long? number) => number is > 0
        && store.SelectMany(All).FirstOrDefault(o => o.ClassId == CertificateClass && o.Number(SyslogSettings.CertificateNumber) == number) is { } found ? Encoded(found) : null;

    static byte[]? Encoded(PObject certificate)
    {
        byte[] data = certificate.Bytes(CertificateText);
        int start = data.AsSpan().IndexOf("-----BEGIN CERTIFICATE"u8);
        return start < 0 ? null : data[start..];
    }
}
