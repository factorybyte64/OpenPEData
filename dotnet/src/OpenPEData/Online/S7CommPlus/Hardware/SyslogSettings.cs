using System.Globalization;
using System.Text;
using OpenPEData.Online.S7CommPlus.Protocol;

namespace OpenPEData.Online.S7CommPlus.Hardware;

/// <summary>The transfer of the messages of the CPU to a syslog server; it has an object of its own beside the hardware configuration.</summary>
internal static class SyslogSettings
{
    public const uint Root = 0x93, ServerClass = 8519, Active = 8535, Server = 8540, Address = 8553, Port = 8555, Transport = 8556, ClientCertificate = 8528, TrustedCertificates = 8529;

    /// <summary>The certificates of the CPU: name, number and public part of each. The private keys are never requested.</summary>
    public const uint CertificateRoot = 0x73, CertificateName = 233, CertificateNumber = 4715, CertificateEncoded = 4709;

    const long Tls = 2;

    const string Group = "Syslog";

    /// <summary>The settings; empty for a CPU without syslog. Server, transport protocol and certificates are shown when the transfer is switched on.</summary>
    public static List<HardwareParameter> Read(IEnumerable<PObject> objects, IEnumerable<PObject>? certificates = null)
    {
        var names = Names(certificates ?? []);
        var result = new List<HardwareParameter>();
        foreach (var o in objects)
        {
            if (o.Number(Active) is not { } active) continue;
            result.Add(ParameterTexts.Create(Group, "SyslogActive", active != 0 ? "True" : "False"));
            if (active == 0) continue;
            foreach (var server in o.Children.Where(c => c.ClassId == ServerClass))
            {
                result.Add(ParameterTexts.Create(Group, "SyslogServerAddress", Encoding.ASCII.GetString(server.MemberBytes(Server, Address))));
                if (server.Member(Server, Port) is { } port) result.Add(ParameterTexts.Create(Group, "SyslogServerPort", port.ToString(CultureInfo.InvariantCulture)));
                if (server.Member(Server, Transport) is { } transport) result.Add(ParameterTexts.Create(Group, "SyslogTransport", transport.ToString(CultureInfo.InvariantCulture)));
                if (server.Member(Server, Transport) is not Tls) continue;
                // the CPU proves its identity when it has a certificate for this
                long client = server.Member(Server, ClientCertificate) ?? 0;
                result.Add(ParameterTexts.Create(Group, "SyslogClientAuthentication", client > 0 ? "True" : "False"));
                if (client > 0) Add("SysLogClientCertificateId", [client]);
                Add("SysLogTrustedCertificateIds", Trusted(server));
            }
        }
        return result;

        void Add(string id, List<long> numbers) => result.Add(new(Group, ParameterTexts.Name(id),
            numbers.Count == 0 ? "None" : string.Join(", ", numbers.Select(n => names.GetValueOrDefault(n, $"Certificate {n}"))), "", id, string.Join(',', numbers)));
    }

    static List<long> Trusted(PObject server) =>
        server.Attributes.TryGetValue(Server, out var v) && v.Members is { } m && m.TryGetValue(TrustedCertificates, out var list) && list.Items is { } items
            ? [.. items.Select(i => Convert.ToInt64(i, CultureInfo.InvariantCulture))] : [];

    /// <summary>The certificates the CPU holds: common name and end of the validity of each.</summary>
    public static List<HardwareParameter> Certificates(IEnumerable<PObject> certificates)
    {
        const string Start = "-----BEGIN CERTIFICATE-----";
        var result = new List<HardwareParameter>();
        foreach (var (number, o) in Stored(certificates).OrderBy(c => c.Key))
        {
            byte[] encoded = o.Bytes(CertificateEncoded);
            int start = encoded.AsSpan().IndexOf(Encoding.ASCII.GetBytes(Start));
            string value = start >= 0 && SettingRecords.Certificate(encoded[start..]) is { } read ? read.Value : $"{o.Text(CertificateName)}, validity {PlainTextGaps.Mark}";
            result.Add(new("Certificates", $"Certificate {number}", value, "", $"Certificate[{number}]", value));
        }
        return result;
    }

    internal static Dictionary<long, string> Names(IEnumerable<PObject> certificates) => Stored(certificates).ToDictionary(c => c.Key, c => c.Value.Text(CertificateName));

    static Dictionary<long, PObject> Stored(IEnumerable<PObject> certificates)
    {
        var stored = new Dictionary<long, PObject>();
        var open = new Stack<PObject>(certificates);
        while (open.TryPop(out var o))
        {
            if (o.Number(CertificateNumber) is { } number) stored[number] = o;
            foreach (var child in o.Children) open.Push(child);
        }
        return stored;
    }
}
