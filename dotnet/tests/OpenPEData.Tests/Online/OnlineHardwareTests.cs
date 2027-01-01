using System.Text;
using OpenPEData.Online.S7CommPlus;
using OpenPEData.Online.S7CommPlus.Hardware;
using OpenPEData.Online.S7CommPlus.Protocol;
using OpenPEData.Online.S7CommPlus.Transport;
using Ids = OpenPEData.Online.S7CommPlus.Hardware.HardwareIds;

namespace OpenPEData.Tests.Online;

/// <summary>Hardware configuration out of objects as the CPU returns them; no connection.</summary>
public static class OnlineHardwareTests
{
    [Test]
    public static void ObjectDecoder()
    {
        var c = new Check("object decoder");
        // object 1 of class 5 with an association (0xA9), attribute 233 behind it, and a child of class 6
        const string head = "A1 00000001 05 00 00", name = "A3 8169 0015 02 4F4B";
        var o = PObject.Decode(new S7Reader(H.Bytes(head + "A9 8301 00000007 05" + name + "A1 00000002 06 00 00 A2 A2")));
        c.Eq("OK", o.Text(Ids.Name), "attribute behind an association");
        c.Eq(1, o.Children.Count, "child behind an association");
        c.Eq(false, o.Incomplete, "complete object");
        var cut = PObject.Decode(new S7Reader(H.Bytes(head + "EE" + name + "A2")));
        c.Eq(true, cut.Incomplete, "unknown element is reported");
        c.Eq(0, cut.Attributes.Count, "nothing is read behind an unknown element");
        c.Eq(true, PObject.Decode(new S7Reader(H.Bytes("EE00"))).Incomplete, "unknown element at the start");
        c.Done();
    }

    [Test]
    public static void Properties()
    {
        var c = new Check("engineering properties");
        var text = HardwareObject.Properties(Encoding.UTF8.GetBytes("2;#2104=\"17\"#5=\"a \"b\" c\""));
        c.Eq("17", text.GetValueOrDefault(2104UL), "text form");
        c.Eq("a \"b\" c", text.GetValueOrDefault(5UL), "quotation marks in a value");
        var binary = new List<byte>([1, 0, 0, 0, 1, 0, 0, 0]);
        binary.AddRange(BitConverter.GetBytes(35UL));
        binary.AddRange([2, 0, 0, 0, (byte)'4', (byte)'2']);
        c.Eq("42", HardwareObject.Properties([.. binary]).GetValueOrDefault(35UL), "binary form");
        c.Eq(0, HardwareObject.Properties([.. binary.Take(20)]).Count, "cut binary form");
        c.Eq(0, HardwareObject.Properties([]).Count, "no properties");
        c.Done();
    }

    [Test]
    public static void Structure()
    {
        var c = new Check("hardware structure");
        var port = Part(Ids.Port, "Port_1", 1, 0x8001, 65);
        var pn = Part(Ids.Interface, "PROFINET interface_1", 1, 0x8000, 64);
        pn.RelationId = 0x100;
        pn.Attributes[Ids.SubnetId] = Blob("1234 00000001");
        pn.Children.Add(Object(Ids.NetworkParameters, (Ids.NetworkSettings, Sparse(
            (1, H.Bytes("3000 0010 0100 0000 C0000201 FFFFFF00 C0000201")),
            (2, [.. H.Bytes("A201 000D 0100 0000 0005 0000"), .. "cpu-1"u8.ToArray()])))));
        var exec = Object(Ids.CpuExecution, (Ids.StartupMode, Number(3)), (Ids.MaximumCycle, Number(150_000_000)), (Ids.MinimumCycle, Number(1_000_000)),
            (Ids.Position, Place(1, 0)));
        var cpu = Object(Ids.Cpu, (Ids.Name, Text("PLC_1")));
        cpu.Children.AddRange([Part(Ids.CpuSubmodule, "PLC_1", 1, 1, 49, "6ES7 516-3AN02-0AB0 "), exec, pn, port]);

        var input = Part(Ids.IoSubmodule, "DI_1", 2, 1, 260, "6ES7 521-1BL00-0AB0 ");
        input.Attributes[Ids.Addresses] = Struct((Ids.InputStart, Number(10)), (Ids.InputLength, Number(4)));
        var station = Object(Ids.CentralDevice, (Ids.Name, Text("Station_1")));
        station.Children.AddRange([Module("DI_1", input), cpu]);

        // a device of another vendor: the head submodule stands for the module, its first submodule has a name of its own
        var device = Object(Ids.Device, (Ids.Name, Text("Device_1")), (Ids.Position, Struct((Ids.PositionStation, Number(7)))),
            (Ids.DeviceIdent, Blob("0000 0000 0000 0102 0A0B")));
        device.Children.Add(Module("Head_1", Part(Ids.HeadSubmodule, "Head_1", 0, 0, 291, "ABC-1               "), Part(Ids.Submodule, "Device settings", 0, 1, 295)));
        var system = Object(Ids.IoSystem, (Ids.Name, Text("IO system")), (Ids.Position, Struct((Ids.PositionSystem, Number(100)))), (Ids.HardwareId, Number(258)));
        system.Relations[Ids.InterfaceOfIoSystem] = 0x100;
        system.Children.Add(device);
        var subnet = Object(Ids.Subnet, (Ids.Name, Text("PN/IE_1")));
        subnet.Relations[Ids.InterfaceOfSubnet] = 0x100;
        var root = Object(Ids.Station);
        root.Children.AddRange([station, system, subnet]);

        var hw = HardwareReader.Read([root], [], []);
        c.Eq("Station_1", hw.StationName, "station");
        c.Eq("PLC_1,DI_1", string.Join(",", hw.Modules.Select(m => m.Name)), "modules in the order of the slots");
        c.Eq("6ES7 516-3AN02-0AB0", hw.Modules[0].OrderNumber, "order number");
        c.Eq("V2.9", hw.Modules[0].Firmware, "firmware");
        c.Eq(49, hw.Modules[0].HardwareId, "hardware identifier");
        c.Eq("10..13", hw.Modules[1].Inputs?.ToString(), "input addresses");
        c.Eq("150", Value(hw.Modules[0], "CycleMaximumCycleTime"), "maximum cycle time");
        var x1 = hw.Modules[0].Submodules.Single();
        c.Eq("1 X1", x1.Position, "position of the interface");
        c.Eq("1 X1 P1", x1.Submodules.Single().Position, "position of the port");
        c.Eq("192.0.2.1 255.255.255.0 cpu-1 PN/IE_1", $"{x1.Network?.IpAddress} {x1.Network?.SubnetMask} {x1.Network?.DeviceName} {x1.Network?.Subnet}", "network settings");
        c.Eq("", x1.Network?.Router, "no router");
        c.Eq("1234-1 1 X1", $"{hw.Subnets.Single().SubnetId} {hw.Subnets.Single().Interface}", "subnet");
        var io = hw.IoSystems.Single();
        c.Eq("PROFINET IO 100 1 X1", $"{io.Kind} {io.Number} {io.Controller}", "IO system");
        var d = io.Devices.Single();
        c.Eq("7 2571 258", $"{d.Number} {d.VendorId} {d.DeviceId}", "device number, vendor and device id");
        c.Eq("Head_1 291 ABC-1", $"{d.Modules.Single().Name} {d.Modules.Single().HardwareId} {d.Modules.Single().OrderNumber}", "head module");
        c.Eq("Device settings 295", $"{d.Modules.Single().Submodules.Single().Name} {d.Modules.Single().Submodules.Single().HardwareId}", "submodule of the head module");
        c.Eq(0, hw.NotDelivered.Count, "nothing is missing");
        c.True(hw.ToText().Contains("192.0.2.1"), "text output");
        c.True(hw.ToJson()["ioSystems"] is not null, "JSON output");

        using var key = System.Security.Cryptography.ECDsa.Create(System.Security.Cryptography.ECCurve.NamedCurves.nistP256);
        using var certificate = new System.Security.Cryptography.X509Certificates.CertificateRequest("CN=PLC-1/Test, O=Test", key, System.Security.Cryptography.HashAlgorithmName.SHA256)
            .CreateSelfSigned(new DateTimeOffset(2020, 1, 1, 0, 0, 0, TimeSpan.Zero), new DateTimeOffset(2030, 1, 2, 3, 4, 0, TimeSpan.Zero));
        c.Eq("PLC-1/Test, valid until 2030-01-02 03:04 UTC",
            Value(HardwareReader.Read([root], [], [], certificate: certificate.RawData).Modules[0], "PlcCommunicationCertificate"), "certificate of the secure communication");
        c.True(HardwareReader.Read([root], [], [], certificate: [1, 2, 3]).Modules[0].Parameters.All(p => p.Id != "PlcCommunicationCertificate"), "certificate that cannot be read");

        // the CPU as IO device of another controller: its transfer areas belong to the interface
        c.Eq("False", Value(hw.Modules[0].Submodules[0], "IsIoDevice"), "no IO device");
        var sent = Part(Ids.IoSubmodule, "Area_1", 1, 1000, 278);
        sent.Attributes[Ids.Addresses] = Struct((Ids.OutputStart, Number(200)), (Ids.OutputLength, Number(4)));
        var received = Part(Ids.IoSubmodule, "Area_2", 1, 1001, 279);
        received.Attributes[Ids.Addresses] = Struct((Ids.InputStart, Number(17)), (Ids.InputLength, Number(8)));
        var own = Object(Ids.IoDevice, (Ids.DeviceRecords, Sparse(
            (0x3061, H.Bytes("3060001C0100 0000 002A 0114 0064 0000 0000 0020 000000000000000000000000")),
            (0x3081, H.Bytes("3080003C0100 0000 0002 0018 0001 0020 0001 0001 0000 FFFFFFFF 0008 0001 00000000 0018 0002 0020 0001 0001 0000 FFFFFFFF 0004 0001 00000000 000000000000")),
            (0x3082, H.Bytes("308100520100 0000 0001 00000000 00000001 0034 0100 0001 0000 00214352 0000 03E9 0000 0002"
                + "03E8 0000 00006B58 0082 0000 0000 0004 0001 0001 00000000 03E9 0000 0000C6E8 0001 0000 0001 0008 0001 0001 00000000")),
            (0x3083, H.Bytes("308200150100 0000 0006 000A 0010 0001 0000000000000000 00")))));
        own.Children.Add(Module("Areas", sent, received));
        system.Children.Add(own);
        pn.Attributes[Ids.SubmoduleProperties] = Blob(Convert.ToHexString("2;#1099=\"10x1234\""u8));
        var asDevice = HardwareReader.Read([root], [], []).Modules[0].Submodules[0];
        c.Eq("True", Value(asDevice, "IsIoDevice"), "IO device");
        c.Eq("True True 0x1234", $"{Value(asDevice, "AssetManagementViaUserProgram")} {Value(asDevice, "UseDistributorID")} {Value(asDevice, "DistributorID")}", "its settings");
        c.Eq("Port_1 1 X1 P1|Area_1 1.1000 Q 200..203 To the IO controller|Area_2 1.1001 I 17..24 From the IO controller", string.Join("|", asDevice.Submodules.Select(s =>
            string.Join(" ", new[] { s.Name, s.Position, s.Outputs is { } q ? $"Q {q}" : "", s.Inputs is { } i ? $"I {i}" : "", s.Parameters.FirstOrDefault(p => p.Id == "Direction")?.Value ?? "" }.Where(t => t.Length > 0)))), "transfer areas");
        c.Eq("False True", string.Join(" ", asDevice.Submodules.Skip(1).Select(m => Value(m, "ProfiEnergyEnabled"))), "PROFIenergy of the transfer areas");
        c.Eq("Data from the IO controller: 8 bytes, Data to the IO controller: 4 bytes", string.Join(", ", asDevice.Parameters.Where(p => p.Name.StartsWith("Data ", StringComparison.Ordinal))), "lengths");
        c.Eq("Decoded,Decoded,Decoded,Decoded", string.Join(",", asDevice.Records.Select(r => r.State)), "records of the IO device");
        c.Eq(1, HardwareReader.Read([root], [], []).IoSystems[0].Devices.Count, "it is not a device of its own system");
        system.Children.Clear();
        system.Children.Add(own);
        system.Attributes[Ids.SubmoduleProperties] = Blob(Convert.ToHexString("2;#72057594037927937=\"Virtual\\System\""u8));
        var only = HardwareReader.Read([root], [], []);
        c.Eq("False True", $"{Value(asDevice, SettingRecords.AssignmentId)} {asDevice.Submodules[0].Parameters.Any(p => p.Id == "PortActivation")}", "own settings of the port");
        pn.Attributes[Ids.Records] = Sparse((0x3011, H.Bytes("301400080100 0000 0001 0000")));
        var assigned = HardwareReader.Read([root], [], []).Modules[0].Submodules[0];
        c.Eq("True False Decoded", $"{Value(assigned, SettingRecords.AssignmentId)} {assigned.Submodules[0].Parameters.Any(p => p.Id == "PortActivation")} {assigned.Records[0].State}", "settings from the controller");
        c.Eq("0 True", $"{only.IoSystems.Count} {Value(only.Modules[0].Submodules[0], "IsIoDevice")}", "only an IO device, without an IO system");
        c.Done();
    }

    [Test]
    public static void ServerCertificates()
    {
        var c = new Check("certificates of the web server and of the OPC UA server");
        using var key = System.Security.Cryptography.RSA.Create(2048);
        using var certificate = new System.Security.Cryptography.X509Certificates.CertificateRequest("CN=PLC-1/Web", key, System.Security.Cryptography.HashAlgorithmName.SHA256,
            System.Security.Cryptography.RSASignaturePadding.Pkcs1).CreateSelfSigned(new DateTimeOffset(2020, 1, 1, 0, 0, 0, TimeSpan.Zero), new DateTimeOffset(2036, 1, 2, 3, 4, 0, TimeSpan.Zero));
        c.True(Serve(stream => Send(stream, "NONE", new byte[92]), stream => ServiceCertificates.WebServerAsync(stream, "plc-1", default)) is null, "a web server without TLS");

        string header = "0000000000000000 01000000 00000000 00 00000000 000000"; // time, handle, result, diagnostics, texts
        byte[] endpoints = [.. H.Bytes("07000000 09000000 02000000 02000000 0100AF01" + header + "01000000 03000000 757269 FFFFFFFF FFFFFFFF 02 02000000 4142 00000000 FFFFFFFF FFFFFFFF 01000000 01000000 41"),
            .. BitConverter.GetBytes(certificate.RawData.Length), .. certificate.RawData, 1, 0, 0, 0];
        byte[]? opcUa = Serve(async stream =>
        {
            await Answer(stream, "HELF", "ACKF", new byte[20]);
            await Answer(stream, "OPNF", "OPNF", H.Bytes("07000000 01000000 4E FFFFFFFF FFFFFFFF 01000000 01000000 0100C101" + header + "00000000 07000000 09000000 0000000000000000 60EA0000 FFFFFFFF"));
            await Answer(stream, "MSGF", "MSGC", endpoints[..100]); // in two parts, the second one with its own header
            await Send(stream, "MSGF", [.. new byte[16], .. endpoints[100..]]);
        }, stream => ServiceCertificates.OpcUaServerAsync(stream, "opc.tcp://plc-1:4840", default));
        c.True(opcUa?.SequenceEqual(certificate.RawData) == true, "certificate of the OPC UA server");

        c.True(Serve(stream => Send(stream, "ERRF", new byte[8]), stream => ServiceCertificates.OpcUaServerAsync(stream, "opc.tcp://plc-1:4840", default)) is null, "a server that refuses");

        HardwareParameter On(string id) => new("Group", id, "Enabled", "", id, "True");
        var module = SettingRecords.WithCertificates(new HardwareModule { Parameters = [On("WebserverActivate")], Submodules = [new() { Parameters = [On("OpcUaServer")] }] }, certificate.RawData, opcUa);
        c.Eq("PLC-1/Web, valid until 2036-01-02 03:04 UTC", Value(module, "WebserverCertificate"), "text of the web server certificate");
        c.Eq("PLC-1/Web, valid until 2036-01-02 03:04 UTC", Value(module.Submodules[0], "OpcUaServerCertificate"), "text of the OPC UA server certificate");
        c.Eq(1, module.Parameters.Count(p => p.Id.EndsWith("Certificate", StringComparison.Ordinal)), "only at the module of the server");
        c.Done();

        static byte[]? Serve(Func<Stream, Task> server, Func<Stream, Task<byte[]?>> client)
        {
            using var requests = new System.IO.Pipes.AnonymousPipeServerStream(System.IO.Pipes.PipeDirection.In);
            using var answers = new System.IO.Pipes.AnonymousPipeServerStream(System.IO.Pipes.PipeDirection.Out);
            using var ownRequests = new System.IO.Pipes.AnonymousPipeClientStream(System.IO.Pipes.PipeDirection.Out, requests.ClientSafePipeHandle);
            using var ownAnswers = new System.IO.Pipes.AnonymousPipeClientStream(System.IO.Pipes.PipeDirection.In, answers.ClientSafePipeHandle);
            var serving = Task.Run(() => server(new TwoWay(requests, answers)));
            byte[]? result = client(new TwoWay(ownAnswers, ownRequests)).GetAwaiter().GetResult();
            serving.GetAwaiter().GetResult();
            return result;
        }

        static async Task Answer(Stream stream, string expected, string type, byte[] body)
        {
            byte[] head = new byte[8];
            await stream.ReadExactlyAsync(head);
            if (Encoding.ASCII.GetString(head, 0, 4) != expected) throw new InvalidDataException("not the expected request");
            await stream.ReadExactlyAsync(new byte[BitConverter.ToInt32(head, 4) - 8]);
            await Send(stream, type, body);
        }

        static async Task Send(Stream stream, string type, byte[] body) =>
            await stream.WriteAsync((byte[])[.. Encoding.ASCII.GetBytes(type), .. BitConverter.GetBytes(body.Length + 8), .. body]);
    }

    /// <summary>Two pipes as one stream.</summary>
    sealed class TwoWay(Stream input, Stream output) : Stream
    {
        public override bool CanRead => true;
        public override bool CanWrite => true;
        public override bool CanSeek => false;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override void Flush() => output.Flush();
        public override int Read(byte[] buffer, int offset, int count) => input.Read(buffer, offset, count);
        public override void Write(byte[] buffer, int offset, int count) => output.Write(buffer, offset, count);
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
    }

    [Test]
    public static void NotInPlainText()
    {
        var c = new Check("what is not in plain text");
        HardwareRecord Record(int number, HardwareRecordState state) => new(number, new byte[] { 1 }, state);
        HardwareModule Of(string name, string order, params HardwareRecord[] records) => new() { Name = name, OrderNumber = order, Records = records };
        string Notes(HardwareConfiguration h) => string.Join('|', h.NotInPlainText);
        HardwareIoSystem System(params HardwareDevice[] devices) => new() { Name = "IO system", Devices = devices };

        c.Eq("", Notes(new() { Modules = [Of("DI_1", "6ES7 521-1BH00-0AB0", Record(128, HardwareRecordState.Decoded))] }), "everything decoded: no note");
        c.Eq("PS_1 (6ES7 505-0RB00-0AB0): settings of the power supply, not in plain text", Notes(new() { Modules = [Of("PS_1", "6ES7 505-0RB00-0AB0")] }), "power supply");
        c.Eq("", Notes(new() { Modules = [Of("PS_1", "6ES7 505-0RA00-0AB0")] }), "power supply that was compared");
        c.Eq("PLC_1 (6ES7 515-2RN03-0AB0): settings of the redundancy of the CPU, not in plain text|PLC_2 (6AG1 518-4JP00-4AB0): settings of the redundancy of the CPU, not in plain text",
            Notes(new() { Modules = [Of("PLC_1", "6ES7 515-2RN03-0AB0"), Of("PLC_2", "6AG1 518-4JP00-4AB0")] }), "redundant CPUs");
        c.Eq("Dev_1, IM_1 (6ES7 155-6AU00-0HM0): settings of the redundancy of the head module, not in plain text",
            Notes(new() { IoSystems = [System(new HardwareDevice { Name = "Dev_1", Modules = [Of("IM_1", "6ES7 155-6AU00-0HM0")] })] }), "redundant head module");
        c.Eq("Dev_1: redundant connection to the IO controllers, not in plain text",
            Notes(new() { IoSystems = [System(new HardwareDevice { Name = "Dev_1", Parameters = [new("Connection", "Type of the connection", "code 2", "")] })] }), "redundant connection");
        c.Eq("", Notes(new() { IoSystems = [System(new HardwareDevice { Name = "Dev_1", Parameters = [new("Connection", "Type of the connection", "IO controller with IRT", "")] })] }), "single connection");
        c.Eq("Rail_0: whether the rack has an active backplane bus, not in plain text; the article number is the one of the mounting rail",
            Notes(new() { Racks = [new HardwareRack { Name = "Rail_0", OrderNumber = "6ES7 590-1***0-0AA0" }] }), "rack");
        c.Eq("CP_1: records 16384, 16385, not in plain text: the CPU holds them encrypted|CP_1, Interface: part of record 128, not in plain text",
            Notes(new() { Modules = [Of("CP_1", "6GK7 543-1AX00-0XE0", Record(16384, HardwareRecordState.Encrypted), Record(16385, HardwareRecordState.Encrypted)) with { Submodules = [Of("Interface", "", Record(128, HardwareRecordState.Partly))] }] }),
            "encrypted settings of a communication processor");
        var kinematics = new HardwareConfiguration { TechnologyObjects = [new() { Number = 5, Name = "Robot", TypeName = "technology object, kind 99" }, new() { Number = 6, Name = "Axis", TypeName = "TO_SpeedAxis" }] };
        c.Eq("Robot (DB5): settings of this type of technology object, not in plain text; they are listed as the CPU holds them", Notes(kinematics), "technology object of another type");
        c.Eq("Units.LengthUnit: 1013", string.Join('|', TechnologyObjects.Settings("technology object, kind 99", [("Units.LengthUnit", "1013")])), "no text for a setting that was not compared");
        c.True(kinematics.ToText().Contains("Not in plain text\n    Robot (DB5)"), "in the text");
        c.True(kinematics.ToJson().ToJsonString().Contains("\"notInPlainText\":[\"Robot (DB5)"), "in the JSON");
        c.Done();
    }

    [Test]
    public static void WithoutReadAccess()
    {
        var c = new Check("hardware structure without read access");
        var station = Object(Ids.CentralDevice, (Ids.Name, Text("Station_1")));
        var part = Part(Ids.IoSubmodule, "DI_1", 2, 1, 260);
        part.Attributes.Remove(Ids.HardwareId);
        station.Children.Add(Module("DI_1", part));
        var root = Object(Ids.Station);
        root.Children.Add(station);
        var hw = HardwareReader.Read([root], [], []);
        c.Eq(1, hw.NotDelivered.Count, "a note tells what is missing");
        c.True(hw.NotDelivered.FirstOrDefault()?.Contains("password") == true, "the note names the password");
        c.Done();
    }

    [Test]
    public static void ProfisafeParameters()
    {
        var c = new Check("PROFIsafe parameters");
        var part = Part(Ids.IoSubmodule, "F-DI_1", 3, 1, 261, "6ES7 000-0AA00-0AA0 ");
        part.Attributes[Ids.SubmoduleProperties] = new PValue { Datatype = S7Datatype.Blob, Scalar = Encoding.UTF8.GetBytes("2;#2104=\"1\"") };
        byte[] record = H.Bytes("6849 0001 FFFE 0096 01020304 0506");
        part.Attributes[Ids.Records] = Sparse((129, record), (131, [1, 2, 3]));
        var station = Object(Ids.CentralDevice);
        station.Children.Add(Module("F-DI_1", part));
        var root = Object(Ids.Station);
        root.Children.Add(station);
        var m = HardwareReader.Read([root], [], []).Modules.Single();
        c.Eq("1", Value(m, "Failsafe_FSourceAddress"), "source address");
        c.Eq("65534", Value(m, "Failsafe_FDestinationAddress"), "destination address");
        c.Eq("150", Value(m, "Failsafe_FMonitoringtime"), "monitoring time");
        c.Eq("SIL 3", m.Parameters.First(p => p.Id == "Failsafe_FSIL").Value, "SIL");
        c.Eq("128 Decoded,130 Raw", string.Join(",", m.Records.Select(r => $"{r.Number} {r.State}")), "records with their numbers and states");
        c.Eq("010203", m.Records[1].ToHex(), "a record that is not known stays as raw bytes");
        c.Done();
    }

    [Test]
    public static void FailsafeSignatures()
    {
        var c = new Check("Signatures of fail-safe modules");
        Decode("68490001FFFE009638104E1B0399", "00010203040506070809", "00010203040506070809", "6359", "signature in record 128 only");
        Decode("68490001FFFE00966479F1E9EFC1", "0001FFFE04050607080911116479F1E9", "00010000040506070809111100000000", "63340", "record with address and signature");
        Decode("68490001FFFE009638104E1B0399", "0001020304050607080A", null, null, "changed content");
        Decode("68490001FFFE009738104E1B0399", "00010203040506070809", null, null, "changed monitoring time");

        var part = Part(Ids.IoSubmodule, "F-DI_1", 3, 1, 261, "6ES7 000-0AA00-0AA0 ");
        part.Attributes[Ids.SubmoduleProperties] = new PValue { Datatype = S7Datatype.Blob, Scalar = Encoding.UTF8.GetBytes("2;#2103=\"30000\"") };
        part.Attributes[Ids.Records] = Sparse((129, H.Bytes("68490001FFFE009638104E1B0399")));
        var station = Object(Ids.CentralDevice);
        station.Children.Add(Module("F-DI_1", part));
        var root = Object(Ids.Station);
        root.Children.Add(station);
        var hw = HardwareReader.Read([root], [], []);
        c.Eq("30000", string.Join(",", FailsafeRecords.BlockNumbers(hw)), "number of the F-I/O data block");
        c.Eq("F00000_F-DI_1", Value(FailsafeRecords.WithBlockNames(hw, n => n == 30000 ? "F00000_F-DI_1" : null).Modules.Single(), "Failsafe_FIODBName"), "name of the F-I/O data block");
        c.True(Value(FailsafeRecords.WithBlockNames(hw, _ => null).Modules.Single(), "Failsafe_FIODBName") is null, "no name without the block");

        Supplies([1, 1, 1, 1], "0 0 0 0");
        Supplies([1, 2, 0, 0], "1 1 2 1");
        Supplies([1, 2, 2, 2], "2 1 2 1");
        Supplies([0, 1, 1, 1], "3 0 0 0");
        Supplies([1, 0, 1, 2], "0 1 1 1");
        Supplies([0, 2, 1, 1], null); // fed by a supply that is not in use
        c.Done();

        void Supplies(int[] origins, string? expected)
        {
            byte[] record = new byte[188];
            for (int n = 0; n < 16; n++) record[60 + 8 * n] = (byte)(0x81 | (n % 4 == 0 ? origins[n / 4] : 2) << 2);
            c.Eq(expected ?? "", FailsafeRecords.Supplies(record) is { } supplies ? string.Join(" ", supplies) : "", "sensor supplies " + string.Join(" ", origins));
            c.Eq(expected is null ? 0x81 | origins[0] << 2 : 0x81, (int)record[60], "decoded bits are cleared");
        }

        void Decode(string profisafe, string individual, string? rest, string? signature, string what)
        {
            var parameters = new List<HardwareParameter>();
            byte[]? result = FailsafeRecords.Decode("6ES7 000-0AA00-0AA0", [(128, H.Bytes(profisafe)), (129, H.Bytes(individual))], new() { [2100] = "1" }, parameters);
            c.Eq(rest ?? "", result is null ? "" : Convert.ToHexString(result), what);
            c.Eq(signature ?? "", parameters.FirstOrDefault(p => p.Id == "Failsafe_FParameterSignatureWithoutAddresses")?.RawValue ?? "", what + ": signature without addresses");
            c.Eq("1111111110", parameters.First(p => p.Id == "Failsafe_DIPSwitchSetting").RawValue, what + ": address switches");
        }
    }

    [Test]
    public static void Settings()
    {
        var c = new Check("settings of the CPU, the display, interfaces and ports");
        var main = Part(Ids.CpuSubmodule, "PLC_1", 1, 1, 49, "6ES7 000-0AA00-0AA0 ");
        var common = Object(Ids.CpuCommon, (Ids.Position, Place(1, 2)), (Ids.ClockMemoryByte, Number(73)), (Ids.SystemMemoryByte, Number(uint.MaxValue)),
            (Ids.CommunicationOptions, Number(0x43)), (Ids.SecurityEventUnit, Number(0)), (Ids.SecurityEventInterval, Number(20)));
        var web = Object(Ids.WebServer, (Ids.Position, Place(1, 3)), (Ids.WebServerOff, Number(0)), (Ids.WebServerUpdateInterval, Number(10)), (Ids.WebServerHttpsOnly, Number(1)));
        var display = Part(Ids.Submodule, "CPU display_1", 1, 4, 54);
        display.Attributes[Ids.Records] = Sparse((11, H.Bytes("000A000C0100 0000 0000003C 00000078")), (23, H.Bytes("001600080100 0000 0000000A")));
        var pn = Part(Ids.Interface, "PROFINET interface_1", 1, 0x8000, 64);
        pn.Attributes[Ids.Records] = Sparse((0x1102, H.Bytes("1101000C0100 0000 0100 0004 0006 01BB")), (0x10001, H.Bytes("F00000080100 0010 0003 0000")),
            (0x23021, H.Bytes("302100080100 0000 0001 0000")));
        pn.Attributes[Ids.SubmoduleProperties] = new PValue { Datatype = S7Datatype.Blob, Scalar = Encoding.UTF8.GetBytes("2;#1036=\"Sync-Domain_1\"#1046=\"1\"#1065=\"False\"") };
        pn.Attributes[Ids.SuppressedInterfaceErrors] = Number(0x01620610);
        var port1 = Part(Ids.Port, "Port_1", 1, 0x8001, 65);
        port1.Attributes[Ids.Records] = Sparse((0x802C, H.Bytes("020000180100 0000 0000 8001 020C00040100 0010 021C00040100 0001")),
            (0x8030, H.Bytes("0202002C0100 0000 0000 8001 020900100100 0000 00000001 00000001 00000000 0224000C0100 0000 00000003 00000000")));
        var port2 = Part(Ids.Port, "Port_2", 1, 0x8002, 66);
        port2.Attributes[Ids.Records] = Sparse((0x8030, H.Bytes("020200140100 0000 0000 8002 021B00080100 0000 0002 0000")), (0x8063, H.Bytes("0222000C0100 0000 00000004 00000002")));
        var port3 = Part(Ids.Port, "Port_3", 1, 0x8003, 67);
        port3.Attributes[Ids.Records] = Sparse((0x8030, H.Bytes("020200240100 0000 0000 8003 020E00080100 0000 0010 0000 0225000C0100 0000 00000003 00000000")));
        var cpu = Object(Ids.Cpu, (Ids.Name, Text("PLC_1")), (Ids.ModuleProperties, new PValue { Datatype = S7Datatype.Blob, Scalar = Encoding.UTF8.GetBytes("2;#5026=\"True\"#5027=\"False\"#1092=\"True\"#1096=\"read-me\"#1097=\"write-me\"#2104=\"1\"#2202=\"321\"#2203=\"1\"#2204=\"11\"#2205=\"222\"#2206=\"7\"#2207=\"False\"#2208=\"True\"#2209=\"4711\"#54=\"3\"#59=\"2\"#55=\"1\"") }));
        cpu.Children.AddRange([main, common, web, display, pn, port1, port2, port3]);
        var station = Object(Ids.CentralDevice);
        station.Children.Add(cpu);
        var root = Object(Ids.Station);
        root.Children.Add(station);

        var m = HardwareReader.Read([root], [], []).Modules.Single();
        var network = m.Submodules.Single(s => s.Network is not null);
        c.Eq("True 73 False", $"{Value(m, "ClockMemoryByte")} {Value(m, "ClockMemoryByteAddress")} {Value(m, "SystemMemoryByte")}", "memory bytes");
        c.Eq("True 10 True", $"{Value(m, "WebserverActivate")} {Value(m, "WebserverUpdateInterval")} {Value(m, "WebserverHttpsOnly")}", "web server");
        PObject User(string name, string rights) => Object(Ids.WebServerUser, (Ids.WebServerUserName, Text(name)), (Ids.WebServerUserRights, new PValue { Datatype = S7Datatype.Blob, Scalar = H.Bytes(rights) }));
        web.Children.AddRange([User("Everybody", "0100 00000000"), User("service", "0100 00000803"), User("other", "0200 00000001"), User("reader", "0101 00000003 B154"), User("safety", "0101 00000001 4EAB"), User("odd", "0101 00000001 0000")]);
        var users = new List<HardwareParameter>();
        GeneralParameters.Decode(web, users);
        c.Eq("User Everybody: No rights|User service: query diagnostics, read tags, flash the LEDs|User other: rights not in plain text|User reader: query diagnostics, read tags|User safety: query diagnostics, act as F-admin|User odd: rights not in plain text", string.Join("|", users.Where(p => p.Id.StartsWith("WebserverUser[", StringComparison.Ordinal)).Select(p => $"{p.Name}: {p.Value}")), "users of the web server, unknown rights are marked");
        var server = Object(Ids.OpcUa, (Ids.OpcUaServer, Number(1)));
        server.Attributes[Ids.OpcUaSettings] = Sparse((6, H.Bytes("5542 0006 000A 0001 0000200000001000")), (9, H.Bytes("5542 0009 0003 0001 00")), (10, H.Bytes("5542 000A 0003 0001 07")), (7, H.Bytes("5542 0007 0003 0001 00")), (11, H.Bytes("5542")));
        var blocks = new List<HardwareParameter>();
        GeneralParameters.Decode(server, blocks);
        c.Eq("Settings block 7: not in plain text|Settings block 10: not in plain text|Settings block 11: not in plain text",
            string.Join("|", blocks.Where(p => p.Id.StartsWith("OpcUaSettings[", StringComparison.Ordinal)).Select(p => $"{p.Name}: {p.Value}")), "unknown blocks of the OPC UA settings are marked");
        c.Eq("CPU: User other, rights not in plain text|CPU: Settings block 7, not in plain text",
            string.Join("|", new HardwareConfiguration { Modules = [new() { Name = "CPU", Parameters = [users.Single(p => p.Id == "WebserverUser[other]"), blocks.First(p => p.Id == "OpcUaSettings[7]")] }] }.NotInPlainText), "they are listed as not in plain text");
        web.Children.Clear();
        web.Attributes[Ids.WebServerApiOnly] = Number(1);
        var api = new List<HardwareParameter>();
        GeneralParameters.Decode(web, api);
        c.Eq("WebserverActivate True|WebserverHttpsOnly True|WebserverDataAccessViaWebApiOnly True", string.Join("|", api.Select(p => $"{p.Id} {p.RawValue}")), "web server without pages");
        var startup = new List<HardwareParameter>();
        GeneralParameters.Decode(Object(Ids.CpuCommon, (Ids.ModulePresetComparison, Number(1))), startup);
        c.Eq("1", startup.Single(p => p.Id == "StartupComparisonPresetToActualModule").RawValue, "comparison preset to actual module in the load data of a project, where only the copy of the modules is");
        var level = new HardwareParameter("Protection", ParameterTexts.Name("PlcProtectionAccessLevel"), PlainTextGaps.Mark, "", "PlcProtectionAccessLevel", "4");
        c.Eq("PLC_1: Access level, not in plain text|PLC_1: Access control, not in plain text", string.Join("|", new HardwareConfiguration { Modules = [LoadDataReader.WithoutAccessControl(new() { Name = "PLC_1", Parameters = [level] })] }.NotInPlainText), "access control that is not in the load data of a project");
        c.Eq(1, LoadDataReader.WithoutAccessControl(new() { Name = "PLC_1", Parameters = [level with { Value = "No access" }] }).Parameters.Count, "nothing added where the access level is known");
        c.Eq("False 1 False 20 False", $"{Value(m, "ProtectionEnablePutGetCommunication")} {Value(m, "CommunicationMode")} {Value(m, "ProtectionSummarizeSecurityEventsOnHighLoad")} "
            + $"{Value(m, "ProtectionIntervalForSummarizeOfSecurityEvents")} {m.Submodules.SelectMany(s => s.Parameters).Concat(m.Parameters).Any(p => p.Id == "ProtectionUnitForSummarizeOfSecurityEvents")}",
            "protection; the unit is not in the CPU while summarizing is switched off");
        c.Eq("True 7 321 11 222", $"{Value(m, "Failsafe_FCapabilityActivated")} {Value(m, "Failsafe_CentralFSourceAddress")} {Value(m, "Failsafe_DefaultFmonitoringTimeCentral")} "
            + $"{Value(m, "Failsafe_LowerBoundForFDestinationAddresses")} {Value(m, "Failsafe_UpperBoundForFDestinationAddresses")}", "fail-safe settings of the CPU");
        c.Eq("4711 True False", $"{Value(m, "Failsafe_BaseId")} {Value(m, "Failsafe_BaseIdManualAssignmentActive")} {Value(m, "Failsafe_BaseIdDelayedTransferActive")}", "F-base ID of the CPU");
        c.Eq("3 2 1", $"{Value(m, "EnergySuitePurchasedLicense5")} {Value(m, "EnergySuitePurchasedLicense10")} {Value(m, "OpcUaPurchasedLicense")}", "purchased licenses");
        c.Eq("read-me write-me", $"{Value(m, "SNMPReadOnlyCommunityName")} {Value(m, "SNMPReadWriteCommunityName")}", "names of SNMP that comes from the IO controller");
        c.Eq("True False", $"{Value(m, "NetworkFaultsAsMaintenance")} {Value(m, "UseFixedSystemDiagnosticsAlarmIds")}", "system diagnostics");
        string? Faults(string classes, string firmware) => SettingRecords.NetworkFaultsFromInterfaces([Object(Ids.Interface, (Ids.AlarmClasses, Blob(classes)))], firmware)?.RawValue;
        c.Eq("False True True  ", $"{Faults("0004001E003200200050", "V2.8")} {Faults("0004001E003200200051", "V2.8")} {Faults("00010051", "V2.5")} {Faults("00010050", "V1.8")} {Faults("00010052", "V2.8")}",
            "network faults without the property, from the interfaces");
        c.Eq("True", Value(m, "SNMPSynchronizeActive"), "synchronization of SNMP");
        c.Eq("False", Value(network, "DiagnosticsCommunicationError"), "communication errors");
        var d = m.Submodules.Single(s => s.Name == "CPU display_1");
        c.Eq("60 120 10", $"{Value(d, "DisplayTimeToStandbyMode")} {Value(d, "DisplayTimeToEnergySavingMode")} {Value(d, "DisplayUpdateInterval")}", "display");
        c.Eq("Sync-Domain_1", Value(network, "SyncDomainName"), "sync domain of the interface");
        c.Eq("True 500000 True", $"{Value(network, "UseWebServerForInterface")} {Value(network, "PnSendClock")} {Value(network, "DeviceReplacementWithoutExchangeableMedium")}", "interface");
        var ports = network.Submodules;
        c.Eq("True TP100MbpsFullDuplex True True True", string.Join(' ', new[] { "PortActivation", "TransmissionRateAndDuplex", "PortMonitoring", "EndOfTopologyDiscovery", "EndOfSyncDomain" }
            .Select(id => Value(ports[0], id))), "port");
        c.Eq("MediumAttachmentType=FiberOptic CableName=17179869186 PortActivation=False", string.Join(' ', ports[1].Parameters.Select(p => $"{p.Id}={p.RawValue}")), "deactivated port for fiber-optic cables");
        c.Eq("Copper", Value(ports[0], "MediumAttachmentType"), "port for copper cables");
        c.Eq("False True", $"{Value(ports[2], "TransmissionRateAutoNegotiation")} {Value(ports[2], "EndOfDetectionOfAccessibleDevices")}", "fixed transmission rate");
        c.Eq("True ", $"{Value(m, "IPv4ForwardingActive")} {Value(network, "IPv4ForwardingActive")}", "IPv4 forwarding, a setting of the CPU");

        // a PROFIBUS subnet: bus parameters of the interface and properties of the subnet
        var dp = Part(Ids.Interface, "DP interface_1", 1, 0x8200, 70);
        dp.RelationId = 7;
        var master = new byte[84];
        H.Bytes("2103005001000000010000FF").CopyTo(master, 0);
        H.Bytes("0002AD8C").CopyTo(master, 6 + 46);
        H.Bytes("000B00250096").CopyTo(master, 6 + 68);
        dp.Attributes[Ids.Records] = Sparse((0x2103, [.. H.Bytes("210200240100 0000000130B0 012C 000B 0096 00 01 0A 7E 06 01"), .. new byte[16]]), (0x2104, master),
            (0x3006, H.Bytes("800000140100 0000 1001000C0100 0000 01 06 01 0000000000")));
        cpu.Children.Add(dp);
        var subnet = Object(Ids.Subnet, (Ids.Name, Text("PB_1")), (Ids.SubnetProperties, new PValue { Datatype = S7Datatype.Blob, Scalar = Encoding.UTF8.GetBytes("2;#1005=\"3\"#1006=\"0.321\"#1007=\"4\"#1008=\"1.234\"#1010=\"True\"#1016=\"False\"#1017=\"True\"") }));
        subnet.Relations[Ids.InterfaceOfSubnet] = 7;
        root.Children.Add(subnet);
        var time = HardwareReader.Read([root], [], []).Modules.Single().Submodules.Single(s => s.Name == "DP interface_1");
        c.Eq("1 6", $"{Value(time, "TimeOfDayTypeOfSynchronizationOnDp")} {Value(time, "TimeOfDayTimeIntervalOnDp")}", "time of day on PROFIBUS");
        var bus = HardwareReader.Read([root], [], []).Subnets.Single().Parameters.ToDictionary(p => p.Id, p => p.RawValue);
        c.Eq("Baud1500000 78000 Standard 175500 37 True False", string.Join(' ', new[] { "TransmissionSpeed", "PbTtr", "BusProfile", "PbWatchdog", "PbTid1", "PbCyclicDistribution",
            "PbAdditionalNetworkDevices" }.Select(id => bus.GetValueOrDefault(id))), "PROFIBUS subnet");
        c.Eq("3 0.321 4 1.234 300 False -", string.Join(' ', new[] { "PbRepeaterCount", "PbCopperCableLength", "PbOpticalComponentCount", "PbOpticalCableLength", "PbTslotInit", "IsochronousMode", "DpCycleTime" }
            .Select(id => bus.GetValueOrDefault(id) ?? "-")), "cables of a PROFIBUS subnet");
        var ring = SettingRecords.ProfibusSubnet(Object(Ids.Subnet, (Ids.SubnetProperties, new PValue { Datatype = S7Datatype.Blob, Scalar = Encoding.UTF8.GetBytes("2;#1009=\"5\"#1011=\"700\"#1017=\"True\"#1018=\"True\"") })));
        c.Eq("PbCableConfiguration=True PbOpticalRing=True PbOlmP12=True PbOlmG12=False PbOlmG12Eec=True PbOlmG121300=False PbTslotInit=700", string.Join(' ', ring.Select(p => $"{p.Id}={p.RawValue}")), "optical ring and initial slot time of a user-defined profile");
        PObject Properties(uint type, ulong attribute, string text) => Object(type, ((uint)attribute, new PValue { Datatype = S7Datatype.Blob, Scalar = Encoding.UTF8.GetBytes(text) }));
        c.Eq("False", SettingRecords.EthernetSubnet(Properties(Ids.Subnet, Ids.SubnetProperties, "2;#1050=\"False\"")).Single().RawValue, "PROFINET subnet");
        c.Eq(0, SettingRecords.EthernetSubnet(Object(Ids.Subnet)).Count, "properties withheld");
        var place = new List<HardwareParameter>();
        SettingRecords.Module(Properties(Ids.IoSubmodule, Ids.SubmoduleProperties, "2;#1100=\"1\""), place);
        c.Eq("DisplayAsiModuleDiagnostics 1", string.Join("|", place.Select(p => $"{p.Id} {p.RawValue}")), "AS-i master");
        c.Done();
    }

    /// <summary>A module whose channels are distributed to several submodules, and one with copies for other controllers.</summary>
    [Test]
    public static void SplitModule()
    {
        var c = new Check("module divided into submodules");
        var layouts = ParameterLayouts.Read(new StringReader("""
            M 6ES7 534-0AA00-0AA0/V1.0
            R 128 18 +
            F Startup 0 8 u
            C Input 0 4 16
            F Smoothing 20 4 u
            C Input 0 2 32 2
            F InputDelay 16 4 u
            C Output 0 2 16
            F SubstituteValue 112 16 u
            C Channel 4 1 16
            F ReferenceJunction 80 16 u
            """));
        var whole = layouts.Values.First().Values.First();
        string Cut(string order, int number, string hex, int index)
        {
            byte[] data = H.Bytes(hex);
            if (SplitModules.Cut(whole, 18, order, number, data.Length, index) is not { } part) return "-";
            var p = new List<HardwareParameter>();
            ParameterLayouts.Decode(layouts, order, "V1.0", [(number, data)], p, [part]);
            return $"{part.Group} {part.First} {part.Channels}: " + string.Join(" ", p.Select(x => $"{x.Group}.{x.Id}={x.RawValue}"));
        }
        const string Analog = "6ES7 534-0AA00-0AA0";
        c.Eq("Input 0 2: Module.Startup=5 Input 0.Smoothing=2 Input 1.Smoothing=4 Input 0.InputDelay=1", Cut(Analog, 128, "0500 1200 0400", 1), "first two inputs");
        c.True(Cut(Analog, 128, "0500 1200 0400", 2).StartsWith("Input 2 2: Module.Startup=5 Input 0.Smoothing=2 Input 1.Smoothing=4", StringComparison.Ordinal), "next two inputs, numbered from 0");
        c.True(Cut("6ES7 134-0AA00-0AA0", 128, "0500 1200 0400", 2).StartsWith("Input 2 2: Module.Startup=5 Input 2.Smoothing=2 Input 3.Smoothing=4", StringComparison.Ordinal), "numbers that continue");
        c.Eq("-", Cut(Analog, 128, "0500 12", 1), "no whole channel");

        PObject Record(PObject o, uint number, string hex, int inputs)
        {
            byte[] block = o.Bytes(Ids.Identification);
            (block[47], block[48], block[49]) = (2, 2, 0);
            o.Attributes[Ids.Records] = Sparse((number + 1, H.Bytes(hex)));
            o.Attributes[Ids.Addresses] = Struct((Ids.InputStart, Number(16)), (Ids.InputLength, Number(inputs)));
            return o;
        }
        const string Order = "6ES7 531-7KF00-0AB0 ", Voltage = "101A 0109 0020 0000 0000 0000 0000 0000 0000 0000 0000 0000 0000 0000";
        var second = Record(Part(Ids.IoSubmodule, "AI_1.2", 3, 2, 271, Order), 128, Voltage, 2);
        second.Children.Add(Object(Ids.HardwareInterrupt, (Ids.Name, Text("Upper")), (Ids.InterruptChannel, Number(1)), (Ids.InterruptKind, Number(4)), (Ids.InterruptPriority, Number(16))));
        var station = Object(Ids.Station);
        var device = Object(Ids.CentralDevice);
        station.Children.Add(device);
        device.Children.Add(Module("AI_1", Part(Ids.HeadSubmodule, "AI_1", 3, 0, 269, Order), Record(Part(Ids.IoSubmodule, "AI_1", 3, 1, 270, Order), 128, Voltage, 2), second));
        var m = HardwareReader.Read([station], [], []).Modules.Single();
        c.Eq("2 \u00D7 1 AI  False", $"{m.Parameters.FirstOrDefault(p => p.Id == "ModuleDistribution")?.Value} {Value(m, "ModuleDistribution")} {Value(m, "EnableValueStatus")}", "division without a number of its own");
        var sub = m.Submodules.Single();
        c.Eq("Input 0", string.Join("|", sub.Parameters.Where(p => p.Group.StartsWith("Input", StringComparison.Ordinal)).Select(p => p.Group).Distinct()), "own channel numbers, also of the interrupt");
        c.Eq("1", sub.Parameters.FirstOrDefault(p => p.Id == "OperatingType")?.RawValue, "type of the measurement");

        var copy = Part(Ids.IoSubmodule, "Copy", 3, 2, 271, Order);
        copy.Attributes[Ids.SubmoduleProperties] = new PValue { Datatype = S7Datatype.Blob, Scalar = Encoding.UTF8.GetBytes("2;#15=\"\"") };
        c.Eq((true, false), (SplitModules.IsCopy(copy), SplitModules.IsCopy(second)), "copy for another controller");
        c.Done();
    }

    /// <summary>Settings of an analog input that only exist for some types of the measurement.</summary>
    [Test]
    public static void TemperatureMeasurement()
    {
        var c = new Check("temperature measurement");
        string Decode(string channel, params string[] ids)
        {
            const string Order = "6ES7 531-7KF00-0AB0 ";
            var inputs = Part(Ids.IoSubmodule, "AI_1", 3, 1, 270, Order);
            byte[] block = inputs.Bytes(Ids.Identification);
            (block[47], block[48], block[49]) = (2, 2, 0);
            inputs.Attributes[Ids.Records] = Sparse((129, H.Bytes("101A" + channel + new string('0', 2 * 234 - channel.Length))));
            inputs.Attributes[Ids.Addresses] = Struct((Ids.InputStart, Number(16)), (Ids.InputLength, Number(16)));
            var station = Object(Ids.Station);
            var device = Object(Ids.CentralDevice);
            station.Children.Add(device);
            device.Children.Add(Module("AI_1", Part(Ids.HeadSubmodule, "AI_1", 3, 0, 269, Order), inputs));
            var module = HardwareReader.Read([station], [], []).Modules.Single();
            return string.Join("|", ids.Select(id => module.Parameters.FirstOrDefault(p => p.Group == "Input 0" && p.Id == id)?.RawValue ?? "-"));
        }
        string[] ids = ["OperatingType", "MeasuringTemperatureCoefficient", "ReferenceJunction", "MeasuringFixedReferenceTemperature"];
        c.Eq("8|3|-|-", Decode("0702032000", ids), "resistance thermometer");
        c.Eq("10|-|7|29.5", Decode("0A080020000000000127", ids), "thermocouple with a fixed reference temperature");
        c.Eq("1|-|-|-", Decode("0109002000", ids), "voltage");
        c.Done();
    }

    /// <summary>The modules of a shared device that another controller has access to, and the module properties that stand for settings.</summary>
    [Test]
    public static void SharedDevice()
    {
        var c = new Check("shared device");
        const string Type = "72057594037927937"; // the type of an object
        string Entry(string parent, string kind, params string[] attributes) => $"{parent}\u0001{kind}\u0001{string.Join('\u0002', attributes.Select(a => a.Replace('|', '\u0003')))}\u00010";
        string text = string.Join('\0',
            Entry("Head_1", "ModuleLean", "ES_Name|String|DI_2", $"{Type}|String|SYSTEM\\DI\\MDD_6ES7131-6BF00-0CA0_2.0 [16.0.0.0]", "AS_SlotNumber|UInt32|1", "28|String|0", "52|String|1024"),
            Entry("DI_2", "IOSubmodule", "ES_Name|String|DI_2", "AS_LADDR|UInt32|273", "AS_SubSlotNumber|UInt32|1", "AS_Addresses_Ibase|UInt32|16", "AS_Addresses_Ilength|UInt32|2",
                "AS_Addresses_Qbase|UInt32|0", "AS_Addresses_Qlength|UInt32|0"),
            Entry("DI_2", "IOSubmodule", "ES_Name|String|Copy_1", "AS_LADDR|UInt32|274", "AS_SubSlotNumber|UInt32|2"),
            Entry("Head_1", "ModuleLean", "ES_Name|String|Other", $"{Type}|String|unknown", "AS_SlotNumber|UInt32|5"), "damaged");
        var device = Object(Ids.Device, (Ids.Name, Text("Head_1")), (Ids.DeviceIdent, Blob("0000 0000 0000 0102 0A0B")), (Ids.SubmoduleProperties,
            new PValue { Datatype = S7Datatype.Blob, Scalar = Encoding.UTF8.GetBytes($"2;#{Extended8}=\"{text}\"") }));
        var module = Module("DI_1", Part(Ids.IoSubmodule, "DI_1", 3, 1, 270, "6ES7 131-6BF00-0CA0 "));
        module.Attributes[Ids.ModuleProperties] = new PValue { Datatype = S7Datatype.Blob, Scalar = Encoding.UTF8.GetBytes("2;#52=\"0\"") };
        device.Children.Add(module);
        var system = Object(Ids.IoSystem, (Ids.Name, Text("IO system")));
        system.Children.Add(device);
        var root = Object(Ids.Station);
        root.Children.Add(system);
        var modules = HardwareReader.Read([root], [], []).IoSystems.Single().Devices.Single().Modules;
        c.Eq("1 DI_2 6ES7 131-6BF00-0CA0 V2.0 273 16..17  False|3 DI_1 6ES7 131-6BF00-0CA0 V2.9 270   True|5 Other      False",
            string.Join("|", modules.Select(m => $"{m.Slot} {m.Name} {m.OrderNumber} {m.Firmware} {m.HardwareId} {m.Inputs} {m.Outputs} {Value(m, SharedModules.AccessId)}")), "modules with and without access");
        string BaseUnit(string options)
        {
            var found = new List<HardwareParameter>();
            SettingRecords.Potential(new() { [52] = options }, found);
            return string.Join(" ", found.Select(p => p.Value));
        }
        c.Eq("not specified " + ParameterTexts.Create("", "PotentialGroup", "1").Value + "|6ES7 193-6BP20-0DA0 " + ParameterTexts.Create("", "PotentialGroup", "1").Value + "|6ES7 193-6BP00-0BU0 "
            + ParameterTexts.Create("", "PotentialGroup", "0").Value + "|unknown (999)", string.Join("|", new[] { "1024", "65538", "65661", "66535" }.Select(BaseUnit)), "BaseUnits and potential groups");
        c.Eq("1 0 0", $"{Value(modules[0], "PotentialGroup")} {Value(modules[0], SettingRecords.PresetComparisonId)} {Value(modules[1], "PotentialGroup")}", "properties");

        // the interface and the ports of the head module without access
        var hidden = HardwareObject.Properties(Encoding.UTF8.GetBytes($"2;#{Extended8}=\"" + string.Join('\0',
            Entry("Head_1", "ModuleProxy", "ES_Name|String|Head_1", "AS_LADDR|UInt32|264", "AS_SubSlotNumber|UInt32|65520"),
            Entry("Head_1", "Submodule", "ES_Name|String|Interface", "AS_LADDR|UInt32|258", "AS_SubSlotNumber|UInt32|32768", "1061|String|2"),
            Entry("Head_1", "Submodule", "ES_Name|String|Port_2", "AS_LADDR|UInt32|260", "AS_SubSlotNumber|UInt32|32770")) + "\""));
        var foreign = SharedModules.Interface(hidden, 1)!;
        c.Eq("Interface 1 X1 258 False 2|Port_2 1 X1 P2 260 False ", string.Join("|", new[] { foreign, foreign.Submodules.Single() }.Select(m =>
            $"{m.Name} {m.Position} {m.HardwareId} {Value(m, SharedModules.AccessId)} {Value(m, "NumberOfExternalIoControllers")}")), "interface without access");
        c.Eq((0, true), (SharedModules.Read(hidden).Count, SharedModules.Interface([], 1) is null), "no modules, no interface");
        c.Eq("Copy_1 1.2 274", string.Join("|", modules[0].Submodules.Select(m => $"{m.Name} {m.Position} {m.HardwareId}")), "second submodule");
        module.Attributes[Ids.ModuleProperties] = new PValue { Datatype = S7Datatype.Blob, Scalar = Encoding.UTF8.GetBytes("2;#52=\"1\"") };
        device.Attributes.Remove(Ids.SubmoduleProperties);
        var only = HardwareReader.Read([root], [], []).IoSystems.Single().Devices.Single().Modules.Single();
        c.True(only.Parameters.All(p => p.Id is not ("PotentialGroup" or SharedModules.AccessId)), "not shared, ambiguous property");
        var pn = new List<HardwareParameter>();
        SettingRecords.Interface(Object(Ids.Submodule, (Ids.HardwareId, Number(258)), (Ids.SubmoduleProperties, new PValue { Datatype = S7Datatype.Blob, Scalar = Encoding.UTF8.GetBytes("2;#1061=\"1\"") })), [], device: true,
            errorsUnknown: false, pn);
        c.Eq("1", pn.FirstOrDefault(p => p.Id == "NumberOfExternalIoControllers")?.RawValue, "controllers outside the project");
        c.Done();
    }

    const ulong Extended8 = 1UL << 56 | 8;

    /// <summary>The bus adapter is a property of the interface, its plant designation is stored with the port.</summary>
    [Test]
    public static void BusAdapter()
    {
        var c = new Check("bus adapter");
        PObject Head(string adapter)
        {
            var o = Module("IM_1", Part(Ids.HeadSubmodule, "IM_1", 0, 1, 269, "6ES7 155-6AU01-0CN0"));
            var network = Part(Ids.Submodule, "PROFINET interface", 0, 0x8000, 270, "");
            network.Attributes[Ids.SubmoduleProperties] = new PValue { Datatype = S7Datatype.Blob, Scalar = Encoding.UTF8.GetBytes($"2;#47=\"{adapter}\"") };
            var port = Part(Ids.Submodule, "Port_1", 0, 0x8001, 271, "");
            port.Attributes[Ids.IdentificationRecords] = Sparse((0xAFF2, H.Bytes("0021 0038 0100" + string.Concat("=A1".PadRight(32).Concat("+L1".PadRight(22)).Select(x => $" {(int)x:X2}")))));
            o.Children.AddRange([network, port]);
            return o;
        }
        HardwareModule Read(string adapter)
        {
            var device = Object(Ids.Device, (Ids.Name, Text("IM_1")), (Ids.DeviceIdent, Blob("0000 0000 0000 0102 0A0B")));
            device.Children.Add(Head(adapter));
            var system = Object(Ids.IoSystem, (Ids.Name, Text("IO system")));
            system.Children.Add(device);
            var root = Object(Ids.Station);
            root.Children.Add(system);
            return HardwareReader.Read([root], [], []).IoSystems.Single().Devices.Single().Modules.Single();
        }
        var found = Read("0;127;ET200SP\\\\MDD_6ES7-193-6AR00-0AA0-Sub-Adapter [1.0.0.0]").WithSubmodules().FirstOrDefault(m => m.OrderNumber.Contains("193-6A", StringComparison.Ordinal));
        c.Eq("127 BA 2xRJ45 6ES7 193-6AR00-0AA0 =A1 +L1", found is null ? "" : $"{found.Position} {found.TypeName} {found.OrderNumber} {Value(found, "PlantDesignation")} {Value(found, "LocationIdentifier")}", "adapter");
        c.Eq("Port_1", string.Join("|", found?.Submodules.Select(m => m.Name) ?? []), "ports of the adapter");
        var both = Read("0;127;MDD_6ES7-193-6AR00-0AA0-Sub-Adapter [1.0.0.0];128;MDD_6ES7-193-6AF00-0AA0-Sub-Adapter [1.0.0.0]").WithSubmodules().Where(m => m.OrderNumber.Contains("193-6A", StringComparison.Ordinal));
        c.Eq("127 BA 2xRJ45 Port_1|128 BA 2xFC ", string.Join("|", both.Select(m => $"{m.Position} {m.TypeName} {string.Join(",", m.Submodules.Select(p => p.Name))}")), "head module with two adapters");
        foreach (string type in new[] { "MDD_6AG1_193-6AG20-2AA0-Sub-Adapter [1.0.0.0]", "MDD_6AG1 193-6AG20-2AA0-Sub-Adapter [1.0.0.0]" })
            c.Eq("6AG1 193-6AG20-2AA0", Read("0;127;" + type).WithSubmodules().FirstOrDefault(m => m.TypeName == "BA LC/RJ45 SIPLUS")?.OrderNumber ?? "", "separators in the type");
        c.True(Read("0").WithSubmodules().All(m => m.Slot != 127), "no adapter");
        c.Done();
    }

    /// <summary>The process image is stored for both directions, also for one that the module does not have.</summary>
    [Test]
    public static void ProcessImages()
    {
        var c = new Check("process images");
        string Read(long image, bool output)
        {
            var part = Part(Ids.IoSubmodule, "Module_1", 2, 1, 260, "6ES7 521-1BL00-0AB0 ");
            part.Attributes[Ids.Addresses] = output ? Struct((Ids.OutputStart, Number(10)), (Ids.OutputLength, Number(4))) : Struct((Ids.InputStart, Number(10)), (Ids.InputLength, Number(4)));
            part.Attributes[Ids.InputProcessImage] = Number(output ? 65535 : image);
            part.Attributes[Ids.OutputProcessImage] = Number(output ? image : 65535);
            var station = Object(Ids.CentralDevice, (Ids.Name, Text("Station_1")));
            station.Children.AddRange([Module("Module_1", part), Object(Ids.Cpu, (Ids.Name, Text("PLC_1")))]);
            var root = Object(Ids.Station);
            root.Children.Add(station);
            var module = HardwareReader.Read([root], [], []).Modules.Single(m => m.Name == "Module_1");
            return string.Join("|", module.Parameters.Where(p => p.Id.EndsWith("ProcessImage", StringComparison.Ordinal)).Select(p => $"{p.Name}: {p.Value}"));
        }
        c.Eq("Process image of the inputs: Updated automatically", Read(0, false), "inputs");
        c.Eq("Process image of the outputs: Process image partition 12", Read(12, true), "outputs with a partition");
        c.Eq("Process image of the outputs: None", Read(65535, true), "no process image");
        c.Eq("Process image of the inputs: Process image of the servo OB", Read(32768, false), "servo");
        c.Eq("Process image of the inputs: Process image of the fail-safe program", Read(33024, false), "fail-safe");
        c.Eq("Process image of the inputs: code 40000", Read(40000, false), "unknown");
        c.Done();
    }

    /// <summary>The CPU has the IP address of a device only when it is set in the project; the interface of a device is a plain submodule. Its update time is automatic, manual or manual and adapted to the send clock.</summary>
    [Test]
    public static void InterfaceOfDevice()
    {
        var c = new Check("IP address and update time of a device");
        string Origin(bool project, string links = "")
        {
            var name = (2u, (byte[])[.. H.Bytes("A201 000D 0100 0000 0005 0000"), .. "box-1"u8.ToArray()]);
            var device = Object(Ids.Device, (Ids.Name, Text("Box_1")), (Ids.DeviceIdent, Blob("0000 0000 0000 0102 0A0B")));
            device.Children.Add(Object(Ids.NetworkParameters, (Ids.NetworkSettings, project ? Sparse((1, H.Bytes("3000 0010 0100 0000 C0000207 FFFFFF00 C0000207")), name) : Sparse(name))));
            var head = Module("Box_1", Part(Ids.HeadSubmodule, "Box_1", 0, 1, 269, "ABC-1               "));
            var port = Part(Ids.Submodule, "Interface", 0, 0x8000, 270, "");
            if (links.Length > 0) port.Attributes[Ids.Records] = Sparse((0x17081 + 1, H.Bytes(links)));
            head.Children.Add(port);
            device.Children.Add(head);
            var system = Object(Ids.IoSystem, (Ids.Name, Text("IO system")));
            system.Children.Add(device);
            var root = Object(Ids.Station);
            root.Children.Add(system);
            var read = HardwareReader.Read([root], [], []).IoSystems.Single().Devices.Single();
            return $"{read.Network.IpAddress} {Value(read.Modules.Single().WithSubmodules().Single(m => m.HardwareId == 270), "IpProtocolSelection")}";
        }
        c.Eq("192.0.2.7 Project", Origin(true), "address in the project");
        c.Eq(" OtherPath", Origin(false), "no address in the project");
        const string Links = "7081001401000000000000010001800100000001" + "00008001";
        c.Eq("192.0.2.7 Project", Origin(true, Links), "optional devices");
        c.Eq("192.0.2.7 ViaIoController", Origin(true, Links.Replace("708100140100" + "0000", "708100140100" + "0036", StringComparison.Ordinal)), "an IO system for multiple use");
        foreach (var (stored, shown) in new[] { ("0", "PnUpdateTimeAutoCalculation=True"), ("1", "PnUpdateTimeAutoCalculation=False PnUpdateTimeAdaption=False"), ("2", "PnUpdateTimeAutoCalculation=False PnUpdateTimeAdaption=True") })
        {
            List<HardwareParameter> read = [];
            SettingRecords.DeviceInterface(new() { [1031] = stored }, read);
            c.Eq(shown, string.Join(" ", read.Select(p => $"{p.Id}={p.RawValue}")), "update time, stored as " + stored);
        }
        c.Done();
    }

    /// <summary>The central rail, the rack of a device and the name servers in the record of older firmware.</summary>
    [Test]
    public static void Racks()
    {
        var c = new Check("racks");
        static ulong Extended(int n) => 1UL << 56 | (uint)n;
        PObject Device(string name, string type, int id) => Object(Ids.Device, (Ids.Name, Text(name)), (Ids.DeviceIdent, Blob("0000 0000 0000 0102 0A0B")), (Ids.SubmoduleProperties,
            new PValue { Datatype = S7Datatype.Blob, Scalar = Encoding.UTF8.GetBytes($"2;#{Extended(2)}=\"{type}\"#{Extended(3)}=\"{id}\"#{Extended(9)}=\"Rack of {name}\"") }));
        var system = Object(Ids.IoSystem, (Ids.Name, Text("IO system")));
        system.Children.Add(Device("A", "S71500\\RACK\\MDD_6ES5xx-xxxxx-xxxx_1.0", 263));
        system.Children.Add(Device("B", "ET200SP\\RACK\\MDD_ET200SP-Rack_1.0", 267));
        system.Children.Add(Object(Ids.Device, (Ids.Name, Text("C"))));
        var station = Object(Ids.CentralDevice, (Ids.Name, Text("Station_1")), (Ids.TypeName, Text("S7-1500/ET200MP station")));
        var rail = Object(Ids.Rack, (Ids.Name, Text("Rail_0")));
        rail.RelationId = 0x100;
        station.Children.Add(rail);
        var root = Object(Ids.Station);
        root.Children.AddRange([station, system]);
        var configuration = HardwareReader.Read([root], [], []);
        c.Eq("Rail_0 6ES7 590-1***0-0AA0 256", string.Join("|", configuration.Racks.Select(r => $"{r.Name} {r.OrderNumber} {r.HardwareId}")), "central rail");
        c.Eq("Rack of A 6ES7 590-1***0-0AA0 263|Rack of B  267|", string.Join("|", configuration.IoSystems.Single().Devices.Select(d => d.Rack is { } r ? $"{r.Name} {r.OrderNumber} {r.HardwareId}" : "")),
            "racks of the devices");
        var slave = Device("D", "ET200SP\\RACK\\MDD_ET200SP-Rack_1.0", 300);
        PObject Plugged(string name, int id) => Object(Ids.Module, (Ids.Name, Text(name)), (Ids.HardwareId, Number(id)), (Ids.Position, Place(0, 0)));
        slave.Children.AddRange([Plugged("Head", 299), Plugged("Rail", 300)]);
        var own = Object(Ids.IoSystem, (Ids.Name, Text("DP system")));
        own.Children.Add(slave);
        var other = Object(Ids.Station);
        other.Children.Add(own);
        c.Eq("Head", string.Join("|", HardwareReader.Read([other], [], []).IoSystems.Single().Devices.Single().Modules.Select(m => m.Name)), "the rail of a slave is no module");
        c.True(configuration.ToText().Contains("rack Rail_0", StringComparison.Ordinal) && configuration.ToText().Contains("rack Rack of B", StringComparison.Ordinal), "text");
        c.Eq("Rail_0", configuration.ToJson()["racks"]![0]!["name"]!.GetValue<string>(), "JSON");
        var p = new List<HardwareParameter>();
        c.Eq(true, SettingRecords.Decode(0x23014, H.Bytes("3018 000C 0100 0000 0000 0004 C000 0209"), profibus: false, p), "name servers of older firmware");
        c.Eq("192.0.2.9", p.Single().Value, "address of the name server");
        c.Done();
    }

    /// <summary>OPC UA, time synchronization, name servers, media redundancy and configuration control of a CPU.</summary>
    [Test]
    public static void Services()
    {
        var c = new Check("services of the CPU");
        PObject Cpu(bool server, string timeServers, string role)
        {
            var main = Part(Ids.CpuSubmodule, "PLC_1", 1, 1, 50, "6ES7 516-3AN02-0AB0");
            main.Attributes[Ids.Records] = Sparse((0x3015, H.Bytes("301800140100 0000 0000 0004 C0000205 0000 0004 C0000206")),
                (0x401E, H.Bytes("401D000C0100 000000 06 686F73742D61")),
                (0x4020, H.Bytes("401F00200100 0000 0003 0000 0000401D 00000001 0000401E 00000004 00003014 00000001")));
            main.Attributes[Ids.IdentificationRecords] = Sparse((0xAFF2, H.Bytes("002100380100" + Hex("Plant A", 32) + Hex("Hall 2", 22))), (0xAFF3, H.Bytes("002200120100" + Hex("2026-01-02 03:04", 16))),
                (0xAFF4, H.Bytes("002300380100" + Hex("", 54))));
            var web = Part(Ids.WebServer, "Web", 1, 2, 52);
            foreach (uint id in new[] { Ids.WebServerOff, Ids.WebServerHttpsOnly, Ids.WebServerAutomaticUpdate }) web.Attributes[id] = Number(0);
            if (server) web.Attributes[Ids.WebServerStartPage] = Text("app/index.html");
            var ua = Part(Ids.OpcUa, "OPC UA_1", 1, 254, 51);
            ua.Attributes[Ids.OpcUaApplication] = Text("app-a");
            foreach (var (id, value) in new[] { (Ids.OpcUaServer, server ? 1 : 0), (Ids.OpcUaPort, 4841), (Ids.OpcUaPublishing, 700), (Ids.OpcUaSampling, 500) }) ua.Attributes[id] = Number(value);
            ua.Attributes[Ids.OpcUaSettings] = Sparse((4, H.Bytes("5542 0004 0010 0001 01 000080E8 00000000000000 012C")), (2, H.Bytes("5542 0002 0005 0001 01 000A")), (5, H.Bytes("5542 0005 0006 0001 01 000001")),
                (7, H.Bytes("5542 0007 0009 0001 00000001 41 42 00")), (8, H.Bytes("5542 0008 0006 0001 00000001")),
                (1, H.Bytes("5542 0001 0012 0002 00000003 00000061 01 01 01 0000000000")),
                (3, H.Bytes("5542 0003 0034 0001 00 01 00001388 0000003D 00000015 0000223D 000006F1 00000000")));
            var pn = Part(Ids.Interface, "PROFINET interface_1", 1, 0x8000, 60);
            pn.Attributes[Ids.SubmoduleProperties] = new PValue { Datatype = S7Datatype.Blob, Scalar = Encoding.UTF8.GetBytes("2;#1049=\"1:False\"#1083=\"1:True\"") };
            pn.Attributes[Ids.Records] = Sparse((0x8053, H.Bytes(role)));
            var network = Object(Ids.NetworkParameters);
            network.Attributes[Ids.NetworkSettings] = Sparse([(0x1001, H.Bytes("300000100100 0000 C0000201 FFFFFF00 C00002FE")),
                (0x1002, H.Bytes(server ? "300600080101 0000 0001 0000" : "300600080101 0000 FFFF 0000")), .. server ? new[] { (0x3003u, H.Bytes("300800080100 0000 0100 0000")) } : [],
                .. timeServers.Length > 0 ? new[] { (0x1006u, H.Bytes(timeServers)) } : []]);
            pn.Children.Add(network);
            var controller = Object(Ids.CentralController, (Ids.ConfigurationControl, Number(1)));
            var cpu = Module("PLC_1", main, web, ua, pn);
            cpu.ClassId = Ids.Cpu;
            cpu.Children.Add(controller);
            var station = Object(Ids.CentralDevice);
            station.Children.Add(cpu);
            var root = Object(Ids.Station);
            root.Children.Add(station);
            return root;
        }
        static string Hex(string text, int length) => Convert.ToHexString(Encoding.ASCII.GetBytes(text.PadRight(length)));
        string Read(PObject root, string part, params string[] ids)
        {
            var m = HardwareReader.Read([root], [], []).Modules.Single();
            var at = part.Length == 0 ? m : m.Submodules.Single(s => s.Name == part);
            return string.Join(' ', ids.Select(id => Value(at, id) ?? "-"));
        }
        const string servers = "800000300101 0000 100100280100 0000 0201 0200 00000014 100200180101 0000 0002 0001 0004 0000 C0000207 0004 0000 C0000208", none = "800000200101 0000 100100180100 0000 0201 0200 0000000A 100200080101 0000 0000 0004";
        const string ring = "0211002C0101 0001 023100240100 0000 00112233445566778899AABBCCDDEEFF 0002 0000 0B 6D7270646F6D61696E2D31", single = "021100240100 0000 00112233445566778899AABBCCDDEEFF 0001 0000 0B 6D7270646F6D61696E2D31";
        var cpu = Cpu(true, servers, ring);
        c.Eq("True Project 192.0.2.5,192.0.2.6 2", Read(cpu, "", "ConfigurationControl", "PnDnsConfigNameResolve", "PnDnsConfiguration", "TimeSynchronizationNtpV2"), "CPU");
        c.Eq("True 2 host-a 1 -", Read(cpu, "", "HostAndDomainnameActive", "HostnameConfiguration", "Hostname", "DomainConfiguration", "Domain"), "host name and domain");
        c.Eq("Plant A|Hall 2|2026-01-02 03:04|-|1|app|index.html", string.Join('|', new[] { "PlantDesignation", "LocationIdentifier", "InstallationDate", "AdditionalInformation", "WebserverEntryPage", "WebserverApplicationName", "WebserverDefaultHTMLPage" }
            .Select(id => Read(cpu, "", id))), "identification data and start page");
        c.Eq("Dhcp MacAddress OtherPath -", $"{Read(cpu, "PROFINET interface_1", "IpProtocolSelection", "DhcpSupportedMode")} {Read(Cpu(false, "", single), "PROFINET interface_1", "IpProtocolSelection", "DhcpSupportedMode")}", "origin of the IP address");
        foreach (var (check, shown) in new[] { ("00000003", "Manager True True False"), ("00000000", "Manager False True False") })
        {
            var ringed = Cpu(false, "", ring);
            var owner = ringed.Children.Single().Children.Single();
            const string domain = "00112233445566778899AABBCCDDEEFF";
            owner.Children.Single(p => p.ClassId == Ids.Interface).Attributes[Ids.Records] = Sparse((0x8052, H.Bytes("021300200101 0001 023300180100 0000" + domain + check)), (0x8053, H.Bytes(ring)));
            owner.Children.Add(Part(Ids.Port, "P1", 1, 0x8001, 91));
            owner.Children.Add(Part(Ids.Port, "P2", 1, 0x8002, 92));
            owner.Children[^2].Attributes[Ids.Records] = Sparse((0x8054, H.Bytes("021400140101 0100" + domain)));
            var network = HardwareReader.Read([ringed], [], []).Modules.Single().Submodules.Single(s => s.Name == "PROFINET interface_1");
            c.Eq(shown, $"{Value(network, "MediaRedundancyRole")} {Value(network, "MrpDiagnosticInterrupts")} {Value(network.Submodules[0], "RingPort")} {Value(network.Submodules[1], "RingPort")}", "ring ports and diagnostics");
        }
        string Role(params (int, byte[])[] records)
        {
            var p = new List<HardwareParameter>();
            SettingRecords.Interface(Object(Ids.Submodule, (Ids.HardwareId, Number(300))), [.. records], true, false, p);
            return string.Join(' ', p.Where(x => x.Id == "SyncRole" || x.Name == "Sync domain").Select(x => x.Value));
        }
        c.Eq("Sync slave sync-a", Role((0x802D, H.Bytes("020300370102 0000 00112233445566778899AABBCCDDEEFF 00000000 00000000 000003E8 000003C0 0004 0006 0002 0000 0001 00 FF 06 73796E632D61"))), "synchronization of a device");
        c.Eq("Not synchronized", Role(), "device without synchronization");
        c.Eq("True False True False True True", Read(cpu, "OPC UA_1", "OpcUaDiagnosticsServerStatusChangedActive", "OpcUaDiagnosticsSubscriptionsStatusChangedActive", "OpcUaDiagnosticsSecurityChecksFailedActive",
            "OpcUaDiagnosticsClientRequestsFailedActive", "OpcUaDiagnosticsSessionStatusChangedActive", "OpcUaDeprecatedTypeDictionary"), "events of the OPC UA diagnostics");
        c.Eq("True 192.0.2.7,192.0.2.8 20 True False Manager", Read(cpu, "PROFINET interface_1", "TimeSynchronizationNtp", "TimeSynchronizationServers",
            "TimeSynchronizationUpdateInterval", "UseRouter", "PnDeviceNameAutoGeneration", "MediaRedundancyRole"), "interface");
        string[] limits = ["OpcUaServer", "OpcUaClient", "OpcUaPort", "OpcUaMinimumSamplingInterval", "OpcUaMinimumPublishingInterval", "OpcUaMaxSessionTimeout", "OpcUaMaxSessions", "OpcUaMaxRegisteredNodes",
            "OpcUaMaxMonitoredItems", "OpcUaStandardServerInterface", "OpcUaSecurityPolicies", "OpcUaPasswordAuthentication", "OpcUaDiagnosticsSummarizeMessagesActive", "OpcUaDiagnosticsSummarizeInterval"];
        c.Eq("app-a True True", Read(cpu, "OPC UA_1", "OpcUaApplicationName", "OpcUaAlarmsAndConditionsEnable", "OpcUaAlarmsAndConditionsAcknowledgeActive"), "name of the OPC UA server and alarms");
        c.Eq("1 AB True", Read(cpu, "OPC UA_1", "OpcUaServerCertificateSettings", "OpcUaServerCertificatesGroupName", "OpcUaServerGDSPushActive"), "server certificate while the CPU runs");
        c.Eq("True True 4841 500 700 61 21 8765 1777 False 97 True True 33", Read(cpu, "OPC UA_1", limits), "OPC UA");
        cpu = Cpu(false, none, single);
        c.Eq("False True - - - - - - - - - - - -", Read(cpu, "OPC UA_1", limits), "OPC UA server switched off");
        c.Eq("1 False - 10 Client", $"{Read(cpu, "", "TimeSynchronizationNtpV2")} {Read(cpu, "PROFINET interface_1", "TimeSynchronizationNtp", "TimeSynchronizationServers", "TimeSynchronizationUpdateInterval", "MediaRedundancyRole")}", "NTP servers set at the device");
        c.Eq("0 False", $"{Read(Cpu(false, "", single), "", "TimeSynchronizationNtpV2")} {Read(Cpu(false, "", single), "PROFINET interface_1", "TimeSynchronizationNtp")}", "no time synchronization");
        const string behind = "800000280101 0000 1001000C0100 0000 0201 0200 0000000A 100200100101 0000 0001 0001 0004 0000 C0000207", without = "800000280101 0000 1001000C0100 0000 0201 0200 0000000A 100200100100 0000 0001 0000 0004 0000 C0000207";
        c.Eq("2 True 192.0.2.7", $"{Read(Cpu(false, behind, single), "", "TimeSynchronizationNtpV2")} {Read(Cpu(false, behind, single), "PROFINET interface_1", "TimeSynchronizationNtp", "TimeSynchronizationServer1")}", "origin of the NTP servers behind the settings");
        c.Eq("- True", $"{Read(Cpu(false, without, single), "", "TimeSynchronizationNtpV2")} {Read(Cpu(false, without, single), "PROFINET interface_1", "TimeSynchronizationNtp")}", "NTP servers without a stated origin");
        c.Done();
    }

    [Test]
    public static void ValueTexts()
    {
        var c = new Check("texts of values");
        c.Eq("None, Basic256Sha256 - Sign, Basic256Sha256 - Sign & Encrypt", ParameterTexts.Value("OpcUaSecurityPolicies", "97"), "security policies");
        c.Eq("No policy enabled", ParameterTexts.Value("OpcUaSecurityPolicies", "0"), "no security policy");
        c.Eq("Aes256Sha256RsaPss - Sign & Encrypt, 16#1000", ParameterTexts.Value("OpcUaSecurityPolicies", "5120"), "unknown security policy");
        c.Eq("Thermocouple", ParameterTexts.Value("OperatingType", "10"), "own text");
        c.Eq("8x", ParameterTexts.Value("Smoothing", "7"), "text of the enumeration");
        c.Eq("\u00B12.5 V", ParameterTexts.Value("OperatingRange", "8"), "measuring range");
        c.Eq("6.4 ms", ParameterTexts.Value("InputDelay", "7"), "input delay");
        c.Eq("999", ParameterTexts.Value("InputDelay", "999"), "unknown value");
        c.Done();
    }

    [Test]
    public static void Layouts()
    {
        var c = new Check("layouts of parameter records");
        var layouts = ParameterLayouts.Read(new StringReader("""
            # two versions with a layout of their own, two with the same one
            M 6ES7 000-0AA00-0AA0/V1.0
            R 128 4 +
            C Input 0 2 16
            F Active 0 1 b
            F Limit 8 8 s*0.5 ?Active=True!False
            M 6ES7 000-0AA00-0AA0/V2.0
            R 128 4 -
            F Mode 0 8 1=First;2=Second
            M 6ES7 000-0BB00-0AA0/V1.0,6ES7 000-0BB00-0AA0/V1.1
            R 128 1 +
            F Active 0 1 n
            M 6ES7 000-0CC00-0AA0/V1.0
            R 128 4 +
            C Input 0 1 0
            F Limit 16 16 a
            F OperatingRange 8 8 9=11;3=16;2=46;4=40;15=53
            F MeasuringRangeResolution 0 1 u
            M 6ES7 000-0DD00-0AA0/V1.0
            R 1 1 +
            F Mode 0 8 u
            R 128 1 +
            C Input 0 1 0
            F Speed 0 8 u ?Mode=1,2!3
            M 6ES7 000-0EE00-0AA0/V1.0
            R 128 3 +
            K 100000
            F Break 8 8 z
            M 6ES7 000-0FF00-0AA0/V1.0
            R 128 4 +
            C Input 0 4 8
            F Type 0 4 u
            F Range 4 3 u
            F Break 7 1 b ?Type/Range=1/2,3/*!1/*,0/*
            F Delay 4 3 u ?Range=*!0
            C Input 0 2 16 2
            F Edge 7 1 b
            M 6ES7 000-0GG00-0AA0/V1.0
            R 128 8 +
            C Input 0 1 0
            F Limit 48 16 a
            F OperatingRange 0 8 u
            F AdjustMeasuringRange 8 8 b
            F HighLimit 16 16 s ?AdjustMeasuringRange=True!False
            F LowLimit 32 16 s ?AdjustMeasuringRange=True!False
            M 6ES7 000-0HH00-0AA0/V1.0
            R 128 2 +
            F Increments 8 8 u ?Evaluation=0!1,2
            F Increments 8 8 u*0.5 ?Evaluation=1!0,2
            F Increments 8 8 u*0.25 ?Evaluation=2!0,1
            F Evaluation 0 6 u
            F Unused 6 2 0=-;1=1
            """));
        string Decode(string order, string firmware, string hex)
        {
            var p = new List<HardwareParameter>();
            var (state, version) = ParameterLayouts.Decode(layouts, order, firmware, [(128, H.Bytes(hex))], p).Single();
            return string.Join(" ", [.. p.Select(x => $"{x.Group}.{x.Id}={x.RawValue}{x.LayoutVersion}"), state.ToString(), version]);
        }
        c.Eq("Input 0.Active=True Input 0.Limit=-1 Input 1.Active=False Decoded ", Decode("6ES7 000-0AA00-0AA0", "V1.0", "80FE0002"), "repeated fields, condition");
        c.Eq("Module.Mode=Second Partly ", Decode("6ES7 000-0AA00-0AA0", "V2.0.3", "02000000"), "layout of the version");
        c.Eq("Partly ", Decode("6ES7 000-0AA00-0AA0", "V2.0", "07000000"), "unknown value is not named");
        c.Eq("Raw ", Decode("6ES7 000-0AA00-0AA0", "V3.0", "02000000"), "other version, layouts differ: not decoded");
        c.Eq("Module.Active=TrueV1.1 Decoded V1.1", Decode("6ES7 000-0BB00-0AA0", "V3.0", "00"), "other version, same layout: marked");
        c.Eq("Raw ", Decode("6ES7 000-0BB00-0AA0", "V1.0", "0000"), "other length");
        c.Eq("Module.Break=True Decoded , Module.Break=False Decoded , Module.Break=True Partly ", string.Join(", ", new[] { "100C00", "100000", "100C01" }.Select(x => Decode("6ES7 000-0EE00-0AA0", "V1.0", x))),
            "a bit without a field that is not as known");
        string Values(string order, string hex, params string[] ids)
        {
            var p = new List<HardwareParameter>();
            var state = ParameterLayouts.Decode(layouts, order, "V1.0", [(128, H.Bytes(hex))], p).Single().State;
            return string.Join(", ", [.. p.Where(x => ids.Contains(x.Id)).Select(x => $"{x.Group} {x.Id} {x.RawValue}"), state.ToString()]);
        }
        c.Eq("Input 0 Break True, Input 0 Delay 2, Input 1 Break True, Input 1 Delay 2, Input 3 Delay 2, Input 0 Edge True, Input 2 Edge False, Decoded",
            Values("6ES7 000-0FF00-0AA0", "15350004", "Break", "Delay", "Edge"), "conditions of two attributes, any value but one, one setting for two channels");
        c.Eq("Input 0 Limit 5.732, Decoded", Values("6ES7 000-0GG00-0AA0", "0B012710E13B386F", "Limit"), "analog value in an adjusted range");
        c.Eq("Module Increments 12 Decoded, Module Increments 6 Decoded, Module Increments 3 Decoded, Partly",
            string.Join(", ", new[] { "000C", "040C", "080C", "0C0C" }.Select(x => Values("6ES7 000-0HH00-0AA0", x, "Increments", "Unused").Replace(", ", " "))), "several lines for one attribute, setting not in use");
        string Limit(string hex) => Decode("6ES7 000-0CC00-0AA0", "V1.0", hex).Split(' ').FirstOrDefault(x => x.Contains(".Limit=", StringComparison.Ordinal))?.Split('=')[1] ?? "none";
        c.Eq("10 -5 12 -200 27.35 1.5 none", string.Join(' ', new[] { "00096C00", "0009CA00", "00033600", "0002F830", "80020AAF", "00040096", "000F6C00" }.Select(Limit)), "analog values");
        string Across(string mode)
        {
            var p = new List<HardwareParameter>();
            var states = ParameterLayouts.Decode(layouts, "6ES7 000-0DD00-0AA0", "V1.0", mode.Length > 0 ? [(1, H.Bytes(mode)), (128, [7])] : [(128, [7])], p);
            return $"{p.FirstOrDefault(x => x.Id == "Speed")?.RawValue ?? "none"} {states[^1].State}";
        }
        c.Eq("7 Decoded, none Decoded, none Partly, none Partly", string.Join(", ", new[] { "02", "03", "04", "" }.Select(Across)),
            "condition in another record: holds, does not hold, value not known, record missing");
        // a channel that is switched off has no range, so what depends on the range does not apply either; an unknown range stays open
        var ranges = ParameterLayouts.Read(new StringReader("M 6ES7 000-0RR00-0AA0/V1.0\nR 128 2 +\nK 0000\nF OperatingType 0 4 u\nF OperatingRange 4 4 1=11 ?OperatingType=1!0\nF DiagnosticsWireBreak 15 1 b ?OperatingRange=11!10"));
        foreach (var (hex, state) in new[] { ("1101", HardwareRecordState.Decoded), ("0000", HardwareRecordState.Decoded), ("1000", HardwareRecordState.Partly), ("0002", HardwareRecordState.Partly) })
        {
            List<HardwareParameter> p = [];
            c.Eq(state, ParameterLayouts.Decode(ranges, "6ES7 000-0RR00-0AA0", "V1.0", [(128, H.Bytes(hex))], p).Single().State, "channel " + hex);
            c.Eq(hex == "1101", p.Any(x => x.Id == "DiagnosticsWireBreak"), "wire break " + hex);
        }
        var halves = ParameterLayouts.Read(new StringReader("M 6ES7 000-0UU00-0AA0/V1.0\nR 128 2 +\nK 0000\nF IncrementsPerRevolution 0 16 w*0.5"));
        List<HardwareParameter> whole = [];
        ParameterLayouts.Decode(halves, "6ES7 000-0UU00-0AA0", "V1.0", [(128, H.Bytes("96F1"))], whole);
        c.Eq("19320", whole.Single().RawValue, "38641 steps with two edges for each increment");
        c.Eq("True False False", $"{NetworkBlocks.IsIsochronous(H.Bytes("0204000401000000"))} {NetworkBlocks.IsIsochronous(H.Bytes("02040000000010000624"))} {NetworkBlocks.IsIsochronous(H.Bytes("0204002001000000"))}", "times of the send clock, record of a motor starter, block that is cut off");
        c.Eq("True True False False True False", string.Join(' ', new[] { ("6ES7 155-6AU01-0CN0", "V4.2"), ("6ES7 155-5AA00-0AC0", "V4.4"), ("6ES7 155-5AA00-0AA0", "V4.0"), ("6ES7 155-6AU01-0BN0", "V4.2"), ("6ES7 155-5MU00-0CN0", "V5.2"), ("6ES7 155-5MU00-0CN0", "V5.1") }
            .Select(x => SettingRecords.HasIsochronousMode(x.Item1, x.Item2))), "head modules with isochronous mode");
        // position inputs: a linear scale and a rotary encoder, the third channel counts
        List<HardwareParameter> encoders = [.. new[] { "269", "269", "278" }.Select((m, i) => ParameterTexts.Create($"Channel {i}", "OperatingMode", m)), ParameterTexts.Create("Channel 0", "ReferenceSpeed", "1000000")];
        SettingRecords.PositionInputs(H.Bytes("000000003E8041800000" + "010100003E80453B8000" + "000000003E8041800000"), encoders);
        c.Eq("0 7, 0 16 m/min, 0 16000 nm, 0 16000 nm, 1 8, 1 3000 rpm", string.Join(", ", encoders.Where(p => p.Id != "OperatingMode").OrderBy(p => p.Group).ThenBy(p => p.Id == "EncoderType" ? 0 : p.Id == "ReferenceSpeed" ? 1 : 2)
            .Select(p => $"{p.Group[^1]} {p.RawValue} {p.Unit}".TrimEnd())), "encoders of the position inputs");
        // two or four edges for each increment divide the distance, a scale has no settings for a turn
        List<HardwareParameter> scale = [.. new[] { ("OperatingMode", "269"), ("SignalType", "3"), ("SignalEvaluation", "2"), ("StepsPerRevolution", "1"), ("NumberOfRevolutions", "0") }.Select(x => ParameterTexts.Create("Channel 0", x.Item1, x.Item2))];
        SettingRecords.PositionInputs(H.Bytes("0000000009C441480000"), scale);
        c.Eq("OperatingMode 269, SignalType 3, SignalEvaluation 2, EncoderType 7, ReferenceSpeed 12.5, DistanceBetweenIncrements 2500, FineResolutionIncrementDistance 625",
            string.Join(", ", scale.Select(p => $"{p.Id} {p.RawValue}")), "linear scale with four edges");
        // limits of a temperature: in the stated resolution, otherwise hundredths in the climatic ranges, tenths with the coefficient 0.006170, counted from the centre of a scaled range
        var limits = ParameterLayouts.Read(new StringReader("M 6ES7 000-0TT00-0AA0/V1.0\nR 128 6 +\nK 000000000000\nF OperatingRange 0 8 u\nF MeasuringTemperatureCoefficient 8 8 u\nF MeasuringRangeCenter 16 8 s ?OperatingRange=46!44\nF ScalableMeasuringRange 40 1 b\nF MeasuringRangeResolution 41 7 u\nF Limit 24 16 a"));
        foreach (var (hex, expected) in new[] { ("2C0700138800", "50"), ("2C120001F400", "50"), ("2E040007D000", "200"), ("2E040507D000", "200"), ("2E040507D080", "25"), ("2E04EC53FC82", "1.5") })
        {
            List<HardwareParameter> p = [];
            ParameterLayouts.Decode(limits, "6ES7 000-0TT00-0AA0", "V1.0", [(128, H.Bytes(hex))], p);
            c.Eq(expected, p.Single(x => x.Id == "Limit").RawValue, "limit " + hex);
        }
        // a scaled range without a known centre: no limit instead of a wrong one
        List<HardwareParameter> unknown = [];
        ParameterLayouts.Decode(ParameterLayouts.Read(new StringReader("M 6ES7 000-0TT00-0AA0/V1.0\nR 128 6 +\nK 000000000000\nF OperatingRange 0 8 u\nF ScalableMeasuringRange 40 1 b\nF Limit 24 16 a")),
            "6ES7 000-0TT00-0AA0", "V1.0", [(128, H.Bytes("2E040507D080"))], unknown);
        c.True(unknown.TrueForAll(x => x.Id != "Limit"), "limit of a scaled range without a centre");
        // bit 2 in front of the two bits from bit 6 on: one number of three bits, both places count as read
        var groups = ParameterLayouts.Read(new StringReader("M 6ES7 000-0SS00-0AA0/V1.0\nR 128 1 +\nK 00\nF ConfigurationDQOrDIGroup2 2,6 2 0=0;1=2;2=1;4=3"));
        string Group(string hex)
        {
            List<HardwareParameter> p = [];
            var state = ParameterLayouts.Decode(groups, "6ES7 000-0SS00-0AA0", "V1.0", [(128, H.Bytes(hex))], p).Single().State;
            return $"{p.SingleOrDefault()?.RawValue ?? "none"} {state}";
        }
        c.Eq("0 Decoded, 2 Decoded, 1 Decoded, 3 Decoded, none Partly, 0 Partly", string.Join(", ", new[] { "00", "01", "02", "20", "21", "80" }.Select(Group)), "single bit in front of a field");
        bool AddressText(string inner, int number = 237) =>
            ParameterLayouts.IsAddressText(number, System.Text.Encoding.Latin1.GetBytes($"<?xml version=\"1.0\"?>\r\n<freetels version=\"2.0\">{inner}</freetels> \0"));
        const string Io = "<iotg name=\"$1.1\" id=\"01\" type=\"T\" logAddrOut=\"0\" outLng=\"32\" logAddrIn=\"0\" inLng=\"26\"></iotg>";
        c.Eq("True False False False False", $"{AddressText(Io)} {AddressText(Io, 128)} {AddressText(Io.Replace("inLng", "other"))} {AddressText(Io + Io)} {AddressText("<iotg>")}",
            "text that repeats the addresses: known, other record, other attribute, two modules, no XML");
        var counters = ParameterLayouts.Read(new StringReader("M 6ES7 000-0KK00-0AA0/V1.0\nR 128 1 +\nC Channel 0 1 8\nF OperatingMode 6 2 0=-;1=1"));
        string Mode(string hex)
        {
            var p = new List<HardwareParameter>();
            ParameterLayouts.Decode(counters, "6ES7 000-0KK00-0AA0", "V1.0", [(128, H.Bytes(hex))], p);
            return string.Join(' ', p.Select(x => $"{x.Value}={x.Id}"));
        }
        c.Eq("Technology object or manual operation=|Fast=OperatingMode", $"{Mode("00")}|{Mode("01")}", "operating mode the record does not tell exactly");
        string Exact(string? options)
        {
            var p = new List<HardwareParameter>();
            ParameterLayouts.Decode(counters, "6ES7 000-0KK00-0AA0", "V1.0", [(128, H.Bytes("00"))], p);
            SettingRecords.CounterModes(options is null ? [] : new() { [14] = options }, p);
            return $"{p.Single().Value}={p.Single().RawValue}";
        }
        c.Eq("Technology object=277|Manual operation by the user program=278|Technology object or manual operation=|Technology object or manual operation=|Technology object or manual operation=",
            $"{Exact("AAAA")}|{Exact("AgAA")}|{Exact("BAAA")}|{Exact("?")}|{Exact(null)}", "operating mode out of the property of the module");
        string Effective(string options)
        {
            var p = new List<HardwareParameter> { new("Channel 0", "Operating mode", "Technology object or manual operation", "", "", "") };
            foreach (string id in new[] { "ReactionToCpuStop", "SubstituteValueDQ0", "DiagnosticsInterrupt", "CountingHighLimit" }) p.Add(ParameterTexts.Create("Channel 0", id, "1"));
            p.Add(ParameterTexts.Create("Channel 1", "CountingHighLimit", "1"));
            SettingRecords.CounterModes(new() { [14] = options }, p);
            return string.Join(' ', p.Select(x => x.Group[^1..] + x.Id));
        }
        c.Eq("0OperatingMode 0ReactionToCpuStop 0SubstituteValueDQ0 0DiagnosticsInterrupt 1CountingHighLimit|0OperatingMode 0ReactionToCpuStop 0SubstituteValueDQ0 0DiagnosticsInterrupt 0CountingHighLimit 1CountingHighLimit",
            $"{Effective("AAAA")}|{Effective("AgAA")}", "settings that a technology object replaces");
        // address, text, password checksum (set, empty, checksum of an empty password), large number, any other number, reciprocal
        var kinds = ParameterLayouts.Read(new StringReader("M 6ES7 000-0LL00-0AA0/V1.0\nR 128 32 +\nF IpAddress 0 32 i\nF DeviceName 32 32 t\nF UserPasswordSet 64 128 p\nF Limit 192 32 s\nF NotchFilterActive 224 16 0=True;*=False\nF Rate 240 16 q*1000"));
        string Kinds(string password)
        {
            var p = new List<HardwareParameter>();
            byte[] data = H.Bytes("C000020A" + "61620000" + password + "0493AFCC" + "0007" + "0014");
            ParameterLayouts.Decode(kinds, "6ES7 000-0LL00-0AA0", "V1.0", [(128, data)], p);
            string shown = Convert.ToHexString(ParameterLayouts.WithoutPasswords(kinds, "6ES7 000-0LL00-0AA0", "V1.0", 128, data));
            return $"{string.Join(' ', p.Select(x => x.Value))} {shown.Contains(password, StringComparison.Ordinal) && password.Trim('0').Length > 0}";
        }
        c.Eq("192.0.2.10 ab Set 76787660 Enabled 50 False", Kinds("00112233445566778899AABBCCDDEEFF"), "password that is set");
        c.Eq("192.0.2.10 ab Not set 76787660 Enabled 50 False", Kinds("D41D8CD98F00B204E9800998ECF8427E"), "checksum of an empty password");
        c.Eq("192.0.2.10 ab Not set 76787660 Enabled 50 False", Kinds(new string('0', 32)), "no password");
        c.Done();
    }

    [Test]
    public static void ModuleTypeNames()
    {
        var c = new Check("type names of modules");
        c.Eq("AI 8xHART HF, CM PtP RS232 BA, DI 16x24VDC BA, ", string.Join(", ", ModuleNames.Find("SM_6ES7_531_7TF00_0AB0_TypeName", "6ES7 531-7TF00-0AB0"), ModuleNames.Find("", "6ES7 540-1AD00-0AA0"),
            ModuleNames.Find("DI 16x24VDC BA", "6ES7 540-1AD00-0AA0"), ModuleNames.Find("undefined", "")), "name of the CPU, placeholder, none");
        c.Eq("F-DI SIPLUS|F-DI SIPLUS RAIL|F-DI|DI SIPLUS|CM PtP RS232 HF SIPLUS RAIL", string.Join("|", ModuleNames.Find("F-DI ", "6AG1 000-0AA00-0AA0"), ModuleNames.Find("F-DI", "6AG2 000-0AA00-0AA0"),
            ModuleNames.Find("F-DI", "6ES7 000-0AA00-0AA0"), ModuleNames.Find("DI", "6AG1 000-0AA00-0AA0"), ModuleNames.Find("", "6AG2 541-1AD00-4AB0")), "modules of the SIPLUS series");
        c.Eq("CM PtP RS232 HF|AI Energy Meter CT HF|", $"{ModuleNames.OfType("6ES7 541-1AD00-0AB0")}|{ModuleNames.OfType("6ES7 134-6PA01-0CU0")}|{ModuleNames.OfType("6ES7 000-0AA00-0AA0")}", "name of an article number, of a renamed one, of an unknown one");
        List<HardwareIoSystem> systems = [new() { Devices = [new() { Modules = [new() { OrderNumber = "6ES7 131-6BF00-0CA0" }, new() { OrderNumber = "6ES7 131-6BH01-0BA0" }] }] }];
        HardwareReader.AddTypeNames([new() { OrderNumber = "6ES7 131-6BF00-0CA0", TypeName = "DI 8x24VDC HF" }], systems);
        c.Eq("DI 8x24VDC HF|", string.Join('|', systems[0].Devices[0].Modules.Select(m => m.TypeName)), "module without access: name of another one of the same type");
        c.Done();
    }

    [Test]
    public static void ProfibusAddresses()
    {
        var c = new Check("PROFIBUS address of an interface");
        HardwareModule Interface(params (uint, byte[])[] records) => Read(0, records);
        HardwareModule Read(uint system, params (uint, byte[])[] records) => ReadWith(system, false, records);
        HardwareModule ReadWith(uint system, bool slave, params (uint, byte[])[] records)
        {
            var o = Part(Ids.Interface, "DP interface_1", 1, 0x8000, 60);
            o.Attributes[Ids.NetworkType] = Number(2);
            if (system != 0) o.Relations[Ids.IoSystemOfInterface] = system;
            if (records.Length > 0) o.Attributes[Ids.Records] = Sparse(records);
            var station = Object(Ids.CentralDevice);
            station.Children.Add(Module("CM_1", Part(Ids.CpuSubmodule, "CM_1", 1, 1, 59), o));
            var root = Object(Ids.Station);
            root.Children.Add(station);
            if (slave)
            {
                var master = Object(Ids.IoSystem);
                master.Relations[Ids.InterfaceOfIoSystem] = o.RelationId;
                master.Children.Add(Object(Ids.IoDevice));
                root.Children.Add(master);
            }
            return HardwareReader.Read([root], [], []).Modules.Single().Submodules.Single();
        }
        c.Eq("PROFIBUS 10", Interface((0x2101, H.Bytes("2100 0008 0100 0000 000A 0000"))) is { Network: { } n } ? $"{n.Kind} {n.ProfibusAddress}" : "", "address in the record of the station, not the type of the network");
        c.Eq("PROFIBUS ", Interface() is { Network: { } x } ? $"{x.Kind} {x.ProfibusAddress}" : "", "no record, no address");
        var address = (0x2101u, H.Bytes("2100 0008 0100 0000 000A 0000"));
        c.Eq("DP master|IoController", $"{Read(0x200, address).Parameters.FirstOrDefault(p => p.Id == "InterfaceOperatingMode")?.Value}|{Value(Interface(address), "InterfaceOperatingMode")}", "operating mode with and without a master system");
        c.Eq("IoDevice", Value(ReadWith(0x200, true, address), "InterfaceOperatingMode"), "operating mode of a slave of another master");
        string Errors(bool cp)
        {
            var p = new List<HardwareParameter>();
            var o = Object(Ids.Interface, (Ids.SubmoduleProperties, new PValue { Datatype = S7Datatype.Blob, Scalar = Encoding.UTF8.GetBytes("2;#1065=\"1\"") }), (Ids.SuppressedInterfaceErrors, Number(0)));
            SettingRecords.Interface(o, [], false, cp, p);
            return p.FirstOrDefault(x => x.Id == "DiagnosticsCommunicationError")?.RawValue ?? "-";
        }
        c.Eq("True -", $"{Errors(false)} {Errors(true)}", "communication errors: known for the CPU, not for a communications processor");
        c.Done();
    }

    /// <summary>The list of monitored limits of an energy meter, with made-up values.</summary>
    [Test]
    public static void EnergyMeterLimits()
    {
        var c = new Check("limits of the energy meters");
        static (bool, string) Read(string orderNumber, string record, bool connected = true)
        {
            var p = new List<HardwareParameter>();
            if (connected) p.Add(ParameterTexts.Create("Module", "ConnectionType", "2"));
            bool known = EnergyMeterRecords.Decode(orderNumber, 129, H.Bytes(record), p);
            return (known, string.Join("; ", p.Where(x => x.Group.StartsWith("Limit", StringComparison.Ordinal) && x.RawValue != "False").Select(x => $"{x.Group} {x}")) + $" ({p.Count(x => x.RawValue == "False" && x.Id.EndsWith("LimitMonitoringActive", StringComparison.Ordinal))} off)");
        }
        const string Two = "000A 0200 000D 80 05 C2C80000 0300  0005 F1 02 43960000 0A00";
        c.Eq((true, "Limit 1 Monitoring: Enabled; Limit 1 Measured variable: Active power L1; Limit 1 Violated when: The value is above the limit; Limit 1 Limit: -100 W; Limit 1 Hysteresis: 5 %; Limit 1 Delay: 3 s; "
            + "Limit 2 Monitoring: Enabled; Limit 2 Measured variable: Voltage L2-L3; Limit 2 Violated when: The value is below the limit; Limit 2 Limit: 300 V; Limit 2 Hysteresis: 2 %; Limit 2 Delay: 10 s; "
            + "Limit 2 Gate for the monitoring: Enabled; Limit 2 Hardware interrupt: Enabled (14 off)"), Read("6ES7 134-6PA01-0CU0", Two), "two limits");
        c.Eq((true, "Limit 1 Monitoring: Enabled; Limit 1 Measured variable: Unbalance of the voltages; Limit 1 Violated when: The value is above the limit; Limit 1 Limit: 1 %; Limit 1 Hysteresis: 2 %; Limit 1 Delay: 0 s (15 off)"),
            Read("6ES7 134-6PA20-0BD0", "000A 0100 0026 80 14 3F800000 0000  0000 00 00 00000000 0000"), "filled up with zeros, hysteresis in tenths");
        c.Eq((true, " (0 off)"), Read("6ES7 134-6PA01-0CU0", "000A 0000", false), "meter without a connection");
        c.Eq((false, " (0 off)"), Read("6ES7 134-6PA01-0CU0", "000A 0100 000D 81 05 C2C80000 0300"), "wrong number of the limit");
        c.Eq((false, " (0 off)"), Read("6ES7 134-6PA01-0CU0", "000A 0200 000D 80 05 C2C80000 0300"), "too short");
        c.Eq((false, " (0 off)"), Read("6ES7 134-6JD00-0CA1", Two), "other module");
        static string Empty(int number, string record)
        {
            List<HardwareParameter> p = [ParameterTexts.Create("Module", "ConnectionType", "2")];
            return EnergyMeterRecords.Decode("6ES7 134-6PA01-0CU0", number, H.Bytes(record), p) + ":" + string.Join(",", p.Skip(1).Select(x => $"{x.Id}={x.RawValue}"));
        }
        c.Eq("True:UserDataMappingActive=False True: True:MeasuredValueRecording1.RecordingActive=False,MeasuredValueRecording2.RecordingActive=False True: False: False:",
            string.Join(' ', Empty(130, "00010000"), Empty(131, "00020000"), Empty(134, "00AD0000"), Empty(135, "00970000"), Empty(134, "00AD0100 0003 0064 02000000"), Empty(131, "00010000")), "lists without entries");
        static string List(string orderNumber, int number, string record)
        {
            var p = new List<HardwareParameter>();
            return EnergyMeterRecords.Decode(orderNumber, number, H.Bytes(record), p) + ": " + string.Join("; ", p.Select(x => $"{x.Group}, {x}"));
        }
        c.Eq("True: Module, User data put together freely: Enabled; User data 1, From byte 2, LReal: Active energy, inflow L1 (Wh)", List("6ES7 134-6PA01-0CU0", 130, "00010100 EEFC"), "user data");
        c.Eq("True: Data record 151, From byte 2, Real: Active power L1 (W); Data record 151, From byte 6, LReal: Apparent energy, all phases (VAh); Data record 151, From byte 14, Real: Frequency (Hz)",
            List("6ES7 134-6PA01-0CU0", 135, "00970300 000D 00D6 001E"), "data record");
        c.Eq("True: Module, User data put together freely: Enabled; User data, From byte 2, Real: Unbalance of the voltages (%)", List("6ES7 134-6PA20-0BD0", 130, "00010100 0026 0000 0000"), "one list only, filled up with zeros");
        c.Eq("True: Recording 1, Recording of measured values: Enabled; Recording 1, Measured variable: Active power L1; Recording 1, Interval: 100 ms; Recording 1, Mode: Ring buffer; "
            + "Recording 1, Started by: Limit 1 violated; Recording 1, Stopped by: Output bit 0 of the control data; Recording 1, Hardware interrupt: Enabled; Recording 2, Recording of measured values: Disabled",
            List("6ES7 134-6PA01-0CU0", 134, "00AD0100 000D 0064 01 80 71 E1"), "recording");
        c.Eq("False: ", List("6ES7 134-6PA01-0CU0", 134, "00AD0300 000D 0064 01 80 71 E1"), "more recordings than the module has");
        string Name(int n, bool simple = false) => EnergyMeterVariables.Find(n, simple) is { } v ? $"{v.Name} [{v.Unit}]" : "none";
        c.Eq("Reactive power Qtot, all phases [var]", Name(38), "variable 38");
        c.Eq("Maximum: frequency [Hz]", Name(61), "variable 61");
        c.Eq("Minimum: power factor, all phases []", Name(98), "variable 98");
        c.Eq("Active energy, outflow L2 [Wh]", Name(61201), "variable 61201");
        c.Eq("Minimum: cos phi of the fundamental L3 []", Name(62377), "variable 62377");
        c.Eq("Maximum: reactive power Qtot L2 [var]", Name(62260), "variable 62260");
        c.Eq("Harmonic 40 of the current L3 [A]", Name(63879), "variable 63879");
        c.Eq("Number of violations of limit 16 []", Name(65525), "variable 65525");
        c.Eq("Reactive energy L3 [varh] / none", Name(62319, true) + " / " + Name(62319), "variable 62319");
        c.Eq("none", Name(99), "variable 99");
        c.Done();
    }

    [Test]
    public static void EnteredDeviceNames()
    {
        var c = new Check("PROFINET device names of the project");
        c.Eq("boxa_1", NetworkRecords.EnteredDeviceName("boxxaxb1d4c5") ?? "none", "stored as boxxaxb1d4c5");
        c.Eq("fox b", NetworkRecords.EnteredDeviceName("foxxxab939f") ?? "none", "stored as foxxxab939f");
        c.Eq("maxb_xa 2", NetworkRecords.EnteredDeviceName("maxxbxbxxaxa23a85") ?? "none", "stored as maxxbxbxxaxa23a85");
        c.Eq("xbox-xa", NetworkRecords.EnteredDeviceName("xbox-xa") ?? "none", "stored as xbox-xa");
        c.Eq("line_a.2 x", NetworkRecords.EnteredDeviceName("linexba.xd2xaxx8eb8") ?? "none", "stored as linexba.xd2xaxx8eb8");
        c.Eq("a!b\"c#d$e%f&g'h(i)j*k+l", NetworkRecords.EnteredDeviceName("ax1bxccxedxfexgfxigxjhxkixljxmkxnl3d65") ?? "none", "stored as ax1bxccxedxfexgfxigxjhxkixljxmkxnl3d65");
        c.Eq("a,b/c:d<e=f>g?h@i[j\\k]l", NetworkRecords.EnteredDeviceName("axobxrcxsdx4exvfxwgxyhxzix2jxukx5ld826") ?? "none", "stored as axobxrcxsdx4exvfxwgxyhxzix2jxukx5ld826");
        c.Eq("a^b`c{d}e~fägöhüißj", NetworkRecords.EnteredDeviceName("xn--axh5ebx6cx7dx9exh7efghissj5a87-ftc19cng") ?? "none", "stored as xn--axh5ebx6cx7dx9exh7efghissj5a87-ftc19cng");
        c.Eq("ab.-cd.ef-", NetworkRecords.EnteredDeviceName("ab.xqcd.efxq5c83") ?? "none", "hyphen at the edge");
        c.Eq("port-001", NetworkRecords.EnteredDeviceName("xport-0014efc") ?? "none", "reserved name");
        c.Eq("192.0.2.1", NetworkRecords.EnteredDeviceName("xd192.xd0.xd2.xd198d0") ?? "none", "address as name");
        c.Eq("a..b", NetworkRecords.EnteredDeviceName("a.x3.b9194") ?? "none", "empty part");
        c.Eq("äx_1", NetworkRecords.EnteredDeviceName("xn--xxxb12f3a-u2a") ?? "none", "umlaut and masked characters");
        c.Eq("é1", NetworkRecords.EnteredDeviceName("xn--1-9fa") ?? "none", "only an accent");
        c.Eq("xn--ab", NetworkRecords.EnteredDeviceName("xn--ab") ?? "none", "entered in the international form");
        c.Eq("ab^c", NetworkRecords.EnteredDeviceName("abxh5ec99bf") ?? "none", "character by its number");
        c.Eq("none", NetworkRecords.EnteredDeviceName("ax0b0c0a") ?? "none", "unknown code");
        c.Eq("a;b|c", NetworkRecords.EnteredDeviceName("axtbx8cfd06") ?? "none", "separators");
        c.Eq("5", NetworkRecords.EnteredDeviceName("xd5ce6a") ?? "none", "digit at the start");
        c.Eq("none", NetworkRecords.EnteredDeviceName("") ?? "none", "no name");
        c.Done();
    }

    /// <summary>Blocks of PROFINET records: each byte is either a named value or zero, else the record is not complete.</summary>
    [Test]
    public static void NetworkBlocksOfRecords()
    {
        var c = new Check("blocks of the network records");
        const string Port = "0200001C0100000000018001" + "020B00080100" + "0000000003DA" + "021E000401000003";
        var p = new List<HardwareParameter>();
        c.Eq(HardwareRecordState.Decoded, NetworkBlocks.Decode(H.Bytes(Port), p), "record of a port");
        c.Eq("986 ns|Enabled|Enabled", string.Join("|", p.Select(x => x.Value + (x.Unit.Length > 0 ? " " + x.Unit : ""))), "line delay and checks");
        c.Eq(HardwareRecordState.Partly, NetworkBlocks.Decode(H.Bytes(Port.Replace("0000000003DA", "0001000003DA", StringComparison.Ordinal)), []), "an unexpected byte");
        c.Eq(HardwareRecordState.Raw, NetworkBlocks.Decode(H.Bytes("7000000401000001"), []), "an unknown block");
        c.Eq("True False False False", string.Join(' ', new[] { (0x4005, "07001400"), (0x4005, "00140007"), (0x4005, "07001500"), (0x3005, "07001400") }
            .Select(x => NetworkRecords.IsEncrypted(x.Item1, [.. H.Bytes(x.Item2), .. new byte[16]]))), "encrypted records");
        byte[] times = H.Bytes("0204001C0100000000010003000200400007A120000B71B0000000000004DA12");
        var iso = new List<HardwareParameter>();
        c.True(NetworkBlocks.IsIsochronous(times), "a module in isochronous mode");
        c.Eq(HardwareRecordState.Decoded, NetworkBlocks.Decode(times, iso), "times of a module in isochronous mode");
        c.Eq("2 2 0.5 0.75 0 0.31797", string.Join(" ", iso.Select(x => x.Value)), "application cycle, data cycle, Ti, To, valid inputs and outputs");
        // the input data of a drive: a module without and one with an application profile
        const string Drive = "310200700100" + "00000001" + "00660100" + "00010001" + "88920000" + "00000003" + "00280100" + "00400001" + "00010000" + "00001388" + "00030003" + "0000C000"
            + "000000000000000000000000000000000000" + "0002" + "00000000" + "00010000000100000000" + "0000" + "00000000" + "00003A00" + "00010001000300070000" + "0000" + "00000000";
        var drive = new List<HardwareParameter>();
        c.Eq(true, ConnectionRecords.Decode(0x3102, H.Bytes(Drive)[6..], drive), "input data of a drive");
        c.Eq("0.1 at 0|1.3 at 7", string.Join("|", drive.Where(x => x.Name.Contains("positions", StringComparison.Ordinal)).Select(x => x.Value)), "positions of both profiles");
        c.Eq("1 X150 P2|1 X1 P2|1 X150|1.3", string.Join("|", HardwareReader.PositionText(1, 0x8002, "6SL3 210-5FB10-1UFx"), HardwareReader.PositionText(1, 0x8002),
            HardwareReader.PositionText(1, 0x8000, "6SL3210-5FE10-4UFx"), HardwareReader.PositionText(1, 3, "6SL3210-5FE10-4UFx")), "label of the interface of a servo drive");
        var client = new List<HardwareParameter>();
        const string Domain = "0231 0030 0100 0000 00112233445566778899AABBCCDDEEFF 0001 0000 0B 6D7270646F6D61696E2D31";
        c.Eq(HardwareRecordState.Decoded, NetworkBlocks.Decode(H.Bytes("0211 0038 0101 0001" + Domain + "0217 0008 0100 0014 0014 0004"), client), "ring with the times of the client");
        c.Eq("20 20 4", string.Join(' ', client.Where(x => x.Name.StartsWith("MRP client", StringComparison.Ordinal)).Select(x => x.Value)), "times of the client behind the name");
        c.Eq(HardwareRecordState.Partly, NetworkBlocks.Decode(H.Bytes("0211 0038 0101 0001" + Domain + "0218 0008 0100 0014 0014 0004"), []), "an unknown block behind the name");
        c.Eq("Decoded Partly", $"{NetworkBlocks.Decode(H.Bytes("0222000C010000000000000200000001"), [])} {NetworkBlocks.Decode(H.Bytes("0222000C010000010000000200000001"), [])}", "fiber of a port");

        // alarms of a connection: 100 ms, 3 repetitions
        p.Clear();
        c.Eq(HardwareRecordState.Decoded, NetworkBlocks.Decode(H.Bytes("310700180100000001000001889200000000000000010003C000A000"), p), "alarms");
        c.Eq("100|3|6 (high), 5 (low)", string.Join("|", p.Select(x => x.Value)), "settings of the alarms");

        // records of which nothing is shown: the hardware identifier twice, and one that is the same in every CPU
        c.Eq("Decoded Partly Decoded Partly", string.Join(' ', new[] { "F00200140100000088E10105010500000000000000000000", "F00200140100000088E10105010600000000000000000000", "3023000C01000000FFFF000000000000", "3023000C01000000FFFE000000000000" }
            .Select(x => NetworkBlocks.Decode(H.Bytes(x), []))), "records without a setting of their own");

        // shared device whose own send clock is 1 ms while this CPU sends with 4 ms
        p.Clear();
        c.Eq(HardwareRecordState.Decoded, NetworkBlocks.Decode(H.Bytes("3104003C010000000002001400010020000400020000FFFFFFFF00030003001400020020000400020000FFFFFFFF000300030000000000000000000000000000"), p), "other send clock");
        c.Eq("1|4|2|3|3|1|4|2|3|3", string.Join("|", p.Select(x => x.Value)), "times with the other send clock");

        // identity: vendor, device, instance and what a device supports; its interface with two ports in slot 1
        p.Clear();
        const string Device = "3060001C01000000002A0312000120000000000100001000" + "0000000000000000";
        c.Eq(HardwareRecordState.Decoded, NetworkBlocks.Decode(H.Bytes(Device), p), "a device");
        c.Eq("0x002A|0x0312|0x0001|8192|Synchronized with the IO controller|Disabled|Disabled", string.Join("|", p.Select(x => x.Value)), "identity of the device");
        c.Eq(HardwareRecordState.Decoded, NetworkBlocks.Decode(H.Bytes(Device.Replace("0100001000", "0100001732", StringComparison.Ordinal)), []), "a device with prioritized startup");
        c.Eq(HardwareRecordState.Decoded, NetworkBlocks.Decode(H.Bytes(Device.Replace("0100001000", "0100000000", StringComparison.Ordinal)), []), "a device without advanced startup");
        p.Clear();
        c.Eq(HardwareRecordState.Decoded, NetworkBlocks.Decode(H.Bytes(Device.Replace("0100001000", "0100003000", StringComparison.Ordinal)), p), "a device whose name may be overwritten");
        c.Eq("Enabled", p.Single(x => x.Name == "Overwrite the device name").Value, "its name is overwritten");
        c.Eq(HardwareRecordState.Partly, NetworkBlocks.Decode(H.Bytes(Device.Replace("0100001000", "0100005000", StringComparison.Ordinal)), []), "a device with an unknown property");
        p.Clear();
        const string Item = "0000000000000000";
        c.Eq(HardwareRecordState.Decoded, NetworkBlocks.Decode(H.Bytes("311000380100" + "000100000000" + "00000001" + "0001" + "00000000" + "0003" + "80000101" + Item + "80010001" + Item + "80020001" + Item), p), "places");
        c.Eq("1.0x8000, 1.0x8001, 1.0x8002", string.Join("|", p.Select(x => x.Value)), "interface and ports");
        p.Clear();
        c.Eq(HardwareRecordState.Decoded, NetworkBlocks.Decode(H.Bytes("F001001001000000002A010E0064000000000000"), p), "the CPU itself");
        c.Eq("0x002A|0x010E|0x0064", string.Join("|", p.Select(x => x.Value)), "identity of the CPU");

        // the links of an optional IO device: to the central station and to the optional device 2
        p.Clear();
        const string Links = "7081002001000001000000020001800100000000000180010001800200010002" + "00008001";
        c.Eq(HardwareRecordState.Decoded, NetworkBlocks.Decode(H.Bytes(Links), p), "planned links");
        c.Eq("Planned link of port 1 X1 P1: central station, port 1 X1 P1|Planned link of port 1 X1 P2: optional IO device 2, port 0 X1 P1", string.Join("|", p), "their ports");
        p.Clear();
        c.Eq(HardwareRecordState.Decoded, NetworkBlocks.Decode(H.Bytes(Links.Replace("800200010002", "800200000002", StringComparison.Ordinal)), p), "a device that is not optional");
        c.Eq("IO device 2, port 0 X1 P1", p[1].Value, "its port");
        c.Eq(HardwareRecordState.Partly, NetworkBlocks.Decode(H.Bytes(Links.Replace("0100000100", "0100000300", StringComparison.Ordinal)), []), "links of an unknown kind");
        foreach (var (flags, optional, multipleUse) in new[] { (0x00, false, false), (0x01, true, false), (0x36, false, true), (0x37, true, true), (0x3E, false, true) })
        {
            c.Eq(HardwareRecordState.Decoded, NetworkBlocks.Decode(H.Bytes(Links.Replace("0100000100", $"010000{flags:X2}00", StringComparison.Ordinal)), []), $"links with the flags 0x{flags:X2}");
            c.Eq($"{optional} {multipleUse}", $"{ConnectionRecords.IsOptional([0, (byte)flags])} {ConnectionRecords.IsForMultipleUse([0, (byte)flags])}", $"optional device and multiple use, flags 0x{flags:X2}");
        }

        // display: automatic logoff; port: how the signal delay to the partner is given
        p.Clear();
        c.Eq(true, SettingRecords.Decode(23, H.Bytes("0017 0008 0100 0000 0000 0384"), profibus: false, p), "automatic logoff");
        string? Logo(string record)
        {
            var shown = new List<HardwareParameter>();
            return SettingRecords.Decode(24, H.Bytes(record), profibus: false, shown) ? shown.Single().Value : null;
        }
        const string LogoHead = "010000000000";
        string pixels = "0000000100000008000000100000000100000000" + "00000000FFFFFFFF00000000" + new string('0', 2 * 16 * 8);
        c.Eq("No image", Logo("0018000401000000"), "no logo");
        c.Eq("Image, 16 × 8 pixels", Logo("001800AC" + LogoHead + "0010" + "00000008" + pixels), "logo with an image");
        c.Eq(null, Logo("001800AC" + LogoHead + "0000" + "00000008" + pixels), "an image without a width is not decoded");
        SettingRecords.Port(Object(Ids.Submodule, (Ids.HardwareId, Number(259)), (Ids.SubmoduleProperties, new PValue { Datatype = S7Datatype.Blob, Scalar = Encoding.UTF8.GetBytes("2;#1073=\"1\"") })), [], p);
        c.Eq("900 s|Entered time", $"{p.Single(x => x.Id == "DisplayAutoLogOffTime").Value} s|{p.Single(x => x.Id == "SignalDelaySelection").Value}", "values");
        byte[] unset = H.Bytes("000C 0006 0100 0000 0000"), set = [.. H.Bytes("000C 000A 0100 0000 0400"), 1, 2, 3, 4];
        var protection = new List<HardwareParameter>();
        c.True(SettingRecords.Decode(12, unset, profibus: false, protection) && SettingRecords.Decode(12, set, profibus: false, protection), "password of the display");
        c.Eq("False True", string.Join(" ", protection.Select(x => x.RawValue)), "without and with a password");
        c.Eq("000C000A01000000040000000000", Convert.ToHexString(SettingRecords.WithoutPassword(12, set)), "the check value of the password is not given out");

        // configuration of a slave: 1 byte of inputs, empty, 2 words of outputs and 4 bytes of inputs
        var (slave, records) = NetworkRecords.Device([(0x2304, H.Bytes("2303000C01000000" + "4100AA" + "00" + "C0418341"))]);
        c.Eq(HardwareRecordState.Raw, records[0].State, "an identifier that is cut off");
        (slave, records) = NetworkRecords.Device([(0x2304, H.Bytes("2303000B01000000" + "4100AA" + "00" + "C04183"))]);
        c.Eq(HardwareRecordState.Decoded, records[0].State, "configuration of a slave");
        c.Eq("1 byte of inputs; manufacturer data AA|empty|2 words of outputs; 4 bytes of inputs, consistent as a whole", string.Join("|", slave.Select(x => x.Value)), "identifiers");
        c.Done();
    }

    /// <summary>The same record is the time of day of a PROFIBUS interface and the NTP servers of a communication module.</summary>
    [Test]
    public static void RecordsOfCommunicationModules()
    {
        const int TimeOfDay = 0x3005;
        var c = new Check("records of communication modules");
        var p = new List<HardwareParameter>();
        byte[] bus = H.Bytes("800000280100000010" + "01000C010000000100000000000000" + "200C00080100000002FF0100"), servers = H.Bytes("800000140101000010" + "01000C01000000020100000000000A");
        c.Eq(true, SettingRecords.Decode(TimeOfDay, bus, profibus: true, p), "time of day of a PROFIBUS interface");
        c.Eq("0", string.Join("|", p.Select(x => x.RawValue)), "kind of synchronization");
        p.Clear();
        c.Eq(false, SettingRecords.Decode(TimeOfDay, servers, profibus: false, p), "no time of day on PROFIBUS for a PROFINET interface");
        c.Eq(0, p.Count, "no value");
        c.Eq(true, SettingRecords.IsNetworkSetting(TimeOfDay, servers, profinet: true), "NTP servers of a PROFINET interface");
        c.Eq(false, SettingRecords.IsNetworkSetting(TimeOfDay, servers, profinet: false), "the record of the module itself");
        c.Eq(true, NetworkRecords.IsEmpty(H.Bytes("7FFF000401000000")), "a record without content");
        c.Eq(false, NetworkRecords.IsEmpty(H.Bytes("7FFF000401000001")), "a record with unexpected content");
        const int KeepAlive = 0x3008, LoadLimit = 0x10003, WebServer = 0x1101, NameServers = 0x3014, Unknown = 0x7FFF;
        p.Clear();
        c.Eq(false, SettingRecords.Decode(Unknown, H.Bytes("7FFF000401000000"), profibus: false, p), "a record without content is not decoded by itself");
        c.Eq(0, p.Count, "and has no value");
        c.Eq(true, SettingRecords.Decode(WebServer, H.Bytes("1101000401000000"), profibus: false, p), "no access to the web server");
        c.Eq(true, SettingRecords.Decode(NameServers, H.Bytes("3018000401000000"), profibus: false, p), "no DNS server");
        var processor = new List<HardwareParameter>();
        c.Eq(true, SettingRecords.Decode(WebServer, H.Bytes("1101000601000000"), profibus: false, processor), "no access, with the length of a communication processor");
        c.Eq("False", processor.Single().RawValue, "its value");
        c.Eq("UseWebServerForInterface False|PnDnsConfiguration None", $"{p[0].Id} {p[0].RawValue}|{p[1].Id} {p[1].Value}", "both are shown");
        c.Eq("True False", $"{SettingRecords.IsUnknown(NameServers, H.Bytes("3018000401000000"), 0x8000)} {SettingRecords.IsUnknown(NameServers, H.Bytes("3018000401000000"), 0)}", "DNS of a communication processor");
        p.Clear();
        foreach (string data in new[] { "F00400080100000001010000", "F00400080100000001000000", "F00400080100000000000000" })
            c.Eq(true, SettingRecords.Decode(LoadLimit, H.Bytes(data), profibus: false, p), "limit of the data infeed");
        c.Eq("True|True|False", string.Join("|", p.Select(x => x.RawValue)), "data infeed limited");
        c.Eq(false, SettingRecords.Decode(LoadLimit, H.Bytes("F00400080100000002000000"), profibus: false, p), "unknown limit");
        p.Clear();
        c.Eq(true, SettingRecords.Decode(KeepAlive, H.Bytes("3012000801000000001E0000"), profibus: false, p), "keep-alive interval");
        c.Eq("30", string.Join("|", p.Select(x => x.RawValue)), "interval of the project");
        p.Clear();
        c.Eq(true, SettingRecords.Decode(KeepAlive, H.Bytes("301200080100000000B4000A"), profibus: false, p), "keep-alive times of the module itself");
        c.Eq("TCPConnectionMonitoringTime 180|TCPKeepAliveTimeout 10", string.Join("|", p.Select(x => $"{x.Id} {x.RawValue}")), "times of its TCP connections");
        const int IsoProtocol = 0x3009, Dhcp = 0x3002, Station = 0x2100;
        p.Clear();
        c.Eq(true, SettingRecords.Decode(IsoProtocol, H.Bytes("3013000C010000000800060100070100"), profibus: false, p), "ISO protocol");
        c.Eq("UseIsoProtocol True|MacAddress 08-00-06-01-00-07", string.Join("|", p.Select(x => $"{x.Id} {x.RawValue}")), "its MAC address");
        p.Clear();
        c.Eq(true, SettingRecords.Decode(IsoProtocol, H.Bytes("3013000C010000000800060100000000"), profibus: false, p), "no ISO protocol");
        c.Eq("UseIsoProtocol False", string.Join("|", p.Select(x => $"{x.Id} {x.RawValue}")), "the preset address is not in use");
        p.Clear();
        c.Eq(true, SettingRecords.Decode(Dhcp, H.Bytes("3008000A010000000100"), profibus: false, p), "DHCP");
        c.Eq("DhcpSupportedMode MacAddress", string.Join("|", p.Select(x => $"{x.Id} {x.RawValue}")), "identified by the MAC address");
        c.Eq(false, SettingRecords.Decode(Dhcp, H.Bytes("3008000A010000000200"), profibus: false, p), "another way");
        const int Services = 0x1102, Slots = 0x3017;
        p.Clear();
        c.Eq(true, SettingRecords.Decode(Services, H.Bytes("1102000C020100000600000400000000"), profibus: false, p), "communication services");
        c.Eq(false, SettingRecords.Decode(Services, H.Bytes("110200140201000007000004010000000600000401000000"), profibus: false, p), "with another service");
        c.Eq(true, SettingRecords.Decode(Services, H.Bytes("1102 000C 0201 0000 0300 0004 01000000 0400 0002 0000"), profibus: false, []), "without the last value in the length");
        c.Eq("DisableUdpFrameBufferingActive True|DisableUdpFrameBufferingActive False", string.Join("|", p.Select(x => $"{x.Id} {x.RawValue}")), "UDP frames");
        c.Eq("True False", $"{SettingRecords.Decode(Slots, H.Bytes("301B001001000000080000000000000000000000"), profibus: false, p)} {SettingRecords.Decode(Slots, H.Bytes("301B001001000000080000020000000000000000"), profibus: false, p)}", "list of the slots");
        // time zone of the communication processors for ET 200SP
        string Time(string record)
        {
            List<HardwareParameter> read = [];
            return SettingRecords.Decode(0x6026, H.Bytes(record), profibus: false, read) ? string.Join(" ", read.Select(x => x.RawValue)) : "not decoded";
        }
        c.Eq("UTC-06:00 False", Time("6026 000C 0100 0000 0103 0004 FE98 0000"), "time zone");
        c.Eq("UTC-06:00 True 30 2 3 4 5 3 6 9 4", Time("6026 001C 0100 0000 0101 0004 FE98 0100 0203 000C 001E 04 02 02 05 00 09 03 05 04 00"), "daylight saving time");
        c.Eq("UTC+12:00 True 90 1 7 5 0 4 2 11 23", Time("6026 001C 0100 0000 0101 0004 02D0 0100 0203 000C 005A 05 01 06 00 00 0B 04 01 17 00"), "daylight saving time from Saturday to Monday");
        c.Eq("not decoded", Time("6026 001C 0100 0000 0101 0004 02D0 0100 0203 000C 005A 0D 01 06 00 00 0B 04 01 17 00"), "month 13");
        c.Eq("not decoded", Time("6026 000C 0100 0000 0103 0004 FE98 0100"), "daylight saving time without its times");

        // general settings of the communication processors for ET 200SP
        const string General = "6042003C0100 0000 0101 0004 00010000 0202 0004 00010000 0302 0004 00000000 0402 0004 00000000 0502 0004 00000000 0602 0004 00000000 0703 0004 00000000";
        p.Clear();
        c.Eq(true, SettingRecords.Decode(0x6042, H.Bytes(General), profibus: false, p), "general settings");
        c.Eq("S7CommunicationToCpuActive True|ActivateSnmp False|OnlineFunctionsActive False|TelecontrolCommunicationActive False", string.Join("|", p.Select(x => $"{x.Id} {x.RawValue}")), "services in use");
        p.Clear();
        c.Eq(true, SettingRecords.Decode(0x6042, H.Bytes(General.Replace("0302 0004 0000", "0302 0004 0001", StringComparison.Ordinal)), profibus: false, p), "with SNMP");
        c.Eq("True", p.Single(x => x.Id == "ActivateSnmp").RawValue, "SNMP");
        p.Clear();
        const string Newer = "6042005E0300 0000 0101 0004 00010000 0202 0004 00000000 0302 0004 00000000 0402 0004 00010000 0502 0004 00000000 0602 0004 00000000 0702 0004 00000000 0A02 0004 00000000 0B02 0008 56322E3900000000 0C02 0004 00010000 0D03 0002 05DC";
        c.Eq(true, SettingRecords.Decode(0x6042, H.Bytes(Newer), profibus: false, p), "record of a newer firmware");
        c.Eq("False|False|True|False|1500", string.Join('|', p.Select(x => x.RawValue)), "services of the newer firmware");
        p.Clear();
        c.Eq("False 0", $"{SettingRecords.Decode(0x6042, H.Bytes(General.Replace("0602 0004 0000", "0602 0004 0001", StringComparison.Ordinal)), profibus: false, p)} {p.Count}", "an unknown setting");
        // access with FETCH/WRITE: two TSAPs and two TCP ports, one of each with the addressing of S7
        const string Closed = "110200280201 0000 0200 0008 0000000000000000 0300 0004 01000000 0400 0004 00000000 0600 0004 01000000";
        string First = "0106 0000 506F696E7432" + new string('0', 52), Second = "0003 0000 416263" + new string('0', 58);
        string Filled = "110200780201 0000 0200 0058 01000002" + First + Second + "00000002 000007D0 010007D1 0300 0004 00000000 0400 0004 00000000 0600 0004 01000000";
        string All(string record, bool known)
        {
            p.Clear();
            c.Eq(known, SettingRecords.Decode(Services, H.Bytes(record), profibus: false, p), "services of a communication processor");
            return string.Join('|', p.Select(x => x.RawValue));
        }
        c.Eq("False|True|False|False", All(Closed, true), "no FETCH/WRITE, FTP server");
        c.Eq("True|Point2|50.6f.69.6e.74.32|True|Abc|41.62.63|False|2000|False|2001|True|False|False|False", All(Filled, true), "FETCH/WRITE with access points");
        c.Eq("False|False|False", All(Filled.Replace("01000002", "01000003", StringComparison.Ordinal), false), "a table longer than its length");
        CommunicationServices.RemoveFixed("6GK7 543-1AX00-0XE0", "V2.2", p);
        c.Eq("False|False", string.Join('|', p.Select(x => x.RawValue)), "no FTP server setting in the older types");
        foreach (var (value, shown) in new[] { ("00", "False False"), ("01", "True False"), ("02", "False True"), ("03", "True True") })
        {
            All(Closed.Replace("0300 0004 01", $"0300 0004 {value}", StringComparison.Ordinal), true);
            c.Eq(shown, $"{p.Single(x => x.Id == "ActivateFtpServer").RawValue} {p.Single(x => x.Id == "ActivateSecurityFeatures").RawValue}", $"FTP server and security functions, {value}");
        }
        CommunicationServices.RemoveFixed("6GK7 543-1AX00-0XE0", "V3.0", p);
        c.True(p.Exists(x => x.Id == "FetchWriteActive") && !p.Exists(x => x.Id == "ActivateFtpServer"), "FETCH/WRITE from V3.0 on");
        c.True(p.Exists(x => x.Id == "ActivateSecurityFeatures"), "the type has the switch for the security functions");
        All(Closed, true);
        CommunicationServices.RemoveFixed("6GK7 545-1GX00-0XE0", "V1.0", p);
        c.True(!p.Exists(x => x.Id == "ActivateSecurityFeatures"), "a type without this switch");
        // the tag that requests the diagnostics of a communication processor; its name is in the program
        const string Trigger = "25601C00000000000080140001020000" + "52000000" + "78563412" + "980E0000" + "07000000";
        string Diagnostics(string record)
        {
            p.Clear();
            return $"{CommunicationServices.DecodeDiagnostics(H.Bytes(record), p)} {string.Join('|', p.Select(x => $"{x.Id}={x.Value}"))}";
        }
        c.Eq("True AdvancedCpDiagnosticsActive=Enabled|DiagnosticsTriggerTagNumber=tag number 7 in the bit memory", Diagnostics(Trigger), "tag in the bit memory");
        var asked = new HardwareConfiguration { Modules = [new() { Name = "CP_1", Parameters = [.. p] }] };
        c.True(CommunicationServices.NeedsTagNames(asked), "the name is to be read");
        c.Eq("Start", Value(CommunicationServices.WithTagNames(asked, (area, number, checksum) => (area, number, checksum) == ("M", 7u, 0x12345678u) ? "Start" : null).Modules.Single(), "DiagnosticsTriggerTag"), "name of the tag");
        c.Eq("M/7/305419896", Value(CommunicationServices.WithTagNames(asked, (_, _, _) => null).Modules.Single(), CommunicationServices.TriggerTagNumber), "a tag the program does not have");
        c.Eq("True AdvancedCpDiagnosticsActive=Enabled|DiagnosticsTriggerTagNumber=tag number 7 in the outputs", Diagnostics(Trigger.Replace("52000000", "51000000", StringComparison.Ordinal)), "tag in the outputs");
        c.Eq("False ", Diagnostics(Trigger.Replace("52000000", "50000000", StringComparison.Ordinal)), "the inputs, where TIA Portal takes no such tag");
        foreach (var (type, firmware, shown) in new[] { ("6GK7 543-1AX10-0XE0", "V4.0", "False"), ("6GK7 543-1AX00-0XE0", "V3.0", "False"), ("6GK7 545-1GX00-0XE0", "V1.1", "False"), ("6GK7 545-1GX00-0XE0", "V1.0", ""), ("6GK7 543-1AX00-0XE0", "V2.2", "") })
        {
            p.Clear();
            CommunicationServices.AddDiagnosticsOff(type, firmware, [(0x4000, [])], p);
            c.Eq(shown, string.Join('|', p.Select(x => x.RawValue)), $"no record of the diagnostics, {type} {firmware}");
        }
        // the interface of a communication processor in slot 4: NTP servers with an entry left empty, routing through the backplane bus
        const string Off = "80000040010100001001000C01000000020100000000000A1002002801000000000400000004000000000000000400000000000000040000000000000004000000000000",
            On = "80000040010100001001000C0100000002010200000000141002002801000000000400000004000000000000000400000000000000040000C000020700040000C0000209";
        string Of(string time, string slots)
        {
            var o = Object(Ids.Interface, (Ids.HardwareId, Number(300)), (Ids.Position, Place(4, 0x8000)), (Ids.Records, Sparse((0x3001, H.Bytes("3000001001000000C0000205FFFFFF0000000000")), (0x3006, H.Bytes(time)), (0x3018, H.Bytes(slots)))));
            var shown = new List<HardwareParameter>();
            SettingRecords.Interface(o, [.. o.Records()], device: false, errorsUnknown: true, shown);
            return string.Join('|', shown.Where(x => x.Id.StartsWith("TimeSync", StringComparison.Ordinal) || x.Id == "IPBackPaneRoutingActive").Select(x => x.RawValue));
        }
        c.Eq("False|False", Of(Off, "301B000C010000000600000001010000".Replace("0101", "0001", StringComparison.Ordinal)), "without servers, routing in another slot");
        c.Eq("True|0.0.0.0|0.0.0.0|192.0.2.7|192.0.2.9|False|20|True", Of(On, "301B000C010000000600000001010000"), "with servers");
        c.Eq("True|0.0.0.0|0.0.0.0|192.0.2.7|192.0.2.9|True|20|True", Of(On.Replace("0102020000", "0102020100", StringComparison.Ordinal).Replace("0201020000000014", "0201020100000014", StringComparison.Ordinal), "301B000C010000000600000001010000"), "also from servers that are not synchronized");
        foreach (var (origin, mode, value) in new[] { ("0001", "01000000", "Dhcp|MacAddress"), ("0002", "0304" + "61626364" + "0000", "Dhcp|ClientId|abcd|True"), ("0001", "0301" + "61" + "000000", "Dhcp|ClientId|a|False"), ("0002", "0309" + "61626364", "Dhcp") })
        {
            string lease = "3008" + (4 + mode.Length / 2).ToString("X4", System.Globalization.CultureInfo.InvariantCulture) + "01000000" + mode;
            var o = Object(Ids.Interface, (Ids.HardwareId, Number(300)), (Ids.Records, Sparse((0x3001, H.Bytes("3000001001000000C0000205FFFFFF0000000000")), (0x3002, H.Bytes("300600080101" + "0000" + origin + "0000")), (0x3003, H.Bytes(lease)))));
            var shown = new List<HardwareParameter>();
            SettingRecords.AddressSource(o, shown);
            c.Eq(value, string.Join('|', shown.Select(x => x.RawValue)), "address from a DHCP server");
        }
        foreach (var (origin, value) in new[] { ("0000", "False"), ("FFFF", "True"), ("0005", "") })
        {
            byte[] name = H.Bytes("300900060101" + "0000" + origin + "0000");
            var o = Object(Ids.Interface, (Ids.HardwareId, Number(300)), (Ids.Records, Sparse((0x3001, H.Bytes("3000001001000000C0000205FFFFFF0000000000")), (0x3005, name))));
            var shown = new List<HardwareParameter>();
            SettingRecords.AddressSource(o, shown);
            c.Eq(value, shown.FirstOrDefault(x => x.Id == "PnDeviceNameSetDirectly")?.RawValue ?? "", "origin of the device name " + origin);
            c.Eq(true, SettingRecords.IsNetworkSetting(0x3004, name, profinet: true), "its record is used");
        }
        foreach (var (role, text) in new[] { ("01", "Sets the time of the other modules"), ("02", "Takes the time from another module"), ("03", null) })
            c.Eq(text, SettingRecords.StationTime(H.Bytes("80000014010000001001000C010000000002" + role + "000000000A"))?.Value, "time of day in the station " + role);
        c.Eq("Takes the time from another module|Takes the time from another module|", SettingRecords.StationTime(H.Bytes("80000014010000001001000C0100000000020200000000" + "40"))?.Value + "|" + SettingRecords.StationTime(H.Bytes("80000014010000001001000C0100000000020200000000" + "32"))?.Value + "|" + SettingRecords.StationTime(H.Bytes("80000014010000001001000C0100000000020300000000" + "0A"))?.Value, "any interval, only the known roles");
        c.Eq("True False", $"{SettingRecords.Decode(Station, H.Bytes("2100000801000000000A0000"), profibus: true, p)} {SettingRecords.Decode(Station, H.Bytes("2100000801000000000A0200"), profibus: true, p)}", "PROFIBUS address");
        c.Done();
    }

    [Test]
    public static void NetworkManagement()
    {
        const int Record = 0xB071;
        var c = new Check("settings of SNMP and of DCP");
        string Of(string data)
        {
            var p = new List<HardwareParameter>();
            return SettingRecords.Decode(Record, H.Bytes(data), profibus: false, p) ? string.Join("|", p.Select(x => x.RawValue)) : "unknown";
        }
        c.Eq("False|False|public|private", Of("F00300180200 00000002 06 07" + "7075626C69630000" + "7072697661746500"), "switched off");
        c.Eq("True|False|public|private", Of("F00300180200 00000003 06 07" + "7075626C69630000" + "7072697661746500"), "reading and writing");
        c.Eq("True|True|name|names", Of("F00300140200 00000001 04 05" + "6E616D65" + "6E616D6573000000"), "only reading");
        c.Eq("unknown", Of("F00300100200 00000001 04 09" + "6E616D65" + "6E616D65"), "a name longer than the record");
        const string Origins = "401F00280101 0000 0004 0000 0000401D 00000000 0000401E 00000000 00003014 00000000 0000B071 0000000";
        foreach (var (code, source) in new[] { ("1", "0"), ("8", "1"), ("2", "") })
        {
            var p = new List<HardwareParameter>();
            c.Eq(true, SettingRecords.Decode(0x401F, H.Bytes(Origins + code), profibus: false, p), "origins");
            c.Eq(source, p.FirstOrDefault(x => x.Id == "SNMPConfigurationSource")?.RawValue ?? "", "origin of the SNMP settings");
        }
        string Times(string text, params string[] modes) => string.Join("|", SettingRecords.IsochronousTimes(
            SettingRecords.EnteredTimes(Object(Ids.Interface, (Ids.SubmoduleProperties, new PValue { Datatype = S7Datatype.Blob, Scalar = Encoding.UTF8.GetBytes(text) }))),
            [.. modes.Select((m, i) => new HardwareDevice { Modules = [new HardwareModule { Parameters = [new("", "", "", "", "IsochronousTiToCalculationMode", m), new("", "", "", "", "IsochronousTi", $"0.{i + 4}"), new("", "", "", "", "IsochronousTo", $"0.{i + 7}")] }] })]).Select(x => x.RawValue));
        c.Eq("False|1.1|0.638625", Times("2;#1064=\"1100000,638625\"", "FromOB"), "entered times Ti and To of an IO system");
        c.Eq("True|0.5|0.8", Times("2;#1065=\"False\"", "AutomaticMinimum", "FromOB"), "calculated times, from the device that takes them from the organization block");
        c.Eq("|", $"{Times("2;#1065=\"False\"", "AutomaticMinimum")}|{Times("2;#1064=\"1,x\"")}", "no times");
        foreach (var (text, device, mode) in new[] { ("2;#1046=\"1\"", false, "IoController"), ("2;#1046=\"0\"", true, "IoController, IoDevice"), ("2;#1065=\"False\"", false, "None"), ("2;#1065=\"False\"", true, "IoDevice"), ("", true, null) })
            c.Eq(mode, SettingRecords.OperatingMode(Object(Ids.Interface, (Ids.SubmoduleProperties, new PValue { Datatype = S7Datatype.Blob, Scalar = Encoding.UTF8.GetBytes(text) })), device), "operating mode");
        var pn = Object(Ids.Interface, (Ids.SubmoduleProperties, new PValue
        {
            Datatype = S7Datatype.Blob,
            Scalar = Encoding.UTF8.GetBytes("2;#1086=\"True\"#1087=\"True\"#1088=\"False\"#1089=\"read\"#1090=\"write\""),
        }));
        var defaults = new List<HardwareParameter>();
        SettingRecords.Interface(pn, [], device: false, errorsUnknown: false, defaults);
        c.Eq("True|True|False|read|write", string.Join("|", defaults.Where(x => x.Group == "Defaults for the IO devices").Select(x => x.RawValue)), "defaults for the IO devices");
        // SNMP of a head module: the access in a record of the interface, the names as properties of the module
        const string Closed = "03000008010000000000 0000", Open = "0300001801000002 07 726561642D6D65 08 77726974652D6D65 000000", Read = "03000018010000010772656164 2D6D65 08 77726974652D6D65 000000";
        string Head(string record)
        {
            var module = Object(Ids.Module, (Ids.ModuleProperties, new PValue { Datatype = S7Datatype.Blob, Scalar = Encoding.UTF8.GetBytes("2;#1092=\"True\"#1096=\"read-me\"#1097=\"write-me\"") }));
            var shown = new List<HardwareParameter>();
            SettingRecords.HeadModule(module, [Object(Ids.Submodule, (Ids.Records, Sparse((0x8201, H.Bytes(record)))))], shown);
            return string.Join(' ', shown.Select(x => $"{x.Id}={x.RawValue}"));
        }
        const string Names = "SNMPReadOnlyCommunityName=read-me SNMPReadWriteCommunityName=write-me";
        c.Eq("SNMPSynchronizeActive=True SNMPActive=False SNMPReadOnlyActive=False " + Names, Head(Closed), "head module without SNMP");
        c.Eq("SNMPSynchronizeActive=True SNMPActive=True SNMPReadOnlyActive=False " + Names, Head(Open), "reading and writing");
        c.Eq("SNMPSynchronizeActive=True SNMPActive=True SNMPReadOnlyActive=True " + Names, Head(Read), "reading only");
        c.Eq(null, SettingRecords.DeviceSnmp(0x8200, H.Bytes("030000080100000300000000")), "an unknown access");
        // a CPU can hold the names as properties and in the record of SNMP: they are shown once, as in the record
        string Cpu(params (uint, byte[])[] records)
        {
            var station = Object(Ids.Station);
            var device = Object(Ids.CentralDevice);
            var cpu = Object(Ids.Cpu, (Ids.Name, Text("PLC_1")), (Ids.ModuleProperties, new PValue { Datatype = S7Datatype.Blob, Scalar = Encoding.UTF8.GetBytes("2;#1096=\"old\"#1097=\"older\"") }));
            cpu.Children.AddRange([Part(Ids.CpuSubmodule, "PLC_1", 1, 1, 49, "6ES7 211-1AE40-0XB0 "), Object(Ids.CpuCommon, (Ids.Position, Place(1, 2)), (Ids.Records, Sparse(records)))]);
            device.Children.Add(cpu);
            station.Children.Add(device);
            return string.Join(' ', HardwareReader.Read([station], [], []).Modules.Single().Parameters.Where(p => p.Group == "SNMP").Select(x => $"{x.Id}={x.RawValue}"));
        }
        c.Eq("SNMPReadOnlyCommunityName=old SNMPReadWriteCommunityName=older", Cpu(), "names without a record");
        c.Eq("SNMPActive=True SNMPReadOnlyActive=True " + Names, Cpu((0xB072, H.Bytes("B071 0018 0101 00000001 07 08 726561642D6D65 00 77726974652D6D65"))), "names in the record");
        c.Done();
    }

    [Test]
    public static void IoLinkDataLengths()
    {
        var c = new Check("data lengths of an IO-Link master");
        string Decode(string flags, string mode = "00", string id = "InputDataLengthPort1")
        {
            var shown = new List<HardwareParameter>();
            string port = "060203004200011234000000";
            ParameterLayouts.Decode("6ES7 137-6BD00-0BA0", "V2.2", [(128, H.Bytes("04340100" + flags + "0401" + mode + string.Concat(Enumerable.Repeat(port, 4))[..92]))], shown, null, []);
            return string.Join(' ', shown.Where(x => x.Id == id).Select(x => x.RawValue));
        }
        c.Eq("5", Decode("0C"), "the length in the record contains the byte for the port qualifier information");
        c.Eq("6", Decode("08"), "without port qualifier information");
        c.Eq("", Decode("00"), "configured with another tool");
        c.Eq("6 6", Decode("0C", "1C") + " " + Decode("0C", "10"), "a port that is off or a digital output: without the byte");
        c.Eq("66 70196 5", string.Join(' ', new[] { "VendorIdPort1", "DeviceIdPort1", "InspectionOrBackupLevelPort1" }.Select(id => Decode("0C", "05", id))), "device expected at a port with manual configuration");
        c.Eq("", Decode("0C", "00", "VendorIdPort1"), "no expected device with automatic configuration");
        c.Eq("8 1 3 4 7", string.Join(' ', new[] { "00", "05", "0C", "10", "1C" }.Select(m => Decode("0C", m, "PortModePort1"))), "operating mode of the port, next to it the bit for the diagnostics");
        c.Done();
    }

    [Test]
    public static void OnboardInputsAndOutputs()
    {
        var c = new Check("inputs and outputs of a compact CPU");
        string Decode(string type, string record)
        {
            var shown = new List<HardwareParameter>();
            var state = ParameterLayouts.Decode("onboard " + type, "V4.1", [(128, H.Bytes(record))], shown, null, []);
            return state[0].State + " " + string.Join(' ', shown.Where(x => x.RawValue is not ("False" or "0") || x.Id == "MeasuringInput").Select(x => $"{x.Group}/{x.Name}={x.Value}"));
        }
        string digital = "1002" + "0106" + "002F" + string.Concat(Enumerable.Repeat("0006", 14)) + "1002" + "01B0" + "0020" + string.Concat(Enumerable.Repeat("0000", 14));
        string text = Decode("DI_16/DQ_16", digital);
        c.True(text.StartsWith("Decoded", StringComparison.Ordinal), "digital record decoded");
        c.True(text.Contains("Input 0/" + ParameterTexts.Name("DiagnosticsNoSupplyVoltage") + "=Enabled"), "supply voltage of the first input");
        c.True(text.Contains("Output 0/" + ParameterTexts.Name("ReactionToCpuStop") + "=Substitute value 1") && text.Contains("Output 1/" + ParameterTexts.Name("ReactionToCpuStop") + "=Last value is kept"), "outputs when the CPU stops");
        c.Eq("Diagnostics: overflow", ParameterTexts.Name("DiagnosticsOverflowForAI"), "a name of its own in TIA Portal");
        c.Eq("X11, terminal 6", ParameterTexts.Value("HscDI0", "6"), "terminal of a counter input");
        c.Eq("X12, terminal 11", ParameterTexts.Value("HscDI1", "29"), "terminal of the second connector");
        c.Eq("Partly", Decode("DI_16/DQ_16", digital.Replace("01B0", "0170")).Split(' ')[0], "an unknown reaction");
        string measuring = "/" + ParameterTexts.Name("MeasuringInput") + "=";
        c.True(Decode("HSC", "110C000002048934453B800001F48583").Contains(measuring + "Signal N of the encoder"), "measuring input: zero mark");
        c.True(Decode("HSC", "110C00000204892C453B800001F48583").Contains(measuring + "DI 1"), "measuring input: digital input");
        c.Eq("DI 1|None|X11, terminal 1", string.Join('|', new[] { "1", "0", "37" }.Select(v => ParameterTexts.Value("MeasuringInput", v))), "measuring inputs of modules and pulse outputs");
        c.Eq("DI 0|DQ 0", ParameterTexts.Value("DriveReadyInput", "37") + "|" + ParameterTexts.Value("DriveEnableOutput", "57"), "no terminals of the CPU at a technology module");
        string counter = Decode("HSC", "1030000001040109000011F013881388262600007FFFFFFF000000000000000A00000000800000000000271048100001001F1F1F");
        c.True(counter.StartsWith("Decoded ", StringComparison.Ordinal) && counter.Contains(ParameterTexts.Name("ActivateHighSpeedCounter") + "=Enabled"), "high-speed counter");
        c.True(counter.Contains(ParameterTexts.Name("DiagnosticsInterrupt") + "=Enabled") && counter.Contains(ParameterTexts.Name("CountingHighLimit") + "=2147483647"), "settings of the counter");
        string pulse = Decode("PWM", "100C00001104001100000003000AE2F7");
        c.True(pulse.StartsWith("Decoded ", StringComparison.Ordinal) && pulse.Contains(ParameterTexts.Name("PwmTimePeriod") + "=713463") && pulse.Contains(ParameterTexts.Name("HighSpeedOutput") + "=Enabled"), "pulse generator");
        string train = Decode("PTO", "101C000008020000" + "44BB800000000064447A0000" + "00C800C8" + "00011F821F8B0000");
        c.True(train.StartsWith("Decoded ", StringComparison.Ordinal) && train.Contains("=Pulse train counting up at A and down at B") && train.Contains(ParameterTexts.Name("ReferenceSpeed") + "=1500")
            && train.Contains(ParameterTexts.Name("AxisMaximumSpeed") + "=1000") && train.Contains(ParameterTexts.Name("QuickStopTime") + "=200"), "pulse train for a stepper motor");
        c.True(train.Contains(ParameterTexts.Name("ReferenceSwitchInput") + "=X11, terminal 3") && train.Contains(ParameterTexts.Name("DriveReadyInput") + "=X11, terminal 14"), "inputs of a pulse train");
        const string PulseHead = "101C0000", PulseSpeeds = "44BB800000000064447A0000" + "00C800C8";
        string edge = "/" + ParameterTexts.Name("EdgeSelection") + "=";
        c.True(Decode("PTO", PulseHead + "08028000" + PulseSpeeds + "00011F821F8B0000").Contains(edge + "Falling edge"), "edge of the reference switch");
        c.True(!Decode("PTO", PulseHead + "08028000" + PulseSpeeds + "00011F1F1F8B0000").Contains(edge), "no edge without a reference switch");
        // the output for drive enable comes before the reference switch, the measuring input after it
        string wired = Decode("PTO", PulseHead + "08020000" + PulseSpeeds + "0001891F86890000");
        c.True(wired.Contains(ParameterTexts.Name("DriveEnableOutput") + "=X11, terminal 32") && wired.Contains(ParameterTexts.Name("MeasuringInput") + "=X11, terminal 7") && wired.Contains(ParameterTexts.Name("DriveReadyInput") + "=X11, terminal 12"), "places of the inputs and outputs of a pulse train");
        {
            var shown = new List<HardwareParameter>();
            var state = ParameterLayouts.Decode("6ES7 553-1AA01-0AB0", "V2.0", [(128, H.Bytes("011C00000042060144DF4000000000C8453B8000000300010000000001820001"))], shown, null, []).Single();
            c.Eq("Decoded DIQ 2 DQ 0", state.State + " " + shown.Single(x => x.Id == "DriveReadyInput").Value + " " + shown.Single(x => x.Id == "DriveEnableOutput").Value, "ready input of the one axis of a technology module");
        }
        c.Eq("530 3800 -", string.Join(' ', new[] { "Baud1500000", "Baud12000000", "Baud1" }.Select(b => NetworkRecords.InitialSlotTimeWithLongFibers(b) ?? "-")), "initial slot time with optical link modules for 1300 nm");
        // the module holds the limit as a count, 1/27648 of 150 Ohm: it is shown with three decimals, not rounded to the value once entered
        string limits = Decode("AI_5/AQ_2", "101A" + string.Concat(Enumerable.Repeat("0109002000000000000000000000000000000000000000000000", 4)) + "0401002000200000000000000000000000010000000000000000" + "1006010000000000010000000000");
        c.True(limits.StartsWith("Decoded", StringComparison.Ordinal) && limits.Contains("Input 4/" + ParameterTexts.Name("HardwareInterruptLowLimit2Value") + "=0.005"), "limit of a resistance range");
        string outputs = Decode("AI_5/AQ_2", "101A" + string.Concat(Enumerable.Repeat("0000001000000000000000000000000000000000000000000000", 5)) + "1006010300300000020140200000");
        c.True(outputs.StartsWith("Decoded", StringComparison.Ordinal) && outputs.Contains("Output 0/" + ParameterTexts.Name("OperatingRangeOutput") + "=1..5 V") && outputs.Contains("Output 1/" + ParameterTexts.Name("OperatingRangeOutput") + "=0..20 mA"), "ranges of the outputs");
        c.True(outputs.Contains("Output 0/" + ParameterTexts.Name("SubstituteValueAnalog") + "=1"), "substitute value of an output");
        c.Done();
    }

    [Test]
    public static void RecordsOfIoSystems()
    {
        const uint Controller = 0x3041, Master = 0x2201, Unknown = 0x2203; // number of the record + 1
        var c = new Check("records of IO systems");
        string Of(uint key, string data)
        {
            var (parameters, records) = NetworkRecords.IoSystem([(key, H.Bytes(data))]);
            return $"{records.Single().Number:X} {records.Single().State} {string.Join("|", parameters.Select(p => $"{p.Id} {p.RawValue}"))}";
        }
        c.Eq("3040 Decoded MaintainCommunicationDuringNetworkFaults True", Of(Controller, "3040001001010000002A011400640258012C0001"), "communication kept up during network faults");
        c.Eq("3040 Decoded MaintainCommunicationDuringNetworkFaults False", Of(Controller, "3040001001010000002A011400640258012C0000"), "not kept up");
        c.Eq("3040 Decoded ", Of(Controller, "3040001001000000002A010E00640258012C0000"), "older firmware without the option");
        c.Eq("3040 Raw ", Of(Controller, "3040001001000000002A010E00650258012C0000"), "another time than in every CPU");
        c.Eq("2200 Decoded ", Of(Master, "220000080100000000000000"), "a record without content");
        c.Eq("2202 Raw ", Of(Unknown, "2202000801000000072000E8"), "an unknown record");
        c.Done();
    }

    /// <summary>The records with the bus parameters of PROFIBUS: everything besides the settings follows from them.</summary>
    [Test]
    public static void ProfibusTimes()
    {
        var c = new Check("times of PROFIBUS");
        const string Bus = "210200240100 0000 0000624B 012C 000B 0096 00 01 0A 7E 06 01 0000 FF0000010001 0090 001D 00000000";
        const string Master = "210300500100 0000 0000 00FF 0000 0000 0000 0000 0002FF01 0000 0201 0000 000F 000F 000F 0000 0000 00FF 0000 0000 0332 0000 0000 00011D15 0000 0000 0000 0001 0001 0202 0202 0201 0F04 000B 0025 0096 0000 0000";
        const string Cycle = "210300500100 0000 0001 0105 0000 594C 0000 61D0 00020201 0069 0201 0000 0029 0029 0029 0000 8000 8006 3A02 0000 0332 0000 0000 00031C77 0000 0000 0000 0A01 0001 0202 0202 0201 0F04 000B 0025 0096 0000 0000";
        const string CycleBus = "210200240100 0000 00012570 012C 000B 0096 00 01 0A 7E 06 01 0000 FF0000010001 0195 0052 00000000";
        string Of(string bus, string master)
        {
            var port = Part(Ids.Interface, "DP interface_1", 1, 0x8200, 70);
            port.Attributes[Ids.Records] = Sparse((0x2103, H.Bytes(bus)), (0x2104, H.Bytes(master)));
            var timing = ProfibusTiming.Of(port);
            return timing is null ? "-" : $"{timing.TypicalRotation} {timing.AnswerCycles} {timing.IsComplete} {timing.IsIsochronous}";
        }
        c.Eq("1550 142 True False", Of(Bus, Master), "1.5 Mbps");
        c.Eq("1550 142 False False", Of(Bus, Master.Replace("0F04", "0F05", StringComparison.Ordinal)), "a byte that does not follow from the settings");
        c.Eq("1550 142 False False", Of(Bus.Replace("0090", "0091", StringComparison.Ordinal), Master), "a time that does not follow from the watchdog");
        c.Eq("37560 17 True True", Of(CycleBus, Cycle), "isochronous mode");
        ProfibusTiming Timing(string bus, string master)
        {
            var port = Part(Ids.Interface, "DP interface_1", 1, 0x8200, 70);
            port.Attributes[Ids.Records] = Sparse((0x2103, H.Bytes(bus)), (0x2104, H.Bytes(master)));
            return ProfibusTiming.Of(port)!;
        }
        c.Eq("1550,,,,37560", string.Join(',', new[] { Timing(Bus, Master).Typical(142), Timing(Bus, Master).Typical(100), Timing(Bus, Master).Typical(255), Timing(Bus, Master).Typical(null), Timing(CycleBus, Cycle).Typical(null) }
            .Select(p => p.RawValue)), "only a calculated time that the CPU confirms");
        c.Eq(142, NetworkRecords.AnswerCycles(H.Bytes("220200080100 0000 0720 008E")), "cycles in the CPU");
        c.Eq(null, NetworkRecords.AnswerCycles(H.Bytes("220200080100 0000 0721 008E")), "another content of the record");
        c.Eq("-", Of(Bus.Replace("7E 06", "7E 05", StringComparison.Ordinal), Master), "unknown transmission speed");
        c.Done();
    }

    [Test]
    public static void RecordsOfDpHeadModule()
    {
        const uint Assignment = 0x2303, Limits = 0x2301, Handling = 0x2305, Configuration = 0x2304, Empty = 0x2307; // number of the record + 1
        var c = new Check("records of the DP head module");
        (uint, byte[]) R(uint key, string data) => (key, H.Bytes(data));
        string Of(params (uint, byte[])[] records)
        {
            var (_, decoded) = NetworkRecords.Device([.. records]);
            return string.Join("|", decoded.Select(r => $"{r.Number:X} {r.State}"));
        }
        const string Data = "23030010010000004400004D4D08448700471184"; // 1 and 8 bytes of inputs
        c.Eq("2302 Decoded|2300 Decoded|2304 Decoded|2303 Decoded|2306 Decoded", Of(
            R(Assignment, "23020019010000003802030B81AB0080A0080521000002FF8100008101"), R(Limits, "230000100100000058A000F440F0000001000000"),
            R(Handling, "23040024010000003E3D3C3B3A39383735000081AB000064F40009F4020800000000000500000000"), R(Configuration, Data), R(Empty, "2306000401000000")), "every record is known");
        c.Eq("2304 Raw|2303 Decoded", Of(R(Handling, "23040024010000003E3D3C3B3A39383735000081AB000064F40008F4020800000000000500000000"), R(Configuration, Data)), "a length that does not fit the configuration");
        c.Eq("2302 Partly", Of(R(Assignment, "23020019010000003802030B81AB0080A0080521000004FF8100008101")), "other parameter blocks");
        string Option(string data) => NetworkRecords.Device([R(Assignment, data)]).Parameters.FirstOrDefault(x => x.Id == "OptionHandling")?.RawValue ?? "";
        c.Eq("True|False|", string.Join('|', new[] { "E1080521000003", "E1080521000002", "E0080521000002" }.Select(x => Option("23020019010000003802030B81AB0080" + x + "FF8100008101"))), "option handling of a head module");
        var parameters = NetworkRecords.Device([R(Assignment, "23020019010000003802030B81AB0080A0080521000002FF8100008101")]).Parameters;
        c.Eq("5 S7-compatible", string.Join("|", parameters.Where(p => p.Id == "DpProtocolMode").Select(p => $"{p.RawValue} {p.Value}")), "DP mode");
        string Watchdog(string data) => string.Join("|", NetworkRecords.Device([R(Assignment, data)]).Parameters.Where(p => p.Name.StartsWith("Watchdog ", StringComparison.Ordinal)).Select(p => $"{p.Name} {p.Value} {p.Unit}".Trim()));
        c.Eq("Watchdog time 60 ms, Watchdog time 30 ms, Watchdog factors 5, 6", string.Join(", ", new[] { "0203 0B 81AB 00 80", "0506 0B 81AB 00 84", "0506 0B 1234 00 84" }
            .Select(x => Watchdog("2302001901000000 38" + x + "A0080521000002FF8100008101"))), "steps of the watchdog time");
        // modules behind the head module: outputs and inputs, one byte for each module, the outputs behind their length
        const string Groups = "23030015010000004400004D4E088400004D97080400471000";
        c.Eq("2302 Decoded|2304 Decoded|2303 Decoded|2306 Decoded", Of(
            R(Assignment, "2302001A010000003002040B81AB00C0E1080521000002FF810000818101"), R(Handling, "23040024010000003E3D3C3B3A39383735000081AB000064F40101F4020800000000000500000000"),
            R(Configuration, Groups), R(Empty, "230600080100000000000200")), "head module of the ET 200SP with modules");
        c.Eq("2303 Decoded|2306 Raw", Of(R(Configuration, Groups), R(Empty, "230600080100000000000201")), "an output that is not zero");
        const string Large = "2302001B010000003002040B81AA00C0E0080521000000FF81000001010101";
        c.Eq("2302 Decoded|2300 Decoded|2304 Decoded|2303 Decoded|2306 Decoded", Of(
            R(Assignment, Large), R(Limits, "230000100100000048A000F440F0000001000000"), R(Handling, "23040024010000003E3D3C3B3A39383735000081AA00012CF40408F4020800000000000500000000"),
            R(Configuration, "2303001E01000000050000050000050000050100450700006D2106850300006D1C05"), R(Empty, "2306000B0100000000000500000000")), "head module of the ET 200MP");
        c.Eq("2302 Partly", Of(R(Assignment, Large[..^2] + "81")), "no potential groups in the ET 200MP");
        c.Eq("enabled", NetworkRecords.Device([R(Assignment, Large)]).Parameters.Single(p => p.Name == "Fail-safe mode").Value, "fail-safe mode");
        c.Done();
    }

    /// <summary>The operating mode of this output module only shows in the length of its outputs, and it decides about a diagnosis.</summary>
    [Test]
    public static void ConditionOutsideOfTheRecord()
    {
        var c = new Check("condition on a setting outside of the record");
        const string Order = "6ES7 132-6BD20-0DA0";
        byte[] data = [0x40, 0x02, 0x01, 0x02, 0x00, 0x8C, 0x04, 0x08, .. new byte[32]];
        foreach (var (mode, state, overflow) in new[] { ("7", HardwareRecordState.Decoded, "True"), ("56", HardwareRecordState.Decoded, null), ("", HardwareRecordState.Partly, null) })
        {
            var p = new List<HardwareParameter>();
            List<HardwareParameter> others = mode.Length > 0 ? [ParameterTexts.Create("Module", "OperatingMode", mode)] : [];
            c.Eq(state, ParameterLayouts.Decode(Order, "V2.0", [(128, data)], p, null, others).Single().State, "mode " + mode);
            c.Eq(overflow, p.FirstOrDefault(x => x.Id == "DiagnosticsOverflow")?.RawValue, "overflow, mode " + mode);
            c.Eq("True", p.FirstOrDefault(x => x.Id == "DiagnosticsShortCircuitToGround")?.RawValue, "short-circuit, mode " + mode);
        }
        c.Done();
    }

    /// <summary>A field whose condition names an attribute nobody decodes would never be shown.</summary>
    [Test]
    public static void LayoutConditions()
    {
        var c = new Check("conditions of the parameter layouts");
        using var stream = typeof(ParameterLayouts).Assembly.GetManifestResourceStream("OpenPEData.Online.S7CommPlus.Hardware.module-parameters.txt")!;
        using var reader = new StreamReader(stream);
        var modules = ParameterLayouts.Read(reader).SelectMany(r => r.Value.Select(v => (Module: r.Key.OrderNumber + "/" + v.Key, v.Value))).GroupBy(x => x.Module, x => x.Value);
        var lost = new List<string>();
        foreach (var module in modules)
        {
            var blocks = module.SelectMany(l => l.Blocks).ToList();
            foreach (var block in blocks)
                foreach (var f in block.Fields.Where(f => f.Condition is not null))
                {
                    string other = f.Condition!.Id;
                    bool interrupt = other.StartsWith("HardwareInterrupt", StringComparison.Ordinal) && other.EndsWith("Active", StringComparison.Ordinal); // an object of its own
                    if (!interrupt && other.Split('/').Any(id => !ValueStatus.Knows(module.Key[..module.Key.IndexOf('/')], id) && !blocks.Any(b => (b.Group == block.Group || b.Group.Length == 0) && b.Fields.Any(x => x.Id == id)))) lost.Add($"{module.Key} {f.Id} ?{other}");
                    if (f.Condition.Without.Length == 0) lost.Add($"{module.Key} {f.Id}: condition without a value it does not hold for");
                }
        }
        c.Eq("", string.Join(Environment.NewLine, lost), "fields that can never be shown");
        c.Done();
    }

    [Test]
    public static void ReactionOfInputsToAnError()
    {
        var c = new Check("reaction of digital inputs to an error");
        string Decode(string order, uint? options)
        {
            var o = Object(Ids.IoSubmodule);
            if (options is { } value) o.Attributes[Ids.SubmoduleOptions] = Number(value);
            var p = new List<HardwareParameter>();
            SettingRecords.InputsOnError(o, order, p);
            return p.SingleOrDefault()?.Value ?? "-";
        }
        c.Eq("Substitute value 0", Decode("6ES7 521-1BL00-0AB0", 0), "substitute value");
        c.Eq("Substitute value 0", Decode("6ES7 131-6BF01-0BA0", 8), "substitute value, module without a firmware version");
        c.Eq("Last value is kept", Decode("6ES7 133-6BH00-0BA0", 4), "last value");
        c.Eq("-", Decode("6ES7 522-1BL01-0AB0", 0), "outputs do not have this setting");
        c.Eq("-", Decode("6ES7 521-1BL00-0AB0", null), "not given by the CPU");
        c.Done();
    }

    [Test]
    public static void ValueStatusOfModules()
    {
        var c = new Check("value status out of the input bytes");
        string text = "", firmware = "V2.2";
        string Decode(string order, params int[] inputs)
        {
            var o = Object(Ids.IoSubmodule);
            if (inputs.Length > 0) o.Attributes[Ids.Addresses] = Struct((Ids.InputStart, Number(0)), (Ids.InputLength, Number(inputs[0])), (Ids.OutputLength, Number(inputs.ElementAtOrDefault(1))));
            var p = new List<HardwareParameter>();
            ValueStatus.Decode(o, order, firmware, p);
            text = p.SingleOrDefault()?.Value ?? "";
            return p.SingleOrDefault()?.RawValue ?? "-";
        }
        c.Eq("False True -", $"{Decode("6ES7 531-7KF00-0AB0", 16)} {Decode("6ES7 531-7KF00-0AB0", 17)} {Decode("6ES7 531-7KF00-0AB0", 99)}", "analog inputs");
        c.Eq("False True -", $"{Decode("6ES7 522-1BH01-0AB0", 0)} {Decode("6ES7 522-1BH01-0AB0", 2)} {Decode("6ES7 522-1BH01-0AB0")}", "outputs");
        c.Eq("False True -", $"{Decode("6ES7 540-1AB01-0AA0", 8)} {Decode("6ES7 540-1AB01-0AA0", 32, 32)} {Decode("6ES7 540-1AB01-0AA0", 32)}", "performance mode of a serial interface module");
        c.Eq("20 149", $"{Decode("6ES7 137-6BD00-0BA0", 20, 16)} {Decode("6ES7 137-6BD00-0BA0", 8)}", "size of the data of an IO-Link master");
        c.Eq("147 32 and 32", $"{Decode("6ES7 137-6BD00-0BA0", 32, 32)} {text}", "32 bytes in both directions");
        c.Eq("False", Decode("6ES7 521-1BH50-0AA0", 2), "version with this setting");
        firmware = "V1.0";
        c.Eq("-", Decode("6ES7 521-1BH50-0AA0", 2), "version without this setting");
        firmware = "V2.0";
        c.Eq("32 32 and 32", $"{Decode("6ES7 137-6BD00-0BA0", 32, 32)} {text}", "this version has another code for the same size");
        c.Eq("1 1 and 1", $"{Decode("6ES7 137-6BD00-0BA0", 1, 1)} {text}", "one byte in both directions");
        firmware = "";
        c.Eq(" 32 and 32", $"{Decode("6ES7 137-6BD00-0BA0", 32, 32)} {text}", "version not known: no code");
        c.Eq("-", Decode("6ES7 000-0AA00-0AA0", 1), "unknown module");
        string AsiStatus(string order, int start, int length, string version = "V2.0")
        {
            var o = Object(Ids.IoSubmodule);
            o.Attributes[Ids.Addresses] = Struct((Ids.InputStart, Number(start)), (Ids.InputLength, Number(length)));
            var p = new List<HardwareParameter>();
            ValueStatus.AsiStatus(o, order, version, p);
            return string.Join(' ', p.Select(x => x.RawValue));
        }
        c.Eq("32 True 516 4 516.4 516.5 516.6 516.7|16 False||32|", string.Join("|", AsiStatus("3RK7 137-6SA00-0BC1", 500, 32), AsiStatus("3RK7 137-6SA00-0BC1", 500, 16),
            AsiStatus("3RK7 137-6SA00-0BC1", 500, 8), AsiStatus("3RK7 137-6SA00-0BC1", 500, 32, "V1.0"), AsiStatus("6ES7 137-6BD00-0BA0", 500, 32)),
            "status of the AS-i network: largest input area, smaller one, length not known, first version, other module");
        Dictionary<ulong, string> TypeValue(string value) => new() { [HardwareObject.Extended | 1] = value };
        c.Eq("V2.2", ModuleVersions.Find("6ES7 137-6BD00-0BA0", TypeValue("0C8762C0")), "the same type in a project of TIA Portal V16");
        c.Eq("V2.0|V2.2||", string.Join("|", ModuleVersions.Find("6ES7 137-6BD00-0BA0", TypeValue("16D781B1")), ModuleVersions.Find("6ES7 137-6BD00-0BA0", TypeValue("85237B2A")),
            ModuleVersions.Find("6ES7 137-6BD00-0BA0", TypeValue("00000000")), ModuleVersions.Find("6ES7 137-6BD00-0BA0", [])), "version out of the type value: known, known, unknown, missing");
        PObject zero = Part(Ids.IoSubmodule, "DI", 1, 1, 257, "6ES7 131-6BF01-0BA0 ");
        byte[] block = zero.Bytes(Ids.Identification);
        (block[47], block[48], block[49]) = (0, 0, 0);
        c.Eq("V0.0", zero.Identification().Firmware, "V0.0 is a version");
        block[46] = 0;
        c.Eq("", zero.Identification().Firmware, "no version in the identification");
        c.Done();
    }

    [Test]
    public static void CommunicationWithTheCpu()
    {
        var c = new Check("communication processor and CPU");
        var p = new List<HardwareParameter>();
        const string Header = "6020 0000 0203 0000", Jobs = "0101 000A 0007 0003 0004 00000000", Memory = "0202 0010 00007D00 4E20 0300 03E9 0001 0000 4E1F", Source = "2903 0008 00000001 00000000";
        const string Life = "0302 0006 4C6966650000 0402 0002 0001", Time = "0502 0004 41736B00 0602 0002 0001 0702 0008 44622E54696D6500 0802 0002 0001"; // the content of a reference is not used
        const string Diagnosis = "0902 0004 41736B00 0A02 0002 0001 0B02 0006 46756C6C0000 0C02 0002 0001 0D02 0006 436F756E7400 0E02 0002 0001 0F02 0006 44622E495000 1002 0002 0001 2702 0004 526D7400 2802 0002 0001";
        bool Decode(params string[] parts)
        {
            p.Clear();
            byte[] record = H.Bytes(string.Join(' ', parts));
            record[3] = (byte)(record.Length - 4);
            return SettingRecords.Decode(0x6020, record, profibus: false, p);
        }

        c.Eq(true, Decode(Header, Jobs, Memory, Life, Time, Diagnosis, Source), "everything in use");
        c.Eq("Pause between two cycles: 7 ms|Write jobs at a time: 3|Read jobs at a time: 4|Size of the frame memory: 32000 frames", string.Join('|', p.Take(4)), "numbers");
        c.Eq("True|True|True", string.Join('|', p.Where(x => x.Id.EndsWith("Active", StringComparison.Ordinal)).Select(x => x.RawValue)), "uses");
        c.Eq("Life|Ask|Db.Time|Ask|Full|Count|Db.IP|Rmt", string.Join('|', p.Where(x => x.Id.EndsWith("Tag", StringComparison.Ordinal)).Select(x => x.Value)), "tags");
        c.Eq("CPU of the station", p.Single(x => x.Id == "TimeOfDaySyncDaySource").Value, "source of the time of day");
        c.Eq(true, Decode(Header, Jobs, Memory, Time, Source), "time of day only");
        c.Eq("False|True|False", string.Join('|', p.Where(x => x.Id.EndsWith("Active", StringComparison.Ordinal)).Select(x => x.RawValue)), "one use");
        c.Eq(true, Decode(Header.Replace("0203", "0202", StringComparison.Ordinal), Jobs, Memory, Source), "older version");
        c.Eq("None", p.Single(x => x.Id == "TimeOfDaySyncDaySource").Value, "the older version does not tell the local station from no source");
        c.Eq(true, Decode(Header.Replace("0203", "0201", StringComparison.Ordinal), Source), "type without the numbers");
        c.True(p.All(x => x.Id != "TimeOfDaySyncDaySource"), "no source without the numbers");
        // telecontrol: protocol, port, UTC
        string Telecontrol(string memory, string on)
        {
            if (!Decode(Header, Jobs, memory, Source)) return "not decoded";
            p.Add(new("", "", on, "", "TelecontrolCommunicationActive", on));
            CommunicationServices.RemoveFixed("6GK7 542-6VX00-0XE0", "V2.0", p);
            return string.Join('|', p.Where(x => x.Id is "ProtocolType" or "ListenerPort" or "SecureListenerPort" or "UseUTCActivate" or "St7SubscriberNumber" or "St7CpuSubscriberNumber").Select(x => x.Value));
        }
        const string Dnp = "0202 0010 00007D00 4E9B 0100 0000 0000 0000 4E1F", Iec = "0202 0010 00007D00 0964 0201 0000 0000 0000 4E1E";
        c.Eq("ST7|1001|1|Disabled", Telecontrol(Memory, "True"), "ST7");
        c.Eq("ST7|1234|77|Disabled", Telecontrol(Memory.Replace("03E9 0001", "04D2 004D", StringComparison.Ordinal), "True"), "subscriber numbers");
        c.Eq("DNP3|20123|19999|Disabled", Telecontrol(Dnp, "True"), "DNP3");
        c.Eq("IEC 60870-5-104|2404|19998|Enabled", Telecontrol(Iec, "True"), "IEC");
        c.Eq("", Telecontrol(Memory, "False"), "telecontrol not in use");
        c.Eq("not decoded", Telecontrol(Dnp.Replace("9B 0100", "9B 0400", StringComparison.Ordinal), "True"), "another protocol");
        c.Eq(true, Decode(Header.Replace("0203", "0201", StringComparison.Ordinal), Life.Replace("0302 0006", "0301 0006", StringComparison.Ordinal), Source), "form of the watchdog in the first version");
        c.Eq("Life", p.Single(x => x.Id == "WatchdogMonitoringTag").Value, "watchdog of the first version");
        c.Eq("False|False|False", $"{Decode(Header, Jobs, Memory, "1302 0004 41736B00", Source)}|{Decode(Header, Jobs, Memory)}|{Decode(Header, Jobs, Memory.Replace("0001 0000 4E1F", "0001 0001 4E1F", StringComparison.Ordinal), Source)}", "unknown setting, no source, other constant");
        c.Eq(0, p.Count, "nothing from a record that is not known");
        c.Done();
    }

    [Test]
    public static void TelecontrolProtocols()
    {
        var c = new Check("settings of the telecontrol protocols");
        var p = new List<HardwareParameter>();
        const string Unused = "0202 000C 01 0000000000000000000000";
        string iecGeneral = "0101 002C 0100 1234 0201 00000000 01 17 0003 001F 0011 000B 0021 0009 000E 0025 0029" + new string('0', 28);
        string iecEvents = "0503 0064 0101 0000 00000033 00000035 00000037 00000039 0000003B 0000003D 0000003F 00000041" + new string('0', 64) + "0034 0036 0038 003A 003C 003E 0040 0042" + new string('0', 32);
        bool Iec(string general, string events) { p.Clear(); return CommunicationServices.DecodeIec104(H.Bytes(("0000" + general + Unused + events).Replace(" ", "")), p); }
        string Of(string id) => p.Single(x => x.Id == id).RawValue;
        c.Eq(true, Iec(iecGeneral, iecEvents), "IEC 60870-5-104");
        c.Eq("4660|18.52|23|True|True", string.Join('|', new[] { "ASDUAddressValue", "StructuredASDUAddressValue", "IecMaximumCommandAge", "IecActTerm", "IecSequentialTransfer" }.Select(Of)), "station");
        c.Eq("3|31|17|11|33|14|9|37|41", string.Join('|', new[] { "IecSelectOperateTime", "IecT0", "IecT1", "IecT2", "IecT3", "IecK", "IecW", "IecPollingInterval", "IecEventsPerCall" }.Select(Of)), "transmission");
        c.Eq("51 52|53 54|55 56|57 58|59 60|61 62|63 64|65 66", string.Join('|', Enumerable.Range(1, 8).Select(i => $"{Of($"IecEvents{i}")} {Of($"IecHoldTime{i}")}")), "events");
        c.Eq("Hold time after an event, type IDs 15 and 37", p.Single(x => x.Id == "IecHoldTime8").Name, "last kind of events");
        c.Eq(false, Iec(iecGeneral.Replace("0201 0000", "0201 0001", StringComparison.Ordinal), iecEvents), "unknown place of the station");
        c.Eq(false, Iec(iecGeneral, iecEvents.Replace("0064 0101", "0064 0102", StringComparison.Ordinal)), "unknown transfer");
        c.Eq(0, p.Count, "nothing from a record that is not known");

        string dnpGeneral = "0101 0028 0100 10E1 0201 0000 0000 0100 0003 0402 0007 0143 0044 0025 0029 0008" + new string('0', 24);
        string dnpEvents = "0503 0020 0100 0200 0000 0000003D 0000003E 0000003F 0040 0041 0042" + new string('0', 16);
        bool Dnp(string general, string events) { p.Clear(); return CommunicationServices.DecodeDnp3(H.Bytes(("0000" + general + Unused + events).Replace(" ", "")), p); }
        c.Eq(true, Dnp(dnpGeneral, dnpEvents), "DNP3");
        c.Eq("4321|True|3|8|4|7|37|41|67|68", string.Join('|', new[] { "Dnp3Address", "Dnp3CheckPartnerAddress", "IecSelectOperateTime", "Dnp3ConnectionMonitoringTime", "Dnp3LinkRetries", "Dnp3LinkConfirmationTime",
            "IecPollingInterval", "IecEventsPerCall", "Dnp3UnsolicitedRetries", "Dnp3UnsolicitedConfirmationTime" }.Select(Of)), "numbers");
        c.Eq("Partner is informed|For messages in several segments|Class 2", string.Join('|', new[] { "Dnp3ReactionToStop", "Dnp3LinkConfirmation", "Dnp3ImageEventClass" }.Select(id => p.Single(x => x.Id == id).Value)), "selections");
        c.Eq("61 64|62 65|63 66", string.Join('|', Enumerable.Range(1, 3).Select(i => $"{Of($"Dnp3Buffer{i}")} {Of($"Dnp3Delay{i}")}")), "events by class");
        c.Eq(false, Dnp(dnpGeneral.Replace("0402", "0403", StringComparison.Ordinal), dnpEvents), "unknown confirmation");
        c.Eq(false, Dnp(dnpGeneral, dnpEvents[..^4]), "record that is too short");

        const string Two = "0202 0010 01 000000000000000000 0002 0007 0104";
        string iecOfTwo = iecGeneral[..^28] + new string('0', 16) + "0002" + new string('0', 8), dnpOfTwo = dnpGeneral[..^24] + new string('0', 12) + "0002" + new string('0', 8);
        byte[] Record(string general, string partners, string events) => H.Bytes(("0000" + general + partners + events).Replace(" ", ""));
        c.Eq("True 7, 260", $"{CommunicationServices.DecodeIec104(Record(iecOfTwo, Two, iecEvents), p)} {p.Single(x => x.Id == "TelecontrolPartners").Value}", "partners with IEC 60870-5-104");
        p.Clear();
        c.Eq("True 7, 260", $"{CommunicationServices.DecodeDnp3(Record(dnpOfTwo, Two, dnpEvents), p)} {p.Single(x => x.Id == "TelecontrolPartners").Value}", "partners with DNP3");
        p.Clear();
        c.Eq("False False", $"{CommunicationServices.DecodeIec104(Record(iecGeneral, Two, iecEvents), p)} {CommunicationServices.DecodeDnp3(Record(dnpGeneral, Two, dnpEvents), p)}", "number of partners that does not fit");
        c.Eq(0, p.Count, "nothing from a record that does not fit");
        c.Done();
    }

    /// <summary>The telecontrol connections of a communication processor: partner and path of each.</summary>
    [Test]
    public static void TelecontrolConnections()
    {
        var c = new Check("telecontrol connections");
        var p = new List<HardwareParameter>();
        string first = "0101 001A 0001 0000 0104 05010101" + new string('0', 24) + "0005 0000 0203 003A 8000 0001 0100 0001 0964 00AB 000D 0025" + new string('0', 52) + "000C 3139382E35312E3130302E37 0000",
            second = "0101 001A 0002 0000 0005 05010101" + new string('0', 24) + "0005 0000 0203 0038 8000 0000 0100 0001 0964 00B4 000A 0000" + new string('0', 52) + "000B 3139322E302E322E32303100";
        bool Decode(string text) { p.Clear(); return CommunicationServices.DecodeConnections(H.Bytes(text.Replace(" ", "")), p); }
        string Of(string group) => string.Join('|', p.Where(x => x.Group == group).Select(x => $"{x.Id["Connection".Length..]} {x.Value}{(x.Unit.Length > 0 ? " " + x.Unit : "")}"));
        c.Eq(true, Decode("0000 0002" + first + second), "two connections");
        c.Eq("Partner 260|Address 198.51.100.7|Port 2404|TcpMonitoring Enabled|TcpMonitoringTime 171 s|KeepAliveTimeout 13 s|PartnerMonitoringTime 37 s", Of("Telecontrol connection 1"), "with monitoring");
        c.Eq("Partner 5|Address 192.0.2.201|Port 2404|TcpMonitoring Disabled|PartnerMonitoringTime 0 s", Of("Telecontrol connection 2"), "without monitoring");
        c.Eq("True 0", $"{Decode("0000 0000")} {p.Count}", "no connection");
        c.Eq("False|False|False", $"{Decode("0000 0001" + first + second)}|{Decode("0000 0002" + first)}|{Decode("0000 0001" + first.Replace("05010101", "05010201", StringComparison.Ordinal))}", "records that are built differently");
        c.Eq(0, p.Count, "nothing from a record that is not known");
        c.Done();
    }

    [Test]
    public static void CableLengths()
    {
        var c = new Check("cable lengths");
        const string Cpu = "6ES7 518-4AP00-0AB0", Drive = "6SL3 210-5FB10-1UFx";
        HardwareParameter[] Port(string delay, string selection) => [new("", "", "", "", "MonitoredLineDelay", delay), new("", "", "", "", "SignalDelaySelection", selection)];
        string Cable(string delay, string selection, string from, string to) => PortDelays.Cable(Port(delay, selection), from, to)?.ToString() ?? "-";
        c.Eq("Cable length: 100 m", Cable("1260", "CableLength", Cpu, Drive), "CPU to drive");
        c.Eq("Cable length: 20 m", Cable("602", "CableLength", Drive, Cpu), "drive to CPU");
        c.Eq("Signal delay: 1.5 µs", Cable("2204", "SignalDelayTime", Drive, Drive), "entered time");
        const string NoFit = "Cable length: not known: the monitored line delay does not fit the port delays";
        c.Eq(NoFit, Cable("600", "CableLength", Cpu, Drive), "too short");
        c.Eq("Cable length: none selected, signal delay 0.601 µs|Cable length: none selected, signal delay 0.3 µs",
            $"{Cable("1261", "CableLength", Cpu, Drive)}|{Cable("960", "CableLength", Cpu, Drive)}", "a delay entered earlier");
        c.Eq("Signal delay: not known: the CPU holds the sum with the port delays, and those of this type or of the partner are not known", Cable("1260", "SignalDelayTime", Cpu, "6ES7 000-0AA00-0AA0"), "unknown type");
        c.Eq("-", PortDelays.Cable([], Cpu, Drive)?.ToString() ?? "-", "nothing monitored");
        const string Head = "6ES7 155-6AU00-0BN0", Adapter = "/193-6AR00-0AA0";
        c.Eq("Cable length: 100 m", Cable("1304", "CableLength", $"{Head}:V3.1{Adapter}", "6ES7 155-5AA00-0AB0:V3.0"), "head with its ports on a bus adapter");
        c.Eq("Cable length: 100 m", Cable("1346", "CableLength", $"{Head}:V3.3{Adapter}", "6ES7 155-5AA00-0AB0:V3.0"), "other delays from a newer firmware on");
        c.True(Cable("1304", "CableLength", $"{Head}:V3.2{Adapter}", Cpu).Contains("not known", StringComparison.Ordinal), "a firmware that is not in the table");
        c.True(Cable("1304", "CableLength", $"{Head}:V3.1/193-6AG00-0AA0", Cpu).Contains("not known", StringComparison.Ordinal), "another bus adapter");

        HardwareModule Module(string orderNumber, int id, string device, params HardwareParameter[] port) => new()
        {
            Name = device, OrderNumber = orderNumber,
            Submodules = [new HardwareModule { Name = "Interface", Network = new() { DeviceName = device }, Submodules = [new HardwareModule { Name = "Port_1", Position = "1 X1 P1", HardwareId = id, Parameters = port }] }],
        };
        var configuration = new HardwareConfiguration
        {
            Modules = [Module(Cpu, 65, "cpu", Port("1260", "CableLength"))],
            IoSystems = [new HardwareIoSystem { Devices = [new HardwareDevice { Name = "drive", Network = new() { DeviceName = "drive" }, Modules = [Module(Drive, 270, "drive", Port("1082", "CableLength"))] }] }],
        };
        string Lengths(params (int, string)[] partners) => string.Join('|', PortDelays.WithCables(configuration, partners.ToDictionary(x => x.Item1, x => ("port-001", x.Item2))).AllModules()
            .SelectMany(m => m.Parameters).Where(x => x.Id == "CableLength").Select(x => x.Value));
        c.Eq("100|100", Lengths((65, "drive"), (270, "cpu")).Replace(" m", ""), "both ports");
        c.Eq("100|100", string.Join('|', PortDelays.WithCables(configuration with
        {
            Modules = [Module(Cpu, 65, "", Port("1260", "CableLength"))],
            IoSystems = [new HardwareIoSystem { Devices = [new HardwareDevice { Name = "drive", Network = new() { DeviceName = "drive" }, Modules = [Module(Drive, 270, "drive", Port("1082", "CableLength"))] }] }],
        }, new Dictionary<int, (string, string)> { [65] = ("port-001", "drive") }).AllModules().SelectMany(m => m.Parameters).Where(x => x.Id == "CableLength").Select(x => x.Value)).Replace(" m", ""), "CPU without a device name");
        c.Eq("20|20", string.Join('|', PortDelays.WithCables(configuration with
        {
            Modules = [Module(Cpu, 65, "", new("", "", "", "", "SignalDelaySelection", "CableLength"), PortDelays.Entered("0", "120")!)],
            IoSystems = [new HardwareIoSystem { Devices = [new HardwareDevice { Name = "drive", Network = new() { DeviceName = "drive" }, Modules = [Module(Drive, 270, "drive")] }] }],
        }, new Dictionary<int, (string, string)> { [65] = ("port-001", "drive") }, new HashSet<int> { 65 }).AllModules().SelectMany(m => m.Parameters).Where(x => x.Id == "CableLength").Select(x => x.Value)).Replace(" m", ""), "a device that does not know its partner");
        (string, string)? Partner(string text) => SettingRecords.NamedPartner(Object(Ids.Port, (Ids.SubmoduleProperties, new PValue { Datatype = S7Datatype.Blob, Scalar = Encoding.UTF8.GetBytes(text) })));
        c.Eq(("port-001", "drive 1"), Partner("2;#1078=\"drive 1\u00011\u00010\""), "the partner by its entered name");
        c.Eq(null, Partner("2;#1078=\"drive 1\""), "a name without a port");
        c.Eq("Cable length: 100 m|Cable length: 100 m", $"{Cable("986", "CableLength", "6ES7 511-1AK02-0AB0:V2.5", "6ES7 155-5AA00-0AC0:V4.4")}|{Cable("986", "CableLength", "6ES7 516-3AN02-0AB0:V2.9", $"6ES7 155-6AU01-0CN0:V4.2{Adapter}")}", "other CPUs");
        c.Eq("", Lengths((65, "other")), "no length for a partner outside of the configuration");
        c.Eq("Cable length: 100 m|Cable length: 20 m", $"{PortDelays.Entered("0", "600")}|{PortDelays.Entered("0", "120")}", "delay of the cable alone");
        c.Eq("Signal delay: 1.5 µs", PortDelays.Entered("1", "1500")!.ToString(), "entered time without monitoring");
        c.Eq($"Cable length: none selected, signal delay 0.601 µs|Signal delay: {PlainTextGaps.Mark}", $"{PortDelays.Entered("0", "601")}|{PortDelays.Entered("1", "x")}", "no length to select, no number");
        c.Eq("None", PortDelays.Entered("0", "601")!.RawValue, "no length");
        HardwareParameter[] alone = [new("", "", "", "", "SignalDelaySelection", "CableLength"), PortDelays.Entered("0", "120")!];
        configuration = new HardwareConfiguration { Modules = [Module(Cpu, 65, "cpu", alone), Module(Drive, 270, "drive", alone), Module(Drive, 271, "old")] };
        c.Eq("20 m|20 m", Lengths((65, "drive"), (270, "cpu")), "ports without monitoring of the line delay");
        c.Eq("20 m", Lengths((65, "old"), (270, "cpu")), "no length where the partner does not have the setting");
        var head = Module("6ES7 155-6AU02-0BN0", 280, "head", Port("945", "CableLength")) with { Firmware = "V6.4" };
        var adapter = new HardwareModule { Name = "BA 2xRJ45", OrderNumber = "6ES7 193-6AR00-0AA0", Submodules = head.Submodules[0].Submodules };
        configuration = new() { Modules = [Module(Cpu, 65, "cpu", Port("1001", "CableLength"))], IoSystems = [new HardwareIoSystem { Devices = [new HardwareDevice { Name = "head", Network = new() { DeviceName = "head" }, Modules = [head with { Submodules = [head.Submodules[0] with { Submodules = [] }, adapter] }] }] }] };
        c.Eq("100|100", Lengths((65, "head"), (280, "cpu")).Replace(" m", ""), "to a port on a bus adapter");
        c.Done();
    }

    [Test]
    public static void TechnologyObjectsOfTheProgram()
    {
        var c = new Check("technology objects");
        PObject Block(uint relation, uint cls, string name, params (uint, PValue)[] more)
        {
            var o = Object(cls, [(S7Ids.ObjectVariableTypeName, Text(name)), (S7Ids.BlockNumber, Number(relation & 0xFFFF)), .. more]);
            o.RelationId = relation;
            return o;
        }
        var program = Object(1);
        program.Children.AddRange([
            Block(0x8A0E0007, 4600, "Cam_1", (TechnologyObjects.Kind, Number(10)), (TechnologyObjects.Assignments, Blob("010000000100000002000000020000000100000000000000"))),
            Block(0x8A0E0002, 4600, "Axis_1", (TechnologyObjects.Kind, Number(3)), (TechnologyObjects.Assignments, Blob("0100000000000000"))),
            Block(0x8A0E0009, 2574, "Controller_1", (TechnologyObjects.InstanceType, Number(0x0205046A))),
            Block(0x8A0E000A, 2574, "Data_1"), Block(0x8A20046A, 2578, "PID_Compact"), Block(0x8A0E000B, 2574, "Timer_1", (TechnologyObjects.InstanceType, Number(0x0205046F))),
            Block(0x8A0E000C, 4600, "Encoder_1", (TechnologyObjects.Kind, Number(2))), Block(0x8A0E000D, 4600, "Probe_1", (TechnologyObjects.Kind, Number(9))),
            Block(0x8A0E000E, 2574, "Basic_1", (TechnologyObjects.InstanceType, Number(0x02050470))), Block(0x8A200470, 2578, "CONT_C")]);
        c.Eq("2 Axis_1 TO_PositioningAxis |7 Cam_1 TO_OutputCam Axis_1|9 Controller_1 PID_Compact |12 Encoder_1 TO_ExternalEncoder |13 Probe_1 TO_MeasuringInput |14 Basic_1 CONT_C ",
            string.Join('|', TechnologyObjects.Find([program]).Select(o => $"{o.Object.Number} {o.Object.Name} {o.Object.TypeName} {string.Join(',', o.Object.AssignedObjects)}")), "found");

        List<HardwareParameter> Axis(params (string, string)[] values) => TechnologyObjects.Settings("TO_PositioningAxis", values);
        string Show(IEnumerable<HardwareParameter> p) => string.Join('|', p.Select(x => x.ToString()));
        c.Eq("Units.LengthUnit: mm|Units.VelocityUnit: mm/s|DynamicDefaults.Velocity: 100 mm/s|DynamicDefaults.Jerk: 5 mm/s³|Modulo.Length: 360 mm|Properties.MotionType: Rotary|Properties.MotionType: 9|Properties.UseHighResolutionPositionValues: False",
            Show(Axis(("Units.LengthUnit", "1013"), ("Units.VelocityUnit", "1062"), ("Position", "12"), ("StatusWord", "1"), ("DynamicDefaults.Velocity", "100"), ("DynamicDefaults.Jerk", "5"),
                ("Modulo.Length", "360"), ("Properties.MotionType", "1"), ("Properties.MotionType", "9"))), "units, texts and no states");
        c.Eq("Actor.Interface.AddressIn: %I68.0|Actor.Interface.AddressOut: not set|Actor.Interface.Extra: RID=16#00000001 AREA=16#10 DB_NUMBER=0 OFFSET=0",
            Show(Axis([.. AddressOf("Actor.Interface.AddressIn", "16#00000050", "16#81", "544"), .. AddressOf("Actor.Interface.AddressOut", "16#00000000", "16#00", "0"),
                .. AddressOf("Actor.Interface.Extra", "16#00000001", "16#10", "0")])), "addresses");
        var drive = new HardwareModule { Name = "Drive object", Submodules = [new HardwareModule { Name = "Telegram", TypeName = "SIEMENS telegram 105, PZD-10/10", Inputs = new(68, 20) }] };
        var hardware = new HardwareConfiguration { IoSystems = [new HardwareIoSystem { Devices = [new HardwareDevice { Name = "Device_1", Modules = [drive] }] }] };
        c.Eq("Actor.Interface.AddressIn: %I68.0|Actor.Interface.Module: Device_1, Drive object, Telegram (SIEMENS telegram 105, PZD-10/10)|Actor.Interface.Telegram: 105",
            Show(TechnologyObjects.WithModules(new() { Parameters = Axis(AddressOf("Actor.Interface.AddressIn", "16#00000050", "16#81", "544")) }, hardware).Parameters), "module and telegram of a drive");
        c.Eq("Sensor[1].Type: Absolute|Sensor[2..4].Type: Incremental|Modulo.Enable: TRUE",
            Show(TechnologyObjects.Folded(Axis(("Sensor[1].Type", "1"), ("Sensor[2].Type", "0"), ("Sensor[3].Type", "0"), ("Sensor[4].Type", "0"), ("Modulo.Enable", "TRUE")))), "equal elements once");
        c.Eq("Units.LengthUnit: ° (six decimals)|Properties.UseHighResolutionPositionValues: True", Show(Axis(("Units.LengthUnit", "1537"))), "high resolution");
        c.Eq("GAIN: 2.0|TI: T#20000MS", Show(TechnologyObjects.Settings("CONT_C", [("GAIN", "2.0"), ("TI", "T#20000MS"), ("sRestInt", "0.5"), ("sbArwHLmOn", "0")])), "basic controller without its internal states");
        c.Eq("Config.InputPerOn: TRUE|Config.OutputSelect: Output_PWM|CycleTime.Value: 0.1", Show(TechnologyObjects.Settings("PID_Compact", [("ESData_1", "16#02"), ("Config.InputPerOn", "TRUE"), ("CycleTime.Value", "0.1")])),
            "output of a controller");
        c.Eq("Retain.CtrlParams.Gain: 1.0|Retain.CtrlParams.SetByUser: TRUE|CycleTime.Value: 0.1", Show(TechnologyObjects.Settings("PID_Compact", [("ESData_2", "16#01"), ("Retain.CtrlParams.Gain", "1.0"), ("CycleTime.Value", "0.1")])),
            "parameters entered by hand");
        c.Eq("Mode: Manual|CycleTime.Value: 0.1", Show(TechnologyObjects.Settings("PID_Compact", [("Mode", "4"), ("PIDCtrl.PulseIn", "1"), ("CycleTime.Count", "3"), ("CycleTime.Value", "0.1")])), "controller");
        c.Done();

        static (string, string)[] AddressOf(string name, string rid, string area, string offset) =>
            [($"{name}.RID", rid), ($"{name}.AREA", area), ($"{name}.DB_NUMBER", "0"), ($"{name}.OFFSET", offset)];
    }

    [Test]
    public static void CounterModes()
    {
        var c = new Check("operating mode of the counters of a compact CPU");
        var cpu = new Dictionary<ulong, string> { [50] = Convert.ToBase64String([0, 1, 2, 9]) };
        c.Eq("277 269 278", string.Join(' ', Enumerable.Range(0, 3).Select(i => SettingRecords.CounterMode(cpu, i)?.RawValue)), "one byte for each counter");
        c.True(SettingRecords.CounterMode(cpu, 3) is null && SettingRecords.CounterMode(cpu, 4) is null && SettingRecords.CounterMode([], 0) is null, "unknown or missing: no mode");

        var shown = new List<HardwareParameter>();
        var state = ParameterLayouts.Decode("onboard HSC", "V4.1", [(128, H.Bytes("110C0000020489 2C453B8000 01F4 8583"))], shown, null, []);
        string Value(string id) => shown.Find(p => p.Id == id)?.Value ?? "";
        c.Eq("3000|500|500", $"{Value("ReferenceSpeed")}|{Value("StepsPerRevolution")}|{Value("IncrementsPerRevolution")}", "counter for motion control");
        c.Eq("Decoded", state[0].State.ToString(), "record of a counter for motion control");
        c.Eq("Rotary encoder|0", $"{Value("EncoderType")}|{shown.Find(p => p.Id == "SignalSelectionForReferenceMark0")?.RawValue}", "encoder with a zero track");

        // a signal type without signal evaluation, the reference mark comes from an input
        shown.Clear();
        state = ParameterLayouts.Decode("onboard HSC", "V4.1", [(128, H.Bytes("110C0000020009 35453B8000 0001 8583"))], shown, null, []);
        c.Eq("Decoded|1|", $"{state[0].State}|{shown.Find(p => p.Id == "SignalSelectionForReferenceMark0")?.RawValue}|{Value("SignalEvaluation")}", "encoder without a zero track");
        c.Done();
    }

    [Test]
    public static void SiplusUsesTheStandardType()
    {
        var c = new Check("SIPLUS modules and their standard type");
        c.Eq("6ES7 531-7KF00-7AB0|6ES7 531-7KF00-0AB0|6GK7 543-1AX00-0XE0|", string.Join('|', new[] { "6AG1 531-7KF00-7AB0", "6ES7 531-7KF00-0AB0", "6GK7 543-1AX00-0XE0", "" }.Select(ModuleNames.StandardType)), "order numbers");
        const string Counting = "10020000000000000000000000000000000000000000000000000000000000000000100E00000000000000000000000000000000000000000000000000000000";
        string Read(string type)
        {
            var shown = new List<HardwareParameter>();
            var state = ParameterLayouts.Decode(type, "V2.2", [(128, H.Bytes(Counting))], shown, null, []);
            return $"{state[0].State} {string.Join('|', shown.Select(x => $"{x.Id}={x.RawValue}"))}";
        }
        c.Eq(Read("6ES7 521-1BH00-0AB0"), Read("6AG1 521-1BH00-7AB0"), "same parameters");
        c.True(Read("6AG1 521-1BH00-7AB0").Contains("CountingConfigurationOnChannel0andChannel1=True", StringComparison.Ordinal), "the parameters are read");
        c.Done();
    }

    [Test]
    public static void SoftwareFlowControl()
    {
        var c = new Check("characters of the software flow control");
        foreach (var (flow, expected) in new[] { ("02", "18|20|12345"), ("01", "||") })
        {
            var shown = new List<HardwareParameter>();
            ParameterLayouts.Decode("6AG1 540-1AB01-7AA0", "V2.0", [(57, H.Bytes($"00390018 01000000 00000600 01000100 010002{flow} 12143039 01020000"))], shown, null, []);
            string Raw(string id) => shown.Find(p => p.Id == id)?.RawValue ?? "";
            c.Eq(expected, $"{Raw("XonCharacterHex")}|{Raw("XoffCharacterHex")}|{Raw("WaitForXonAfterXoff")}", $"flow control {flow}");
        }
        c.Done();
    }

    [Test]
    public static void DomainsOfSubnet()
    {
        var c = new Check("domains of a subnet");
        string All(string domains) => string.Join('|', SettingRecords.EthernetSubnet(Object(Ids.Subnet, (Ids.SubnetProperties, new PValue { Datatype = S7Datatype.Blob, Scalar = Encoding.UTF8.GetBytes($"2;#1033=\"{domains}\"") }))).Select(p => $"{p.Group}, {p.Name}: {p.Value}"));
        c.Eq("Sync domain A, High performance: Enabled|Sync domain A, Fast forwarding: Disabled|Sync domain B, High performance: Disabled|Sync domain B, Fast forwarding: Disabled"
            + "|MRP domain r1, Redundancy manager outside of the project: Disabled|MRP domain r2, Redundancy manager outside of the project: Enabled",
            All("A\u0003True\u00030\u0003PLC\\X1\u0003False\0B\u0003False\u00030\u0003 \u0003False\0\u0001\tPLC\\X1\u0086r1\u0003\t0\u0003False\0r2\u0003\u0003True"), "two sync domains, two rings");
        c.Eq($"Sync domain A, High performance: {PlainTextGaps.Mark}|Sync domain A, Fast forwarding: {PlainTextGaps.Mark}", All("A\u0003True\0\u0001\u0086"), "other number of fields");
        c.Eq($"Network settings, Sync domains and MRP domains: {PlainTextGaps.Mark}", All("A"), "other form");
        c.Done();
    }

    [Test]
    public static void OpcUaUsers()
    {
        var c = new Check("OPC UA users");
        var server = Object(Ids.OpcUa, (Ids.OpcUaServer, Number(1)));
        foreach (string name in new[] { "Reader", "Writer" }) server.Children.Add(Object(Ids.WebServerUser, (Ids.WebServerUserName, Text(name))));
        var p = new List<HardwareParameter>();
        GeneralParameters.Decode(server, p);
        c.Eq("User Reader: Login with a password|User Writer: Login with a password", string.Join('|', p.Where(x => x.Id.StartsWith("OpcUaUser[", StringComparison.Ordinal)).Select(x => $"{x.Name}: {x.Value}")), "users");
        c.Done();
    }

    [Test]
    public static void ChannelConfigurationOfTimers()
    {
        var c = new Check("channel configuration of a timer module");
        const string outputs = "A800280088008800880088008800E800";
        (string State, List<HardwareParameter> Shown) Decode(string pairs)
        {
            var p = new List<HardwareParameter>();
            var state = ParameterLayouts.Decode("6ES7 552-1AA01-0AB0", "V2.0", [(128, H.Bytes("0124000003000000" + pairs + outputs))], p).Single();
            return (state.State.ToString(), p);
        }
        string Configuration(string pairs) => Decode(pairs) is var (state, p) ? state + " " + p.Single(x => x.Name == ParameterTexts.Name("ChannelConfiguration")).RawValue : "";
        c.Eq("Decoded 2", Configuration("88008800880088008800880088008800"), "outputs only");
        c.Eq("Decoded 170", Configuration("98000202B80022039800020298000202"), "an output with an enable input in every pair");
        c.Eq("Decoded 11", Configuration("240F0000180022048800880088008800"), "three inputs");
        c.Eq("Decoded 255", Configuration("2002000010020204040F000000020002"), "inputs only");
        c.Eq("34 283 8", string.Join(' ', new[] { "Channel 0", "Channel 3", "Channel 8" }.Select(g => Decode("2002000010020204040F000000020002").Shown.Single(x => x.Group == g && x.Id == "OperatingMode").RawValue)), "modes of an input, an enable input and an output");
        var unknown = Decode("0C008800880088008800880088008800");
        c.True(unknown.State == "Partly" && unknown.Shown.All(x => x.Id != "ChannelConfiguration"), "unknown kind of channel: no configuration is claimed");
        c.Done();
    }

    [Test]
    public static void FixedValuesNeedTheKnownContent()
    {
        var c = new Check("values that the record does not hold itself");
        var layouts = ParameterLayouts.Read(new StringReader("M 6ES7 000-0NN00-0AA0/V1.0\nR 128 2 +\nK 0100\nF Smoothing 8 8 u\nF ChannelConfiguration 0 0 0=2"));
        string Shown(string hex)
        {
            var p = new List<HardwareParameter>();
            ParameterLayouts.Decode(layouts, "6ES7 000-0NN00-0AA0", "V1.0", [(128, H.Bytes(hex))], p);
            return string.Join(' ', p.Select(x => $"{x.Id}={x.RawValue}"));
        }
        c.Eq("Smoothing=5 ChannelConfiguration=2", Shown("0105"), "known content");
        c.Eq("Smoothing=5 =", Shown("0305"), "other content: marked, without a value");
        c.Done();
    }

    [Test]
    public static void ScalingOfMeasuredValues()
    {
        var c = new Check("scaling of measured values of an analog input");
        string Shown(string limit, string ends)
        {
            byte[] record = new byte[306];
            record[0] = 0x10; record[1] = 0x26; // channel 0: voltage, 5 V in both directions, low limit 1
            H.Bytes("0108002000800000").CopyTo(record, 2);
            H.Bytes(limit).CopyTo(record, 16);
            H.Bytes(ends).CopyTo(record, 32);
            var p = new List<HardwareParameter>();
            ParameterLayouts.Decode("6ES7 531-7NF00-0AB0", "V1.2", [(128, record)], p);
            return string.Join(' ', p.Where(x => x.Group == "Input 0" && (x.Id is "HardwareInterruptLowLimit1Value" or "ScaledHighNominalRangeLimit" or "ScaledLowNominalRangeLimit" or "InverseScaling"))
                .OrderBy(x => x.Id, StringComparer.Ordinal).Select(x => $"{x.Id}={x.RawValue}"));
        }
        c.Eq("HardwareInterruptLowLimit1Value=-2 InverseScaling=False ScaledHighNominalRangeLimit=5 ScaledLowNominalRangeLimit=-5", Shown("C0000000", "40A00000C0A00000"), "limit in the scaled unit");
        c.Eq("HardwareInterruptLowLimit1Value=3 InverseScaling=True ScaledHighNominalRangeLimit=-5 ScaledLowNominalRangeLimit=5", Shown("40400000", "C0A0000040A00000"), "inverted");

        // quantity and unit are in a property of the module; the numbers of the units start again with each quantity
        string Unit(byte quantity, byte unit)
        {
            byte[] record = new byte[306], property = new byte[69];
            record[0] = 0x10; record[1] = 0x26;
            H.Bytes("0109002000300000").CopyTo(record, 2 + 38);
            property[47 + 2] = quantity;
            property[48 + 2] = unit;
            var p = new List<HardwareParameter>();
            ParameterLayouts.Decode("6ES7 531-7NF00-0AB0", "V1.2", [(128, record), (-15, property)], p);
            return string.Join(' ', p.Where(x => x.Group == "Input 1" && (x.Id is "PhysicalQuantity" or "UnitsOfMeasure")).Select(x => x.Value));
        }
        c.Eq("Pressure hPa|Flow bar/s|Temperature °F|None None", string.Join('|', Unit(3, 2), Unit(5, 15), Unit(2, 1), Unit(0, 0)), "quantity and unit");
        c.Eq("Pressure", Unit(3, 40), "an unknown unit is not guessed");

        // the way the high current outputs are combined is in a property of the module; output 5 is only there with the first one
        foreach (var (code, text, output) in new[] { (0x18, "Channels 0 and 1", true), (0x28, "Channels 0, 1, 4 and 5", false) })
        {
            byte[] record = new byte[18], property = new byte[12];
            record[0] = 0x10;
            record[1] = 0x02;
            property[2] = (byte)code;
            var p = new List<HardwareParameter>();
            // the marks of the channels with settings of their own say nothing about it
            ParameterLayouts.Decode("6ES7 522-5BF00-0AB0", "V1.0", [(128, record), (-15, [0xDD]), (-14, property)], p);
            c.Eq(text, p.Find(x => x.Id == "HighCurrentConfiguration")?.Value, "high current outputs");
            c.Eq(output, p.Any(x => x.Group == "Output 5" && x.Id == "OperatingMode"), "output 5");
        }
        c.Done();
    }

    [Test]
    public static void FrontConnectors()
    {
        var c = new Check("wiring of the front connectors");
        string Wiring(string counters, string order)
        {
            var p = new List<HardwareParameter>();
            SettingRecords.FrontConnectors(Encoding.UTF8.GetBytes($"2;#50=\"{Convert.ToBase64String(H.Bytes(counters))}\""), p, order);
            return p.Count == 0 ? "-" : p.Single().Value;
        }
        const string big = "6ES7 512-1CK01-0AB0", small = "6ES7 511-1CK01-0AB0";
        c.Eq("Enabled|Disabled|-", string.Join('|', Wiring("02020202020201", big), Wiring("02020202020200", big), Wiring("02020202020201", small)), "setting of the CPU 1512C only");
        c.Eq(PlainTextGaps.Mark + "|" + PlainTextGaps.Mark, Wiring("02020202020202", big) + "|" + Wiring("0202020202", big), "unknown forms are marked");
        c.Done();
    }

    [Test]
    public static void CentralIsochronousMode()
    {
        var c = new Check("isochronous mode of central modules");
        string Settings(string mode, params HardwareParameter[] before) => For("6ES7 511-1AK02-0AB0", "V2.9", mode, before);
        string For(string order, string firmware, string mode, params HardwareParameter[] before)
        {
            var p = before.ToList();
            SettingRecords.CentralIsochronousMode(Encoding.UTF8.GetBytes($"2;#1=\"{mode}\""), p, order, firmware);
            return string.Join('|', p.Select(x => $"{x.Id}={x.RawValue}"));
        }
        var cycle = new HardwareParameter("Isochronous mode", "Data cycle", "2", "ms");
        c.Eq("SendClock=2|IsochronousTiToCalculationMode=AutomaticMinimum", Settings("1", cycle), "calculated");
        c.Eq("SendClock=2|IsochronousTiToCalculationMode=Manual", Settings("2", cycle), "by hand");
        c.Eq("||", string.Join('|', For("6ES7 511-1AK02-0AB0", "V2.5", "1"), For("6ES7 511-1CL03-0AB0", "V4.1", "1"), For("6ES7 512-1DM03-0AB0", "V4.1", "1")), "CPUs without this mode");
        c.Eq("IsochronousMode=False|IsochronousMode=False|IsochronousMode=False", string.Join('|', For("6ES7 516-3AN02-0AB0", "V2.9", "1"), Settings("1"), For("6ES7 511-1FL03-0AB0", "V4.1", "1")), "mode is off");
        string Source(bool ofIoSystem, HardwareParameter p) => string.Join('|', SettingRecords.WithSendClockSource(new HardwareModule { Parameters = [p] }, ofIoSystem).Parameters.Select(x => x.Value));
        c.Eq("Own clock of the CPU|2, Send clock of the IO system|2, 2", string.Join(", ", Source(false, cycle with { Id = "SendClock" }), Source(true, cycle with { Id = "SendClock" }), Source(true, cycle)), "source of the send clock");
        c.Done();
    }

    [Test]
    public static void ConfiguredAccessLevel()
    {
        var c = new Check("configured access level");
        string Level(long value, string order)
        {
            var p = new List<HardwareParameter>();
            GeneralParameters.Decode(Object(Ids.CpuCommon, (Ids.AccessLevel, Number(value))), p, order);
            return p.Single(x => x.Id == "PlcProtectionAccessLevel").Value;
        }
        const string second = "6ES7 516-3AN02-0AB0", third = "6ES7 516-3AP03-0AB0";
        c.Eq("Full access|Read access|HMI access|No access|Full access including fail-safe", string.Join('|', Enumerable.Range(1, 5).Select(v => Level(v, second))), "levels");
        c.Eq("Full access|" + PlainTextGaps.Mark + "|" + PlainTextGaps.Mark, Level(1, third) + "|" + Level(4, third) + "|" + Level(4, "6ES7 211-1AE40-0XB0"), "4 is no statement about the level in the third generation");
        string WithAccess(string? mode, string raw)
        {
            var level = ParameterTexts.Create("Protection", "PlcProtectionAccessLevel", raw) with { Value = PlainTextGaps.Mark };
            List<HardwareParameter> settings = mode is null ? [] : [ParameterTexts.Create("Access control", "PlcAccessControlConfiguration", mode)];
            return UserAccessSettings.WithLevel(new HardwareModule { Parameters = [level] }, settings).Parameters[0].Value;
        }
        c.Eq("No access|Read access|Full access|No access", string.Join('|', WithAccess("3", "4"), WithAccess("3", "2"), WithAccess("2", "1"), WithAccess("4", "4")), "level beside the access control");
        c.Eq("Not used, the access control is switched off|" + PlainTextGaps.Mark + "|" + PlainTextGaps.Mark, string.Join('|', WithAccess("0", "4"), WithAccess(null, "4"), WithAccess("3", "9")), "no access control, no store, unknown level");
        c.Eq(PlainTextGaps.Mark + "|" + PlainTextGaps.Mark, Level(0, second) + "|" + Level(9, second), "unknown levels are marked");
        c.Done();
    }

    [Test]
    public static void TextsOfNumbers()
    {
        var c = new Check("texts of numbers");
        c.Eq("1|0", ParameterTexts.Create("Output 0", "SubstituteValue", "True").Value + "|" + ParameterTexts.Create("Output 0", "SubstituteValue", "False").Value, "substitute value of a digital output");
        string Zone(int number) => ParameterTexts.Create("Time of day", "TimeOfDayLocalTimeZone", number.ToString(System.Globalization.CultureInfo.InvariantCulture)).Value;
        c.Eq("UTC+01:00, Central Europe (Berlin, Rome)", Zone(24), "time zone");
        string FromCpu(string zone, int minutes, string order)
        {
            var o = Object(Ids.CpuCommon);
            o.Attributes[Ids.TimeZone] = Struct((4062, Text(zone)), (3456, new PValue { Datatype = S7Datatype.Int, Scalar = (short)minutes }));
            var p = new List<HardwareParameter>();
            GeneralParameters.Decode(o, p, order);
            return p[0].Value;
        }
        c.Eq("UTC+01:00, Central Europe (Berlin, Rome)|UTC-03:30, Newfoundland (St. John's)", FromCpu("24", 60, "6ES7 511-1AK02-0AB0") + "|" + FromCpu("15", -210, "6ES7 511-1AK02-0AB0"), "zone and difference agree");
        c.Eq("UTC+00:00|UTC+01:00", FromCpu("17", 0, "6ES7 511-1AK02-0AB0") + "|" + FromCpu("24", 60, "6ES7 211-1AE40-0XB0"), "no region when they do not agree, none for an S7-1200");
        c.Eq("UTC+00:00, Coordinated universal time", Zone(78), "time zone without a region");
        c.Eq("UTC+00:00, British Isles and Portugal (London, Lisbon)", Zone(22), "time zone with a comma in the region");
        c.Eq(ParameterTexts.TimeZones.Count, ParameterTexts.TimeZones.Values.Distinct().Count(), "every time zone has a text of its own");
        c.Eq("Power of L1 to L3, total (16#FE)", ParameterTexts.Create("Energy meter", "ProcessDataVariant", "254").Value, "user data variant");
        // a text says what the setting does, not which internal number it has
        var number = new System.Text.RegularExpressions.Regex(@"\b(zone|type|mode|code|kind|variant|option|profile|setting|value|number) (?<n>\d+)\)?$", System.Text.RegularExpressions.RegexOptions.IgnoreCase);
        c.Eq("", string.Join('|', ParameterTexts.NumberTexts().Where(t => number.Match(t.Text) is { Success: true } m && m.Groups["n"].Value == t.Number.ToString(System.Globalization.CultureInfo.InvariantCulture)
            || t.Text.Trim() == "" || t.Text.StartsWith("Value", StringComparison.Ordinal) && t.Text.EndsWith('X')).Select(t => $"{t.Id} {t.Number} {t.Text}")), "no internal number as text");
        c.Done();
    }

    [Test]
    public static void Interrupts()
    {
        var c = new Check("hardware interrupts of a module");
        PObject Interrupt(string name, uint channel, uint kind, uint priority) => Object(Ids.HardwareInterrupt, (Ids.Name, Text(name)),
            (Ids.InterruptChannel, Number(channel)), (Ids.InterruptKind, Number(kind)), (Ids.InterruptPriority, Number(priority)));
        string Decode(string order, params PObject[] interrupts)
        {
            var o = Object(Ids.IoSubmodule);
            o.Children.AddRange(interrupts);
            var p = new List<HardwareParameter>();
            HardwareInterrupts.Decode(o, order, p);
            return string.Join('|', p.Select(x => $"{x.Group}.{(x.Id.Length > 0 ? x.Id : x.Name)}={x.Value}"));
        }
        c.Eq("Input 2.HardwareInterruptHighLimit1Active=Enabled|Input 2.HardwareInterruptHighLimit1EventName=Upper_1|Input 2.HardwareInterruptHighLimit1Priority=16",
            Decode("6ES7 531-0AA00-0AA0", Interrupt("Upper_1", 2, 4, 16)), "analog module");
        c.Eq("Channel 0.HardwareInterruptUnderflowActive=Enabled|Channel 0.HardwareInterruptUnderflowEventName=Low|Channel 0.HardwareInterruptUnderflowPriority=3",
            Decode("6ES7 550-0AA00-0AA0", Interrupt("Low", 0, 4, 3)), "the same kind in a counter module");
        c.Eq("Input 1.Hardware interrupt, kind 12=Event_1, priority 5", Decode("6ES7 531-0AA00-0AA0", Interrupt("Event_1", 1, 12, 5)), "unknown kind");
        c.Done();
    }

    [Test]
    public static void ConnectionsAndRoutes()
    {
        var c = new Check("connections and routes");
        var cpu = Object(Ids.Cpu, (Ids.Name, Text("PLC_1")));
        cpu.Children.AddRange([Part(Ids.CpuSubmodule, "PLC_1", 1, 1, 49), Net(0x40, 0x8000, "1234 0000 0001", "C0000201"), Part(Ids.Port, "Port_1", 1, 0x8001, 65)]);
        var cp = Object(Ids.CommunicationProcessor, (Ids.Name, Text("CP_1")));
        cp.Children.Add(Part(Ids.CpSubmodule, "CP_1", 2, 1, 270));
        var station = Object(Ids.CentralDevice);
        station.Children.AddRange([cpu, cp]);
        var subnet = Object(Ids.Subnet, (Ids.Name, Text("PN/IE_1")));
        subnet.RelationId = 0x900;
        var root = Object(Ids.Station);
        root.Children.AddRange([station, subnet]);

        var s7 = Connection(Ids.S7Address, "S7_1", 0x100, 3, (Ids.PartnerAddress, Address(3, "C0000202")), (Ids.LocalTsap, Blob("1001")), (Ids.PartnerTsap, Blob("1002")));
        s7.Children.Add(Object(Ids.AssociationEnd));
        var routed = Connection(Ids.S7Address, "S7_2", 0x101, 3, (Ids.PartnerAddress, Address(3, "CB007103")), (Ids.LocalAddress, Address(3, "C0000202")), (Ids.PartnerSubnet, Blob("1234 0000 0003")));
        routed.Children.Add(Object(Ids.AssociationEnd));
        var list = Object(0);
        list.Children.AddRange([s7, routed, Connection(Ids.S7Address, "ISO_1", 0x102, 3), Connection(Ids.IpAddress, "TCP_1", 0x103, 1, (Ids.LocalPort, Number(2000))),
            Connection(Ids.IpAddress, "UDP_1", 0x104, 2), Gateway("FDL_1", "0200 0212 0000000C 0107010515000000 0B0A0902"),
            Gateway("ISO_1", "0200 0213 00000064 0103010816010000 0200000000 02 0200000000 01" + "0005" + Convert.ToHexString("ISO-2"u8) + new string('0', 54)
                + "0005" + Convert.ToHexString("ISO-1"u8) + new string('0', 54) + "0005000A0005001E000A0000"), Gateway("X_1", "0200 0299 00000000")]);
        var table = Object(Ids.RoutingTable, (Ids.Name, Text("RoutingTable PLC_1")), (Ids.RoutingData, Blob("110000EA01000000" +
            "0E0A0809 123400000001 03030100" + "120B0805 123400000002 03080200 03030000" + "140B0805 123400000003 0608C0000202 03030100" + "120B0805 123400000004 03080400 03030300")));

        var hw = HardwareReader.Read([root], [list], [table]);
        c.Eq("1234-1 1 X1", $"{hw.Subnets.Single().SubnetId} {hw.Subnets.Single().Interface}", "subnet by the relation of the interface");
        c.Eq("S7 connection|S7 connection|ISO-on-TCP connection|TCP connection|UDP connection|FDL connection|ISO connection|Connection of a communication processor (type 0x0299)", string.Join("|", hw.Connections.Select(x => x.Kind)), "types");
        c.Eq("256 1 X1 192.0.2.1 10.01 192.0.2.2 10.02", Line(hw.Connections[0]), "S7 connection");
        c.Eq("203.0.113.3 1234-3 192.0.2.2", $"{hw.Connections[1].PartnerAddress} {hw.Connections[1].PartnerSubnetId} {hw.Connections[1].Gateway}", "partner in another subnet");
        c.Eq("192.0.2.1", hw.Connections[1].LocalAddress, "local address of the routed connection");
        c.Eq("2000", hw.Connections[3].LocalPort, "port");
        c.Eq("261 1 X1 10 2 11 9", Line(hw.Connections[5]), "FDL connection");
        c.Eq("261 1 X1 02-00-00-00-00-01 ISO-1 02-00-00-00-00-02 ISO-2", Line(hw.Connections[6]), "ISO connection");
        c.Eq("PLC_1 1234-1 PN/IE_1 X1 |PLC_1 1234-2  backplane bus CP_1|PLC_1 1234-3  X1 192.0.2.2|PLC_1 1234-4  X3 4",
            string.Join("|", hw.Routes.Select(r => $"{r.Module} {r.SubnetId} {r.Subnet} {r.Interface} {r.Gateway}")), "direct, over the backplane bus, over IP, over PROFIBUS");
        c.Done();

        static string Line(HardwareConnection x) => $"{x.LocalId} {x.LocalInterface} {x.LocalAddress} {x.LocalPort} {x.PartnerAddress} {x.PartnerPort}";

        static PValue Address(int type, string hex) => Struct((Ids.AddressType, Number(type)), (Ids.AddressBytes, Blob(hex)));

        static PObject Net(uint relation, int subSlot, string subnet, string ip)
        {
            var o = Part(Ids.Interface, "PROFINET interface_1", 1, subSlot, 64);
            o.RelationId = relation;
            o.Relations[Ids.SubnetOfInterface] = 0x900;
            o.Attributes[Ids.SubnetId] = Blob(subnet);
            o.Children.Add(Object(Ids.NetworkParameters, (Ids.NetworkSettings, Sparse((1, H.Bytes("3000 0010 0100 0000" + ip + "FFFFFF00" + ip))))));
            return o;
        }

        static PObject Gateway(string name, string parameters)
        {
            var o = Object(Ids.GatewayConnection, (Ids.Name, Text(name)), (Ids.LocalId, Number(261)));
            o.Children.Add(Object(Ids.GatewayAddress, (Ids.LocalInterface, Number(0x40)), (Ids.GatewayParameters, Blob(parameters))));
            return o;
        }

        static PObject Connection(uint kind, string name, int id, int transport, params (uint Id, PValue Value)[] attributes)
        {
            var o = Object(Ids.Connection, (Ids.Name, Text(name)), (Ids.LocalId, Number(id)), (Ids.ActivePartner, Number(1)));
            o.Children.Add(Object(kind, [(Ids.TransportType, Number(transport)), (Ids.LocalInterface, Number(0x40)), .. attributes]));
            return o;
        }
    }

    /// <summary>Characters of a start or end sequence of a serial module: a bit for each character that is checked, then the five characters.</summary>
    [Test]
    public static void CharacterSequences()
    {
        var c = new Check("character sequences");
        var layouts = ParameterLayouts.Read(new StringReader("M 6ES7 000-0SS00-0AA0/V1.0\nR 60 7 +\nK 00000000000000\nF Active 0 1 b\nF StartSequence1 8 48 c ?Active=True!False"));
        c.Eq("True|- 43 - - 51", Decode("80 12 0043000051"), "second and fifth character");
        c.Eq("True|00 01 02 03 FF", Decode("80 1F 00010203FF"), "all characters, also zero");
        c.Eq("False", Decode("00 12 0043000051"), "not shown when the sequence is not used");
        c.Done();

        string Decode(string hex)
        {
            var p = new List<HardwareParameter>();
            ParameterLayouts.Decode(layouts, "6ES7 000-0SS00-0AA0", "V1.0", [(60, H.Bytes(hex))], p);
            return string.Join('|', p.Select(x => x.RawValue));
        }
    }

    /// <summary>The certificate manager: source of the certificates, event before the expiry and the stores of the services.</summary>
    [Test]
    public static void CertificateManager()
    {
        var c = new Check("certificate manager");
        c.Eq("CertificateUsage=Provided at runtime CertificateExpirationEventActivated=Enabled RemainingCertificateLifetime=37%", Settings(37, "True"), "runtime with event");
        c.Eq("CertificateUsage=Configured in the project CertificateExpirationEventActivated=Disabled", Settings(0, "False"), "certificates of the project");
        c.Eq("", Settings(null, "True"), "CPU without the certificate manager");
        var web = Store(200, "WebServer", "urn:example:cpu/WebServer");
        var opcUa = Store(100, "OpcUaServer", "urn:example:cpu");
        c.Eq("Certificate store 100=OpcUaServer, application URI urn:example:cpu|Certificate store 200=WebServer, application URI urn:example:cpu/WebServer",
            Stores(new PObject { ClassId = 8614, Children = { web, opcUa } }), "stores by the number of the service");
        var unknown = Object(CertificateStores.StoreClass, (CertificateStores.Service, Number(300)), (CertificateStores.StoreName, Bytes("Other")), (CertificateStores.ApplicationUri, Sparse((1, [2, 0, 1, 0, 0]))));
        c.Eq($"Certificate store 300=Other, application URI {PlainTextGaps.Mark}", Stores(unknown), "form that is not known");
        c.Done();

        static string Settings(int? limit, string push)
        {
            var p = new List<HardwareParameter>();
            GeneralParameters.Decode(limit is { } l ? Object(Ids.CpuCommon, (Ids.CertificateExpiryLimit, Number(l))) : Object(Ids.CpuCommon), p, "6ES7 511-1CL03-0AB0");
            p.Add(ParameterTexts.Create("OPC UA server", "OpcUaServerGDSPushActive", push));
            var cpu = CertificateStores.WithUsage(new HardwareModule { Parameters = p });
            return string.Join(' ', cpu.Parameters.Where(x => x.Group == "Certificate manager").Select(x => $"{x.Id}={x.Value}{x.Unit}"));
        }

        static string Stores(PObject root) => string.Join('|', CertificateStores.Read([root]).Select(p => $"{p.Name}={p.Value}"));

        static PObject Store(int service, string name, string uri) => Object(CertificateStores.StoreClass, (CertificateStores.Service, Number(service)), (CertificateStores.StoreName, Bytes(name)),
            (CertificateStores.ApplicationUri, Sparse((1, [1, 0, (byte)(uri.Length + 2), 0, 0, 1, .. Encoding.ASCII.GetBytes(uri)]))));

        static PValue Bytes(string s) => new() { Datatype = S7Datatype.Blob, Scalar = Encoding.ASCII.GetBytes(s) };
    }

    /// <summary>The transfer of messages to a syslog server.</summary>
    [Test]
    public static void Syslog()
    {
        var c = new Check("syslog");
        var server = Object(SyslogSettings.ServerClass, (SyslogSettings.Server, Struct((SyslogSettings.Address, new() { Datatype = S7Datatype.Blob, Scalar = Encoding.ASCII.GetBytes("192.0.2.55") }),
            (SyslogSettings.Port, Number(1514)), (SyslogSettings.Transport, Number(1)))));
        c.Eq("SyslogActive=Enabled SyslogServerAddress=192.0.2.55 SyslogServerPort=1514 SyslogTransport=UDP", Read(1, server), "transfer switched on");
        var tls = Object(SyslogSettings.ServerClass, (SyslogSettings.Server, Struct((SyslogSettings.Address, new() { Datatype = S7Datatype.Blob, Scalar = Encoding.ASCII.GetBytes("192.0.2.55") }),
            (SyslogSettings.Port, Number(6514)), (SyslogSettings.Transport, Number(2)), (SyslogSettings.ClientCertificate, Number(2)),
            (SyslogSettings.TrustedCertificates, new() { Datatype = S7Datatype.UDInt, Items = [1u, 7u] }))));
        c.Eq("SyslogActive=Enabled SyslogServerAddress=192.0.2.55 SyslogServerPort=6514 SyslogTransport=TLS SyslogClientAuthentication=Enabled "
            + "SysLogClientCertificateId=Syslog SysLogTrustedCertificateIds=Server, Certificate 7", Read(1, tls), "certificates by name");
        var serverOnly = Object(SyslogSettings.ServerClass, (SyslogSettings.Server, Struct((SyslogSettings.Address, new() { Datatype = S7Datatype.Blob, Scalar = Encoding.ASCII.GetBytes("192.0.2.55") }),
            (SyslogSettings.Port, Number(6514)), (SyslogSettings.Transport, Number(2)), (SyslogSettings.ClientCertificate, Number(0)))));
        c.Eq("SyslogActive=Enabled SyslogServerAddress=192.0.2.55 SyslogServerPort=6514 SyslogTransport=TLS SyslogClientAuthentication=Disabled SysLogTrustedCertificateIds=None",
            Read(1, serverOnly), "server authentication only");
        c.Eq("SyslogActive=Disabled", Read(0), "transfer switched off");
        c.Eq(0, SyslogSettings.Read([Object(8520)]).Count, "CPU without the setting");
        c.Done();

        static string Read(int active, params PObject[] servers) =>
            string.Join(' ', SyslogSettings.Read([Container(active, servers)], [Certificate(1, "Server"), Certificate(2, "Syslog")]).Select(p => $"{p.Id}={p.Value}"));

        static PObject Container(int active, params PObject[] servers)
        {
            var o = Object(8520, (SyslogSettings.Active, Number(active)));
            o.Children.AddRange(servers);
            return o;
        }

        static PObject Certificate(int number, string name) => Object(4713, (SyslogSettings.CertificateName, Text(name)), (SyslogSettings.CertificateNumber, Number(number)));
    }

    /// <summary>The certificates the CPU holds.</summary>
    [Test]
    public static void StoredCertificates()
    {
        var c = new Check("certificates of the CPU");
        using var key = System.Security.Cryptography.ECDsa.Create(System.Security.Cryptography.ECCurve.NamedCurves.nistP256);
        using var certificate = new System.Security.Cryptography.X509Certificates.CertificateRequest("CN=PLC-1/Test-1", key, System.Security.Cryptography.HashAlgorithmName.SHA256)
            .CreateSelfSigned(new DateTimeOffset(2020, 1, 1, 0, 0, 0, TimeSpan.Zero), new DateTimeOffset(2030, 1, 2, 3, 4, 0, TimeSpan.Zero));
        byte[] encoded = [1, 0, 2, 0xE2, .. Encoding.ASCII.GetBytes(certificate.ExportCertificatePem() + "\r\n")];
        var store = Object(4710);
        store.Children.AddRange([Stored(12, "Unreadable", [1, 0, 0, 0]), Stored(3, "Test", encoded)]);
        c.Eq("Certificate 3=PLC-1/Test-1, valid until 2030-01-02 03:04 UTC|Certificate 12=Unreadable, validity not in plain text",
            string.Join('|', SyslogSettings.Certificates([store]).Select(p => $"{p.Name}={p.Value}")), "name and end of the validity, by number");
        c.Eq(0, SyslogSettings.Certificates([]).Count, "CPU without a store");
        c.Done();

        static PObject Stored(int number, string name, byte[] encoded) => Object(4713, (SyslogSettings.CertificateName, Text(name)), (SyslogSettings.CertificateNumber, Number(number)),
            (SyslogSettings.CertificateEncoded, new() { Datatype = S7Datatype.Blob, Scalar = encoded }));
    }

    /// <summary>The access control of a CPU: kind, lock of accounts, users and roles.</summary>
    [Test]
    public static void AccessControl()
    {
        var c = new Check("access control");
        byte[] user = [1, 2, 3], role = [4, 5, 6], other = [7, 8, 9];
        const long Minute = 60_000_000_000;
        var u = Object(UserAccessSettings.UserClass, (UserAccessSettings.Name, Text("Operator")), (UserAccessSettings.Key, Blob(user)), (UserAccessSettings.SessionTimeActive, Number(1)), (UserAccessSettings.UserSessionTime, Number(17 * Minute)));
        var unlimited = Object(UserAccessSettings.UserClass, (UserAccessSettings.Name, Text("Service")), (UserAccessSettings.Key, Blob(other)), (UserAccessSettings.SessionTimeActive, Number(1)), (UserAccessSettings.UserSessionTime, Number(0)));
        var r = Object(UserAccessSettings.RoleClass, (UserAccessSettings.Name, Text("Access")), (UserAccessSettings.Key, Blob(role)), (UserAccessSettings.RoleSessionTime, Number(25 * Minute)),
            (UserAccessSettings.Rights, new() { Datatype = S7Datatype.UDInt, Items = [9999u, 2u] }));
        var link = Object(UserAccessSettings.AssociationClass, (UserAccessSettings.UserKey, Blob(user)), (UserAccessSettings.RoleKeys, new() { Datatype = S7Datatype.Blob, Items = [role] }));

        c.Eq("Access control=By users and roles|Lock an account after failed logins=Enabled|Failed logins until the lock=5|Time in which failed logins are counted=3|Time of the lock=7|User Operator=roles: Access|User Operator, session time=17 min"
            + "|User Service=roles: none|User Service, session time=Unlimited|Role Access=full access, right 9999 not in plain text|Role Access, session time=25 min",
            Settings(2, 420, u, unlimited, r, link), "users and roles");
        c.Eq("Access control=By access levels (procedure of older CPUs)|Lock an account after failed logins=Disabled", Settings(3, 0), "access levels, no lock");
        c.Eq("Access control=Disabled", Settings(0, 0), "switched off");
        const string UnknownLock = "Access control=By access levels (procedure of older CPUs)|Lock of an account=not in plain text";
        c.Eq(UnknownLock, Store([(UserAccessSettings.Mode, Number(3)), (UserAccessSettings.AccountLock, Blob([0, 2, 0, 0, 0, 0, 0, 5, 0, 0, 0, 180, 0, 0, 1, 164]))]), "lock of another version");
        c.Eq(UnknownLock, Store([(UserAccessSettings.Mode, Number(3)), (UserAccessSettings.AccountLock, Blob([0, 1, 0, 0, 0, 0, 0, 5]))]), "lock too short");
        c.Eq(UnknownLock, Store([(UserAccessSettings.Mode, Number(3))]), "lock missing");
        c.Eq("Access control=By access levels (procedure of older CPUs)", Store([(UserAccessSettings.Mode, Number(3))], true), "an S7-1200 has no lock");
        c.Eq("Access control=not in plain text", Store([]), "kind missing");
        string Central(int mode, string data) => Store([(UserAccessSettings.Mode, Number(mode)), (UserAccessSettings.CentralServer, Blob(H.Bytes(data))), (UserAccessSettings.AccountLock, Blob([0, 1, 0, 0, .. new byte[12]]))]);
        const string Unlocked = "|Lock an account after failed logins=Disabled", Local = "Access control=By users and roles, local and central users|", Host = "756D632E6578616D706C652E6F7267", Id = "00112233445566778899AABBCCDDEEFF00112233";
        c.Eq(Local + "Server of the central user management=https://umc.example.org/umc|Check of this server=By the server ID|ID of this server=" + Id + Unlocked,
            Central(6, "00010001000101BB0000000F00040014" + Host + "2F756D63" + Id + "00"), "central users, checked by the server ID");
        c.Eq(Local + "Server of the central user management=https://192.0.2.9:4002/|Check of this server=By the server ID|ID of this server=" + Id + Unlocked,
            Central(6, "0001000100010FA20000000900010014" + "3139322E302E322E39" + "2F" + Id + "0000"), "another port");
        c.Eq(Local + "Server of the central user management=https://umc.example.org/umc|Check of this server=By certificates|Trusted certificates of this server=Certificate 1" + Unlocked,
            Central(6, "00010001000101BB0001000F00040000" + "00000001" + Host + "2F756D63" + "00"), "central users, checked by a certificate");
        c.Eq(string.Concat(Enumerable.Repeat(Local + "Server of the central user management=not in plain text" + Unlocked + ";", 3)),
            string.Concat(new[] { "", "00020001000101BB0000000F00040014" + Host + "2F756D63" + Id + "00", "00010001000101BB0000000F00040014" + Host }.Select(d => Central(6, d) + ";")), "missing, another version, too short");
        c.Eq(0, UserAccessSettings.Read([Object(4717)]).Count, "CPU without the store");
        c.Eq("Access control: Not delivered by the CPU, nor are its certificates; not in plain text", string.Join('|', UserAccessSettings.Read([Object(4717, (UserAccessSettings.HasStore, Number(0)))])), "store not delivered");
        c.True(!UserAccessSettings.Attributes.Any(a => a is 8525 or 8527), "the credentials are not requested");
        c.Done();

        static PValue Blob(byte[] data) => new() { Datatype = S7Datatype.Blob, Scalar = data };

        static string Store((uint, PValue)[] attributes, bool compact = false)
        {
            var root = Object(4717);
            root.Children.Add(Object(UserAccessSettings.StoreClass, attributes));
            return string.Join('|', UserAccessSettings.Read([root], compact).Select(p => $"{p.Name}={p.Value}"));
        }

        static string Settings(int mode, int seconds, params PObject[] children)
        {
            var store = Object(UserAccessSettings.StoreClass, (UserAccessSettings.Mode, Number(mode)),
                (UserAccessSettings.AccountLock, Blob([0, 1, 0, 0, 0, 0, 0, (byte)(seconds == 0 ? 0 : 5), 0, 0, 0, 180, 0, 0, (byte)(seconds >> 8), (byte)seconds])));
            store.Children.AddRange(children);
            var root = Object(4717);
            root.Children.Add(store);
            return string.Join('|', UserAccessSettings.Read([root]).Select(p => $"{p.Name}={p.Value}"));
        }
    }

    /// <summary>The project languages in the texts of the CPU and the languages of web server and display they are used for.</summary>
    [Test]
    public static void LanguagesOfTheTexts()
    {
        var c = new Check("languages of the texts");
        var texts = Object(4672);
        texts.Children.AddRange([
            Object(4673, (TextLanguages.Language, Text("any"))),
            Object(4673, (TextLanguages.Language, Text("de-DE")), (TextLanguages.InterfaceLanguages, Texts("de", "es"))),
            Object(4673, (TextLanguages.Language, Text("en-US")), (TextLanguages.InterfaceLanguages, Texts("en"))),
            Object(4673, (TextLanguages.Language, Text("fr-FR"))),
        ]);
        var cpu = new HardwareModule { Submodules = [new() { Parameters = [new("Web server", "Web server", "Enabled", "", "WebserverActivate", "True")] }] };
        var modules = TextLanguages.WithCpuSettings(new HardwareConfiguration { Modules = [new HardwareModule(), cpu] }, TextLanguages.Read([texts])).Modules;
        c.Eq(0, modules[0].Parameters.Count, "nothing at another module");
        c.Eq("ProjectLanguage[de-DE]=de,es ProjectLanguage[en-US]=en ProjectLanguage[fr-FR]=", string.Join(' ', modules[1].Parameters.Select(p => $"{p.Id}={p.RawValue}")), "languages of the CPU");
        c.Eq("Used for web server and display in German, Spanish", modules[1].Parameters[0].Value, "text");
        c.Eq("Loaded, not used for web server and display", modules[1].Parameters[2].Value, "text of a language without use");
        c.Eq(0, TextLanguages.Read([]).Count, "CPU without texts");
        c.Done();

        static PValue Texts(params string[] items) =>
            new() { Datatype = S7Datatype.WString, SparseKeys = [.. items.Select((_, i) => (uint)i + 1)], Items = [.. items.Select(i => (object?)i)] };
    }

    /// <summary>A PROFIBUS module as DP slave and the groups for SYNC and FREEZE of a DP master.</summary>
    [Test]
    public static void ProfibusModuleAsSlave()
    {
        var c = new Check("PROFIBUS module as DP slave");
        var (parameters, records) = NetworkRecords.Device(
        [
            (0x2106, H.Bytes("210500080100 0000 81AC 81AC")),
            (0x2301, H.Bytes("230000100100 0000 48A0 0058 40F0 0000 0100 0000")),
            (0x2302, H.Bytes("230100060100 0000 0100")),
            (0x2303, H.Bytes("2302000E0100 0000 38 02 03 0B 81AC 00 C0 60 00")),
            (0x2304, H.Bytes("230300080100 0000 40 47 80 83")),
            (0x2305, H.Bytes("230400240100 0000 3E3D3C3B3A3938373500 00 81AC 0000 6458 04 10 58 02 08 0000000000 01 00000000")),
            (0x2307, H.Bytes("2306000B0100 0000 0000 05 00000000")),
            (0x2308, H.Bytes("230700080100 0000 00000000")),
        ]);
        c.Eq("", string.Join(",", records.Where(r => r.State != HardwareRecordState.Decoded).Select(r => r.Number.ToString("X"))), "records that are not decoded");
        c.Eq("Watchdog=enabled|Watchdog time=60|SYNC mode=enabled|FREEZE mode=enabled", string.Join('|', parameters.Take(4).Select(p => $"{p.Name}={p.Value}")), "parameter assignment");
        c.Eq("5", parameters.Single(p => p.Id == "DpProtocolMode").RawValue, "DPV1");
        c.True(NetworkRecords.Device([(0x2106, H.Bytes("210500080100 0000 81AC 81AD"))]).Records[0].State == HardwareRecordState.Raw, "different ident numbers");

        var settings = new List<HardwareParameter>();
        c.True(SettingRecords.Decode(0x2100, H.Bytes("210000080100 0000 0029 01 00"), true, settings), "station with an address from the program");
        c.True(SettingRecords.Decode(0x2100, H.Bytes("210000080100 0000 0029 00 00"), true, settings), "station with an address from the project");
        c.True(!SettingRecords.Decode(0x2100, H.Bytes("210000080100 0000 0029 02 00"), true, settings), "another origin");
        c.True(SettingRecords.Decode(0x2107, H.Bytes("2107000A0100 0000 02 04 01 0A 18 3F"), true, settings), "reserved access points");
        c.True(!SettingRecords.Decode(0x2107, H.Bytes("2107000A0100 0000 02 05 01 0A 18 3F"), true, settings), "wrong number of access points");
        c.Eq("PbAddressFromProgram=True|ReservedLsaps=1,10,24,63", string.Join('|', settings.Select(p => $"{p.Id}={p.RawValue}")), "settings of the module");

        settings.Clear();
        SettingRecords.OwnSlave(Interface("2;#808=\"1\""), settings);
        SettingRecords.OwnSlave(Interface("2;#808=\"0\""), settings);
        SettingRecords.OwnSlave(Interface("2;#809=\"1\""), settings);
        c.Eq("True False", string.Join(' ', settings.Select(p => p.RawValue)), "routing over the slave");
        settings.Clear();
        SettingRecords.Groups(Interface("2;#11=\"253\"#12=\"0\"#41=\"note\"#42=\"\""), settings);
        c.Eq("Groups with SYNC=none|Groups with FREEZE=1, 3, 4, 5, 6, 7, 8|Comment of SYNC/FREEZE group 3=note", string.Join('|', settings.Select(p => $"{p.Name}={p.Value}")), "groups");
        c.Done();

        static PObject Interface(string properties) =>
            Object(Ids.Interface, (Ids.SubmoduleProperties, new PValue { Datatype = S7Datatype.Blob, Scalar = Encoding.UTF8.GetBytes(properties) }));
    }

    [Test]
    public static void PositionsOfAnS71200()
    {
        var c = new Check("positions of the modules of an S7-1200");
        string Read(string cpuType, bool withPosition)
        {
            PObject Onboard(uint classId, string name, int subSlot, string type, string record, string orderNumber = "")
            {
                var o = Part(classId, name, 1, subSlot, 256 + subSlot, orderNumber);
                o.Attributes[Ids.TypeName] = Text(type);
                o.Attributes[Ids.Records] = Sparse((129, H.Bytes(record)));
                return o;
            }
            var cpu = Object(Ids.Cpu, (Ids.Name, Text("PLC_1")));
            cpu.Children.AddRange([Part(Ids.CpuSubmodule, "PLC_1", 1, 0, 49, cpuType), Part(Ids.Interface, "PROFINET interface_1", 1, 0x8000, 64), Part(Ids.Port, "Port_1", 1, 0x8001, 65),
                Onboard(Ids.OnboardIo, "AI 2_1", 2, "", "001A" + new string('0', 104)), Onboard(Ids.OnboardIo, "DI 6/DQ 4_1", 1, "", "0002" + "0083 0004 0000 0040 0006 0006 0002 0030 00B0 0020 0030".Replace(" ", "")),
                Onboard(Ids.OnboardIo, "DI 2_1", 3, "", "0002 0002 0003", "6ES7 223-0BD30-0XB0 "),
                Onboard(Ids.OnboardTechnology, "HSC_1", 16, "HSC", "2128 0001"), Onboard(Ids.OnboardTechnology, "HSC_2", 17, "HSC", "2128 0001"),
                Onboard(Ids.OnboardTechnology, "Pulse_1", 32, "Pulse generator (PTO/PWM)", "110A 0000")]);
            var station = Object(Ids.CentralDevice, (Ids.Name, Text("Station_1")));
            station.Children.AddRange([cpu, Module("DI_2", Part(Ids.IoSubmodule, "DI_2", 2, 1, 270, "6ES7 221-1BF32-0XB0 ")), Module("CM_1", Part(Ids.IoSubmodule, "CM_1", 101, 1, 271, "6ES7 241-1CH32-0XB0 ")),
                Module("DQ_3", Part(Ids.IoSubmodule, "DQ_3", 3, 1, 272, "6ES7 222-1BF32-0XB0 "))]);
            if (!withPosition) Strip(station);
            var root = Object(Ids.Station);
            root.Children.Add(station);
            var modules = HardwareReader.Read([root], [], []).Modules;
            return string.Join('|', modules.Select(m => $"{m.Name} {m.Position}{string.Concat(m.Submodules.Select(x => $", {x.Name} {x.Position}"))}"));
        }

        const string S71200 = "6ES7 214-1AG40-0XB0 ";
        string online = Read(S71200, true);
        c.True(online.Contains("DQ_3 3") && online.Contains("CM_1 101") && online.Contains("HSC_2"), "positions from the CPU");
        c.Eq(online, Read(S71200, false), "positions from the order of the modules");
        c.True(online != Read("6ES7 516-3AN02-0AB0 ", false), "no other CPU gets positions");
        c.Done();

        static void Strip(PObject o)
        {
            o.Attributes.Remove(Ids.Position);
            foreach (var child in o.Children) Strip(child);
        }
    }

    [Test]
    public static void InputsAndOutputsOfAnS71200()
    {
        var c = new Check("inputs, outputs, counters and pulse generators of an S7-1200");
        string Read(string type, string version, string record, string expected)
        {
            var shown = new List<HardwareParameter>();
            var state = ParameterLayouts.Decode(type, version, [(128, H.Bytes(record))], shown, null, []);
            c.Eq(expected, state[0].State.ToString(), $"{type} {record}");
            return string.Join('|', shown.Select(p => $"{p.Group} {p.Name}={p.Value}{(p.Unit.Length > 0 ? " " + p.Unit : "")}"));
        }

        string io = Read("onboard S7-1200", "V4.7", "0002 0000 0083 0048 0006 0001 000A 0002 0030 00B0 0020 0030", "Decoded");
        foreach (string text in new[] { "Input 0 Input delay=0.05 ms", "Input 1 Input delay=0.4 \u00B5s", "Input 2 Input delay=10 ms", "Input 2 Pulse catch=Enabled", "Input 5 Input delay=20 ms", "Input 5 Pulse catch=Disabled", "Output 2 Reaction to CPU STOP=Last value is kept" })
            c.True(io.Contains(text), text);
        c.True(Read("6ES7 221-1BF32-0XB0", "V2.0", "0002 0002 0003 0004 0005 0006 0007 0009 0006", "Decoded").Contains("Input 6 Input delay=12.8 ms"), "digital input module");

        const string Values = "0000000A 00000014 0000001E 000003E8 FFFFFC18";
        string counter = Read("onboard HSC", "V4.7", $"2128 0051 {Values} 1002 2003 E004 D005 C006 8007 0014 28 000000", "Decoded");
        foreach (string text in new[] { "Type of counting=Count", "Initial counting direction=Down", "Initial counter value=10", "Initial reference value 1=20", "Initial reference value 2=30", "Initial high limit=1000", "Initial low limit=-1000",
            "Input of the pulses=Input 2", "Input of the direction=Input 3", "Synchronization input=Low level", "Input for the gate=Input 5", "Capture input=Both edges", "Output pulse at=Underflow", "Output for the pulse=Output 7",
            "Cycle time of the output pulse=20 ms", "Width of the output pulse=40 %" })
            c.True(counter.Contains(text), text);
        string phases = Read("onboard HSC", "V4.7", $"2128 0043 {Values} 7006 8007 0000 0000 0000 0000 000A 32 000000", "Decoded");
        c.True(phases.Contains("Evaluation=Fourfold") && phases.Contains("Input of phase B=Input 7") && !phases.Contains("Input of the direction"), "two phases");
        string frequency = Read("onboard HSC", "V4.7", $"2128 0069 {Values} 1000 0000 0000 0000 0000 0000 000A 32 000000", "Decoded");
        c.True(frequency.Contains("Type of counting=Frequency") && frequency.Contains("Measuring period=0.1 s") && !frequency.Contains("Initial counter value"), "frequency");
        c.True(!Read("onboard HSC", "V4.7", $"2128 0001 {Values} 0000 0000 0000 0000 0000 0000 000A 32 000000", "Decoded").Contains("Initial"), "counter that is off");
        Read("onboard HSC", "V4.7", $"2128 0041 {Values} 1020 0000 0000 0000 0000 0000 000A 32 000000", "Partly");

        const string Generator = "onboard Pulse_generator_(PTO/PWM)";
        string pulse = Read(Generator, "V4.7", "110A 0085 000001F4 01C8 0002", "Decoded");
        c.True(pulse.Contains("Format of the pulse duration=Ten-thousandths") && pulse.Contains("Cycle time=0.5 ms") && pulse.Contains("Initial pulse duration=456") && pulse.Contains("Pulse output=Output 2"), "pulse width modulation");
        c.True(Read(Generator, "V4.7", "110A 00C2 000001F4 01C8 0000", "Decoded").Contains("Cycle time=500 ms"), "time base of milliseconds");
        c.True(Read(Generator, "V4.7", "1006 0080 0004 0005", "Decoded").Contains("Direction output=Output 5"), "pulse train");
        c.Done();
    }

    // ---- objects ---------------------------------------------------------------------------------

    static string? Value(HardwareModule m, string id) => m.Parameters.FirstOrDefault(p => p.Id == id)?.RawValue;

    static PObject Object(uint classId, params (uint Id, PValue Value)[] attributes)
    {
        var o = new PObject { ClassId = classId };
        foreach (var (id, value) in attributes) o.Attributes[id] = value;
        return o;
    }

    static PObject Module(string name, params PObject[] parts)
    {
        var o = Object(Ids.Module, (Ids.Name, Text(name)));
        o.Children.AddRange(parts);
        return o;
    }

    static PObject Part(uint classId, string name, int slot, int subSlot, int hardwareId, string orderNumber = "")
    {
        var o = Object(classId, (Ids.Name, Text(name)), (Ids.Position, Place(slot, subSlot)), (Ids.HardwareId, Number(hardwareId)));
        if (orderNumber.Length > 0)
        {
            // identification: block header, version, vendor, order number (20), serial number (16), hardware version, V 2.9.0
            byte[] b = [.. H.Bytes("0020 0038 0100 002A"), .. Encoding.ASCII.GetBytes(orderNumber), .. new byte[18], (byte)'V', 2, 9, 0];
            o.Attributes[Ids.Identification] = new PValue { Datatype = S7Datatype.Blob, Scalar = b };
        }
        return o;
    }

    static PValue Place(int slot, int subSlot) => Struct((Ids.PositionSlot, Number(slot)), (Ids.PositionSubSlot, Number(subSlot)));

    static PValue Text(string s) => new() { Datatype = S7Datatype.WString, Scalar = s };

    static PValue Number(long n) => new() { Datatype = S7Datatype.ULInt, Scalar = (ulong)n };

    static PValue Blob(string hex) => new() { Datatype = S7Datatype.Blob, Scalar = H.Bytes(hex) };

    static PValue Struct(params (uint Id, PValue Value)[] members) => new() { Datatype = S7Datatype.Struct, Members = members.ToDictionary(m => m.Id, m => m.Value) };

    static PValue Sparse(params (uint Key, byte[] Data)[] items) =>
        new() { Datatype = S7Datatype.Blob, SparseKeys = [.. items.Select(i => i.Key)], Items = [.. items.Select(i => (object?)i.Data)] };
}
