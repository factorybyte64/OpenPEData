using OpenPEData.Online.S7CommPlus.Blocks;
using OpenPEData.Online.S7CommPlus.Hardware;
using OpenPEData.Online.S7CommPlus.Protocol;
using OpenPEData.Online.S7CommPlus.Transport;

namespace OpenPEData.Online.S7CommPlus;

public sealed partial class S7CommPlusConnection
{
    /// <summary>
    /// Reads the hardware configuration the CPU holds: modules, PROFINET IO and DP master systems with their devices,
    /// addresses, parameters, subnets, topology, connections and routes. The access level "read access" delivers everything,
    /// "HMI access" names and order numbers only (see <see cref="HardwareConfiguration.NotDelivered"/>). The certificates of the
    /// web server (TCP port 443) and of the OPC UA server are read from these servers when they are activated.
    /// </summary>
    /// <exception cref="PlcAccessDeniedException">The access level of the session does not allow it: a password is needed.</exception>
    public Task<HardwareConfiguration> ReadHardwareConfigurationAsync(CancellationToken cancellationToken = default) =>
        RunStepsAsync("read the hardware configuration", async (ct, nextStep) =>
        {
            var missing = new List<string>();
            var descriptions = _options.DeviceDescriptionPath is { } path ? GsdCatalog.Load(path) : null;
            var (rv, hardware) = await _client.ExploreFilteredAsync(HardwareIds.HardwareRoot, 0, [], true, ct).ConfigureAwait(false);
            switch (ErrorCode(rv))
            {
                case NoAccess:
                    throw new PlcAccessDeniedException("The access level of this session does not allow reading the hardware configuration: "
                        + "log in with a password for read access.", Host);
                case < 0:
                    throw new PlcConnectionException($"The CPU refused to deliver the hardware configuration (error code {ErrorCode(rv)}, return value 0x{rv:X}).", Host);
            }
            if (hardware.Count == 0) throw new PlcConnectionException("The CPU delivered an empty hardware configuration.", Host);
            CheckComplete("the hardware configuration", hardware);
            nextStep();
            var connections = await PartAsync("the connections", HardwareIds.ConnectionRoot).ConfigureAwait(false);
            nextStep();
            var routing = await PartAsync("the routing table", HardwareIds.RoutingRoot).ConfigureAwait(false);
            var configuration = HardwareReader.Read(hardware, connections, routing, descriptions, missing, _client.ServerCertificate);
            nextStep();
            var parameters = configuration.Modules.SelectMany(m => m.WithSubmodules()).SelectMany(m => m.Parameters).ToLookup(p => p.Id, p => p.RawValue);
            var web = parameters["WebserverActivate"].Contains("True") ? await CertificateAsync("web server", HttpsPort).ConfigureAwait(false) : null;
            var opcUa = parameters["OpcUaServer"].Contains("True") && int.TryParse(parameters["OpcUaPort"].FirstOrDefault(), out int port)
                ? await CertificateAsync("OPC UA server", port).ConfigureAwait(false) : null;
            var texts = await PartAsync("the languages of the texts", TextLanguages.Root, TextLanguages.Language, TextLanguages.InterfaceLanguages).ConfigureAwait(false);
            var syslog = await PartAsync("the syslog settings", SyslogSettings.Root).ConfigureAwait(false);
            var certificates = await PartAsync("the certificates and the access control", SyslogSettings.CertificateRoot,
                [SyslogSettings.CertificateName, SyslogSettings.CertificateNumber, SyslogSettings.CertificateEncoded, .. UserAccessSettings.Attributes]).ConfigureAwait(false);
            var stores = await PartAsync("the certificate stores", CertificateStores.Root).ConfigureAwait(false);
            configuration = TextLanguages.WithCpuSettings(configuration, [.. TextLanguages.Read(texts), .. SyslogSettings.Read(syslog, certificates), .. SyslogSettings.Certificates(certificates), .. CertificateStores.Read(stores), .. UserAccessSettings.Read(certificates, DbReader.IsS71200(_client.SessionPaomString))]);
            var failsafe = FailsafeRecords.BlockNumbers(configuration);
            if (failsafe.Count > 0)
            {
                // the names of the F-I/O data blocks are in the program
                var names = (await LoadBlocksAsync(false, ct).ConfigureAwait(false)).Where(b => b.Type == "DB" && failsafe.Contains(b.Number)).ToLookup(b => b.Number, b => b.Name);
                configuration = FailsafeRecords.WithBlockNames(configuration, n => names[n].FirstOrDefault());
            }
            if (CommunicationServices.NeedsTagNames(configuration))
            {
                var tags = await TagReader.ReadAsync(_client, false, ct).ConfigureAwait(false);
                configuration = CommunicationServices.WithTagNames(configuration, (area, number, checksum) => tags.Find(t => t.Area == area && t.Lid == number && t.SymbolCrc == checksum)?.Name);
            }
            nextStep();
            var technology = await TechnologyObjectsAsync().ConfigureAwait(false);
            return configuration with
            {
                TechnologyObjects = [.. technology.Select(o => TechnologyObjects.WithModules(o, configuration))],
                Modules = [.. configuration.Modules.Select(m => SettingRecords.WithCertificates(m, web, opcUa))],
                NotDelivered = missing,
            };

            async Task<byte[]?> CertificateAsync(string server, int tcpPort)
            {
                var certificate = server == "web server" ? await ServiceCertificates.WebServerAsync(Host, tcpPort, ct).ConfigureAwait(false)
                    : await ServiceCertificates.OpcUaServerAsync(Host, tcpPort, ct).ConfigureAwait(false);
                if (certificate is null) missing.Add($"The certificate of the {server} could not be read: no answer on TCP port {tcpPort}.");
                return certificate;
            }

            async Task<List<HardwareTechnologyObject>> TechnologyObjectsAsync()
            {
                var (result, program) = await _client.ExploreAsync(S7Ids.PlcProgramRid, [S7Ids.ObjectVariableTypeName, S7Ids.BlockNumber, TechnologyObjects.Kind,
                    TechnologyObjects.Assignments, TechnologyObjects.InstanceType], true, ct).ConfigureAwait(false);
                if (ErrorCode(result) < 0)
                {
                    missing.Add(ErrorCode(result) == NoAccess ? "The access level of this session does not allow reading the technology objects."
                        : $"The CPU did not deliver the technology objects (error code {ErrorCode(result)}, return value 0x{result:X}).");
                    return [];
                }
                var objects = new List<HardwareTechnologyObject>();
                foreach (var (o, relation) in TechnologyObjects.Find(program))
                {
                    nextStep();
                    try
                    {
                        var block = new BlockInfo("DB", o.Number, o.Name, relation, 0, null);
                        var values = await DbReader.ReadAsync(_client, block, ct, TechnologyObjects.StartValues).ConfigureAwait(false);
                        // the CPU enters the units when it starts the object: they are in the actual values only
                        bool units = values.Variables.Any(v => TechnologyObjects.IsUnit(v.Name));
                        var actual = units ? (await DbReader.ReadAsync(_client, block, ct).ConfigureAwait(false)).Variables.Where(v => TechnologyObjects.IsUnit(v.Name)).ToDictionary(v => v.Name, v => v.Value) : [];
                        objects.Add(o with { Parameters = TechnologyObjects.Settings(o.TypeName, [.. values.Variables.Select(v => (v.Name, actual.GetValueOrDefault(v.Name, v.Value)))]) });
                        if (values.Problems.Count > 0) missing.Add($"{o.Name}: {values.Problems[0]}");
                    }
                    catch (System.IO.IOException e) when (e.Message.StartsWith(o.Name, StringComparison.Ordinal))
                    {
                        objects.Add(o);
                        missing.Add($"The settings of the technology object {o.Name} could not be read.");
                    }
                }
                return objects;
            }

            async Task<List<PObject>> PartAsync(string what, uint root, params uint[] attributes)
            {
                var (result, objects) = await _client.ExploreFilteredAsync(root, 0, attributes, true, ct).ConfigureAwait(false);
                // an older firmware has neither syslog nor a store of its certificates
                if (ErrorCode(result) == NoObject && root is (SyslogSettings.Root or SyslogSettings.CertificateRoot or CertificateStores.Root)) return [];
                if (ErrorCode(result) < 0)
                    missing.Add(ErrorCode(result) == NoAccess ? $"The access level of this session does not allow reading {what}."
                        : $"The CPU did not deliver {what} (error code {ErrorCode(result)}, return value 0x{result:X}).");
                CheckComplete(what, objects);
                return objects;
            }

            void CheckComplete(string what, List<PObject> objects)
            {
                if (objects.Any(o => o.Incomplete)) missing.Add($"The answer of the CPU holds an element that is not known; {what} may be incomplete.");
            }
        }, cancellationToken);

    const int HttpsPort = 443;

    /// <summary>Error code of a request the access level of the session does not allow.</summary>
    const short NoAccess = -100;

    /// <summary>Error code of a request for an object the CPU does not have.</summary>
    const short NoObject = -12;

    /// <summary>The lower 16 bits of a return value; negative for an error.</summary>
    static short ErrorCode(ulong returnValue) => unchecked((short)returnValue);
}
