using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Threading.Channels;
using Llrp.Protocol;
using Llrp.Transport;
using Rfid.Core;
using Rfid.Readers.Llrp;
using Rfid.Service;

var tests = new (string Name, Action Run)[]
{
    ("Round trips a standard message", RoundTrip),
    ("Encodes the header in network byte order", EncodesKnownHeader),
    ("Rejects a truncated message", RejectsTruncatedMessage),
    ("Rejects non-zero reserved bits", RejectsReservedBits),
    ("Round trips TLV parameters", RoundTripsTlvParameters),
    ("Uses the standard LLRP 2.0 header value", UsesCorrectVersionTwoHeaderValue),
    ("Connects TCP transport through hostname resolution", ConnectsTcpTransportThroughHostnameResolution),
    ("Refreshes DNS candidates while connecting", RefreshesDnsCandidatesWhileConnecting),
    ("Builds a multicast DNS question for both address types", BuildsMdnsQuery),
    ("Reads addresses from a multicast DNS answer", ParsesMdnsAnswer),
    ("Ignores damaged multicast DNS packets", IgnoresDamagedMdnsPackets),
    ("Resolves a .local name over multicast DNS", ResolvesLocalNameOverMdns),
    ("Reports a .local name nobody answers for", MdnsLookupFailsWhenNobodyAnswers),
    ("Uses multicast DNS when the system cannot resolve a .local name", FallsBackToMdnsForLocalNames),
    ("Uses the system answer when multicast DNS is silent", UsesSystemAnswerWhileMdnsIsSilent),
    ("Leaves ordinary names to the system", LeavesOrdinaryNamesToTheSystem),
    ("Decodes Impinj GeneralDeviceCapabilities", DecodesImpinjGeneralDeviceCapabilities),
    ("Decodes regulatory RF capabilities", DecodesRegulatoryRfCapabilities),
    ("Decodes configured ROSpecs", DecodesConfiguredRoSpecs),
    ("Decodes antenna properties", DecodesAntennaProperties),
    ("Negotiates and discovers reader capabilities", NegotiatesAndDiscoversCapabilities),
    ("Falls back for LLRP 1.0.1 readers", FallsBackForLegacyReaders),
    ("Runs inventory and decodes tag reports", RunsInventoryAndDecodesTagReports),
    ("Encodes an eight-antenna inventory", EncodesEightAntennaInventory),
    ("Encodes only advertised RF transmitter settings", EncodesAdvertisedRfTransmitterSettings),
    ("Encodes mixed per-antenna power settings", EncodesMixedPerAntennaPowerSettings),
    ("Encodes only advertised Gen2 RF modes", EncodesAdvertisedGen2RfMode),
    ("Encodes Gen2 session and population controls", EncodesGen2SingulationControls),
    ("Encodes reader-side EPC prefix filters", EncodesEpcPrefixFilters),
    ("Stops and cleans timed inventory", StopsAndCleansTimedInventory),
    ("Runs a read-only TID access operation", RunsTidReadOperation),
    ("Stops active inventory when disposed", StopsActiveInventoryWhenDisposed),
    ("Traces every message as one JSON line", TracesEveryMessageAsOneJsonLine),
    ("Validates tag access plans", ValidatesAccessPlans),
    ("Encodes GPI start and stop triggers", EncodesGpiTriggers),
    ("Refuses a GPI trigger the plan or the reader cannot have", RefusesBadGpiTriggers),
    ("Waits for the input instead of starting a GPI-triggered ROSpec", GpiStartedRoSpecWaitsForTheEdge),
    ("Removes a ROSpec that an input ended", RemovesRoSpecEndedByInput),
    ("Keeps a ROSpec that an input ended when an input also starts it", KeepsRearmingRoSpec),
    ("Decodes the inputs and outputs", DecodesGpioState),
    ("Encodes an output write and the event spec", EncodesGpoAndEventSpec),
    ("Decodes GPI, ROSpec and AISpec events", DecodesReaderEvents),
    ("Reads and switches the inputs and outputs of a session", SessionReadsAndSwitchesGpio),
    ("Refuses an input or output the reader does not have", SessionRefusesMissingGpioPorts),
    ("Refuses changing a tag without the confirmation", RefusesUnconfirmedTagChanges),
    ("Keeps passwords out of errors and text", KeepsPasswordsOutOfText),
    ("Runs two tag operations in one AccessSpec", RunsTwoOperationsInOneAccessSpec),
    ("Leaves nothing behind when the reader refuses an AccessSpec", RefusedAccessSpecLeavesNothing),
    ("Deletes the AccessSpec when the report never comes", MissingAccessReportDeletesTheSpec),
    ("Encodes tag operations like the Pico reader's independent vectors", EncodesTagOperationsLikeThePicoVectors),
    ("Decodes the results of every kind of operation", DecodesAccessResults),
    ("Refuses damaged access results", RefusesDamagedAccessResults),
    ("Asks the reader for the AccessSpecID in tag reports", AsksForAccessSpecId),
    ("Does not trace the passwords of an AccessSpec", TraceHidesAccessPasswords),
    ("Encodes a periodic ROSpec start", EncodesPeriodicStart),
    ("Encodes AISpec stop triggers", EncodesAiSpecStopTriggers),
    ("Encodes report triggers", EncodesReportTriggers),
    ("Does not start a periodic ROSpec itself", DoesNotStartAPeriodicRoSpecItself),
    ("Cleans up a ROSpec that ended by its own trigger", CleansUpARoSpecThatEndedByItself)
};

var failures = new List<string>();
foreach (var test in tests)
{
    try
    {
        test.Run();
        Console.WriteLine($"PASS {test.Name}");
    }
    catch (Exception exception)
    {
        failures.Add($"FAIL {test.Name}: {exception.Message}");
    }
}

foreach (var failure in failures)
{
    Console.Error.WriteLine(failure);
}

return failures.Count == 0 ? 0 : 1;

static void RoundTrip()
{
    var original = new LlrpMessage(
        LlrpVersion.Version1_1,
        LlrpMessageType.GetReaderCapabilities,
        0x01020304,
        new byte[] { 0xAA, 0xBB, 0xCC });

    var decoded = LlrpMessageCodec.Decode(LlrpMessageCodec.Encode(original));
    Equal(original.Version, decoded.Version);
    Equal(original.Type, decoded.Type);
    Equal(original.MessageId, decoded.MessageId);
    True(original.Payload.Span.SequenceEqual(decoded.Payload.Span), "Payload did not round trip.");
}

static void EncodesKnownHeader()
{
    var message = new LlrpMessage(
        LlrpVersion.Version1_0_1,
        LlrpMessageType.GetReaderCapabilities,
        0x01020304,
        ReadOnlyMemory<byte>.Empty);
    var bytes = LlrpMessageCodec.Encode(message);
    var expected = new byte[] { 0x04, 0x01, 0, 0, 0, 10, 1, 2, 3, 4 };
    True(bytes.SequenceEqual(expected), $"Expected {Convert.ToHexString(expected)}, got {Convert.ToHexString(bytes)}.");
}

static void RejectsTruncatedMessage()
{
    Throws<LlrpProtocolException>(() => LlrpMessageCodec.Decode(new byte[9]));
}

static void RejectsReservedBits()
{
    var bytes = new byte[] { 0xE4, 0x01, 0, 0, 0, 10, 0, 0, 0, 1 };
    Throws<LlrpProtocolException>(() => LlrpMessageCodec.Decode(bytes));
}

static void RoundTripsTlvParameters()
{
    var original = new LlrpTlvParameter((ushort)LlrpParameterType.LlrpStatus, new byte[] { 0, 0, 0, 0 });
    var encoded = LlrpTlvParameterCodec.Encode(original);
    var decoded = LlrpTlvParameterCodec.DecodeMany(encoded);
    Equal(1, decoded.Count);
    Equal(original.Type, decoded[0].Type);
    True(original.Value.Span.SequenceEqual(decoded[0].Value.Span), "TLV value did not round trip.");
}

static void UsesCorrectVersionTwoHeaderValue()
{
    Equal((byte)3, (byte)LlrpVersion.Version2_0);
}

static void ConnectsTcpTransportThroughHostnameResolution()
{
    using var listener = new TcpListener(IPAddress.Loopback, 0);
    listener.Start();
    var port = ((IPEndPoint)listener.LocalEndpoint).Port;
    var connection = new TcpLlrpConnection(connectTimeout: TimeSpan.FromSeconds(2));
    try
    {
        connection.ConnectAsync("localhost", port).AsTask().GetAwaiter().GetResult();
        using var accepted = listener.AcceptTcpClientAsync()
            .WaitAsync(TimeSpan.FromSeconds(2)).GetAwaiter().GetResult();
        True(connection.IsConnected, "TCP transport did not report a connected state.");
    }
    finally
    {
        connection.DisposeAsync().AsTask().GetAwaiter().GetResult();
    }
}

static void RefreshesDnsCandidatesWhileConnecting()
{
    using var listener = new TcpListener(IPAddress.Loopback, 0);
    listener.Start();
    var port = ((IPEndPoint)listener.LocalEndpoint).Port;
    var resolver = new SequencedAddressResolver(
        [IPAddress.Parse("127.0.0.2")],
        [IPAddress.Loopback]);
    var connection = new TcpLlrpConnection(
        connectTimeout: TimeSpan.FromSeconds(3),
        addressResolver: resolver);
    try
    {
        connection.ConnectAsync("reader.local", port).AsTask().GetAwaiter().GetResult();
        using var accepted = listener.AcceptTcpClientAsync()
            .WaitAsync(TimeSpan.FromSeconds(2)).GetAwaiter().GetResult();
        True(connection.IsConnected, "TCP transport did not connect after DNS refresh.");
        True(resolver.CallCount >= 2, "The hostname was not resolved again after the stale address failed.");
    }
    finally
    {
        connection.DisposeAsync().AsTask().GetAwaiter().GetResult();
    }
}

static byte[] MdnsAnswer(string name, params (int Type, byte[] Data)[] records)
{
    var packet = new List<byte>();
    var header = new byte[12];
    BinaryPrimitives.WriteUInt16BigEndian(header.AsSpan(2), 0x8400);
    BinaryPrimitives.WriteUInt16BigEndian(header.AsSpan(4), 1);
    BinaryPrimitives.WriteUInt16BigEndian(header.AsSpan(6), (ushort)records.Length);
    packet.AddRange(header);
    var nameBytes = new List<byte>();
    foreach (var label in name.Split('.'))
    {
        nameBytes.Add((byte)label.Length);
        nameBytes.AddRange(Encoding.UTF8.GetBytes(label));
    }

    nameBytes.Add(0);
    packet.AddRange(nameBytes);
    packet.AddRange(new byte[] { 0, 1, 0, 1 }); // the question, echoed
    foreach (var (type, data) in records)
    {
        packet.AddRange(new byte[] { 0xC0, 12 }); // the name, by pointer to the question
        var fixedPart = new byte[10];
        BinaryPrimitives.WriteUInt16BigEndian(fixedPart.AsSpan(0), (ushort)type);
        BinaryPrimitives.WriteUInt16BigEndian(fixedPart.AsSpan(2), 0x8001);
        BinaryPrimitives.WriteUInt32BigEndian(fixedPart.AsSpan(4), 120);
        BinaryPrimitives.WriteUInt16BigEndian(fixedPart.AsSpan(8), (ushort)data.Length);
        packet.AddRange(fixedPart);
        packet.AddRange(data);
    }

    return [.. packet];
}

static void BuildsMdnsQuery()
{
    var queries = MdnsMessage.BuildQueries("Board0.LOCAL.");
    Equal(2, queries.Length);
    foreach (var packet in queries)
    {
        // One question per packet: the lwIP responder in the reader ignores a packet with two.
        Equal((ushort)1, BinaryPrimitives.ReadUInt16BigEndian(packet.AsSpan(4)));
    }

    var query = queries[0];
    Equal((ushort)0, BinaryPrimitives.ReadUInt16BigEndian(query.AsSpan(2)));
    var name = new byte[] { 6, (byte)'b', (byte)'o', (byte)'a', (byte)'r', (byte)'d', (byte)'0', 5, (byte)'l', (byte)'o', (byte)'c', (byte)'a', (byte)'l', 0 };
    True(query.AsSpan(12, name.Length).SequenceEqual(name), "The name was not written as lower-case labels.");
    Equal((ushort)1, BinaryPrimitives.ReadUInt16BigEndian(query.AsSpan(12 + name.Length)));
    Equal((ushort)0x8001, BinaryPrimitives.ReadUInt16BigEndian(query.AsSpan(14 + name.Length)));
    Equal((ushort)28, BinaryPrimitives.ReadUInt16BigEndian(queries[1].AsSpan(12 + name.Length)));
    Throws<ArgumentException>(() => MdnsMessage.BuildQueries("."));
    Throws<ArgumentException>(() => MdnsMessage.BuildQueries(new string('a', 64) + ".local"));
}

static void ParsesMdnsAnswer()
{
    var v6 = IPAddress.Parse("fe80::1234").GetAddressBytes();
    var packet = MdnsAnswer("board0.local", (1, [192, 168, 31, 22]), (28, v6));
    var addresses = MdnsMessage.ParseAddresses(packet, "BOARD0.local");
    Equal(2, addresses.Count);
    Equal(IPAddress.Parse("192.168.31.22"), addresses[0]);
    Equal(IPAddress.Parse("fe80::1234"), addresses[1]);
    Equal(0, MdnsMessage.ParseAddresses(packet, "other.local").Count);
}

static void IgnoresDamagedMdnsPackets()
{
    var packet = MdnsAnswer("board0.local", (1, [192, 168, 31, 22]));
    Equal(0, MdnsMessage.ParseAddresses(packet.AsSpan(0, 20), "board0.local").Count);
    Equal(0, MdnsMessage.ParseAddresses([], "board0.local").Count);
    var question = packet.ToArray();
    question[2] = 0; // no answer flag
    Equal(0, MdnsMessage.ParseAddresses(question, "board0.local").Count);
    var loop = packet.ToArray();
    loop[12] = 0xC0; // a name that points at itself
    loop[13] = 12;
    Equal(0, MdnsMessage.ParseAddresses(loop, "board0.local").Count);
    var noise = new byte[200];
    new Random(7).NextBytes(noise);
    noise[2] |= 0x80;
    _ = MdnsMessage.ParseAddresses(noise, "board0.local");
}

static void ResolvesLocalNameOverMdns()
{
    using var responder = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
    responder.Bind(new IPEndPoint(IPAddress.Loopback, 0));
    var responderEndpoint = (IPEndPoint)responder.LocalEndPoint!;
    var serving = Task.Run(async () =>
    {
        var buffer = new byte[2000];
        EndPoint from = new IPEndPoint(IPAddress.Any, 0);
        SocketReceiveFromResult received;
        do
        {
            received = await responder.ReceiveFromAsync(buffer, SocketFlags.None, from);
        }
        while (BinaryPrimitives.ReadUInt16BigEndian(buffer.AsSpan(4)) != 1); // like lwIP: one question or no answer
        // A real reader repeats the question and answers it.
        var answer = MdnsAnswer("board0.local", (1, [192, 168, 31, 22]),
            (28, IPAddress.Parse("fe80::abcd").GetAddressBytes()));
        await responder.SendToAsync(answer, SocketFlags.None, received.RemoteEndPoint);
    });
    var resolver = new MdnsAddressResolver(
        () => [new MdnsAddressResolver.Route(IPAddress.Loopback, responderEndpoint, 7)],
        TimeSpan.FromSeconds(3));
    var addresses = resolver.ResolveAsync("board0.local", CancellationToken.None).AsTask().GetAwaiter().GetResult();
    serving.GetAwaiter().GetResult();
    True(addresses.Contains(IPAddress.Parse("192.168.31.22")), "The IPv4 address was not returned.");
    True(addresses.Contains(new IPAddress(IPAddress.Parse("fe80::abcd").GetAddressBytes(), 7)),
        "The link-local address did not get the network card's scope.");
    // A second lookup is answered from memory: the responder is gone.
    var again = resolver.ResolveAsync("BOARD0.local", CancellationToken.None).AsTask().GetAwaiter().GetResult();
    Equal(addresses.Length, again.Length);
}

static void MdnsLookupFailsWhenNobodyAnswers()
{
    using var silent = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
    silent.Bind(new IPEndPoint(IPAddress.Loopback, 0));
    var resolver = new MdnsAddressResolver(
        () => [new MdnsAddressResolver.Route(IPAddress.Loopback, (IPEndPoint)silent.LocalEndPoint!, 0)],
        TimeSpan.FromMilliseconds(300));
    var exception = Throws<SocketException>(() =>
        resolver.ResolveAsync("nobody.local", CancellationToken.None).AsTask().GetAwaiter().GetResult());
    Equal(SocketError.HostNotFound, exception.SocketErrorCode);
}

static void FallsBackToMdnsForLocalNames()
{
    var system = new FakeResolver(_ => throw new SocketException((int)SocketError.HostNotFound));
    var multicast = new FakeResolver(_ => [IPAddress.Parse("192.168.31.22")]);
    var resolver = new LocalNameAwareAddressResolver(system, multicast);
    var addresses = resolver.ResolveAsync("board0.local", CancellationToken.None).AsTask().GetAwaiter().GetResult();
    Equal(IPAddress.Parse("192.168.31.22"), addresses.Single());

    var bothFail = new LocalNameAwareAddressResolver(system, new FakeResolver(_ => []));
    Throws<SocketException>(() =>
        bothFail.ResolveAsync("board0.local", CancellationToken.None).AsTask().GetAwaiter().GetResult());
}

static void UsesSystemAnswerWhileMdnsIsSilent()
{
    var system = new FakeResolver(_ => [IPAddress.Parse("10.0.0.5")]);
    var multicast = new FakeResolver(cancel =>
    {
        cancel.WaitHandle.WaitOne(TimeSpan.FromSeconds(10));
        cancel.ThrowIfCancellationRequested();
        return [];
    });
    var resolver = new LocalNameAwareAddressResolver(system, multicast);
    var started = DateTime.UtcNow;
    var addresses = resolver.ResolveAsync("reader.LOCAL", CancellationToken.None).AsTask().GetAwaiter().GetResult();
    Equal(IPAddress.Parse("10.0.0.5"), addresses.Single());
    True(DateTime.UtcNow - started < TimeSpan.FromSeconds(3), "The system answer waited for multicast DNS.");
}

static void LeavesOrdinaryNamesToTheSystem()
{
    var system = new FakeResolver(_ => [IPAddress.Parse("10.0.0.6")]);
    var multicast = new FakeResolver(_ => throw new InvalidOperationException("multicast DNS must not be asked"));
    var resolver = new LocalNameAwareAddressResolver(system, multicast);
    Equal(IPAddress.Parse("10.0.0.6"),
        resolver.ResolveAsync("reader.example.com", CancellationToken.None).AsTask().GetAwaiter().GetResult().Single());
    Equal(IPAddress.Parse("10.0.0.6"),
        resolver.ResolveAsync("192.168.1.2", CancellationToken.None).AsTask().GetAwaiter().GetResult().Single());
    True(LocalNameAwareAddressResolver.IsLocalName("Impinj-14-31-29.local"), ".local was not recognised.");
    True(!LocalNameAwareAddressResolver.IsLocalName("192.168.1.2"), "An address was taken for a name.");
    True(!LocalNameAwareAddressResolver.IsLocalName("locale.example.com"), "A look-alike was taken for .local.");
}

static void DecodesImpinjGeneralDeviceCapabilities()
{
    // Captured from an Impinj R700. The flags and reserved bits occupy two bytes.
    var generalValue = Convert.FromHexString(
        "000440000000651A001E889C001D" +
        "382E322E322B6769742E30633637643764612D6275696C642E32393137");
    var status = LlrpTlvParameterCodec.Encode(new LlrpTlvParameter(
        (ushort)LlrpParameterType.LlrpStatus,
        new byte[] { 0, 0, 0, 0 }));
    var general = LlrpTlvParameterCodec.Encode(new LlrpTlvParameter(
        (ushort)LlrpParameterType.GeneralDeviceCapabilities,
        generalValue));
    var llrpValue = new byte[19];
    llrpValue[0] = 0x10;
    var llrp = LlrpTlvParameterCodec.Encode(new LlrpTlvParameter(
        (ushort)LlrpParameterType.LlrpCapabilities,
        llrpValue));
    var payload = new byte[status.Length + general.Length + llrp.Length];
    status.CopyTo(payload, 0);
    general.CopyTo(payload, status.Length);
    llrp.CopyTo(payload, status.Length + general.Length);

    var capabilities = LlrpReaderCapabilitiesDecoder.Decode(new LlrpMessage(
        LlrpVersion.Version1_1,
        LlrpMessageType.GetReaderCapabilitiesResponse,
        1,
        payload));

    Equal((ushort)4, capabilities.MaximumAntennas);
    Equal((uint)25882, capabilities.ManufacturerEnterpriseNumber);
    Equal((uint)2001052, capabilities.ModelNumber);
    Equal("8.2.2+git.0c67d7da-build.2917", capabilities.FirmwareVersion);
    True(!capabilities.CanSetAntennaProperties, "Unexpected antenna-properties capability.");
    True(capabilities.HasUtcClock, "Expected UTC clock capability.");
    True(capabilities.CanDoTagInventoryStateAwareSingulation, "Expected state-aware singulation capability.");
}

static void DecodesRegulatoryRfCapabilities()
{
    var status = LlrpTlvParameterCodec.Encode(new LlrpTlvParameter(
        (ushort)LlrpParameterType.LlrpStatus,
        new byte[] { 0, 0, 0, 0 }));
    var generalValue = new byte[14];
    BinaryPrimitives.WriteUInt16BigEndian(generalValue, 8);
    var general = LlrpTlvParameterCodec.Encode(new LlrpTlvParameter(
        (ushort)LlrpParameterType.GeneralDeviceCapabilities,
        generalValue));

    var powerValue = new byte[4];
    BinaryPrimitives.WriteUInt16BigEndian(powerValue, 7);
    BinaryPrimitives.WriteInt16BigEndian(powerValue.AsSpan(2), 3025);
    var power = LlrpTlvParameterCodec.Encode(new LlrpTlvParameter(
        (ushort)LlrpParameterType.TransmitPowerLevelTableEntry,
        powerValue));
    var hopValue = new byte[12];
    hopValue[0] = 3;
    BinaryPrimitives.WriteUInt16BigEndian(hopValue.AsSpan(2), 2);
    BinaryPrimitives.WriteUInt32BigEndian(hopValue.AsSpan(4), 902_750);
    BinaryPrimitives.WriteUInt32BigEndian(hopValue.AsSpan(8), 903_250);
    var hop = LlrpTlvParameterCodec.Encode(new LlrpTlvParameter(
        (ushort)LlrpParameterType.FrequencyHopTable,
        hopValue));
    var frequencyValue = new byte[1 + hop.Length];
    frequencyValue[0] = 0x80;
    hop.CopyTo(frequencyValue, 1);
    var frequency = LlrpTlvParameterCodec.Encode(new LlrpTlvParameter(
        (ushort)LlrpParameterType.FrequencyInformation,
        frequencyValue));
    var modeValue = new byte[28];
    BinaryPrimitives.WriteUInt32BigEndian(modeValue, 1000);
    modeValue[4] = 0xC0; // DR 64/3 and EPC HAG conformance.
    modeValue[5] = 2; // Miller-4.
    modeValue[6] = 0; // PR-ASK.
    modeValue[7] = 3; // Dense-interrogator mask.
    BinaryPrimitives.WriteUInt32BigEndian(modeValue.AsSpan(8), 320_000);
    BinaryPrimitives.WriteUInt32BigEndian(modeValue.AsSpan(12), 1_500);
    BinaryPrimitives.WriteUInt32BigEndian(modeValue.AsSpan(16), 6_250);
    BinaryPrimitives.WriteUInt32BigEndian(modeValue.AsSpan(20), 25_000);
    BinaryPrimitives.WriteUInt32BigEndian(modeValue.AsSpan(24), 6_250);
    var modeEntry = LlrpTlvParameterCodec.Encode(new LlrpTlvParameter(
        (ushort)LlrpParameterType.UhfC1G2RfModeTableEntry,
        modeValue));
    var modeTable = LlrpTlvParameterCodec.Encode(new LlrpTlvParameter(
        (ushort)LlrpParameterType.UhfC1G2RfModeTable,
        modeEntry));
    var uhfValue = new byte[power.Length + frequency.Length + modeTable.Length];
    power.CopyTo(uhfValue, 0);
    frequency.CopyTo(uhfValue, power.Length);
    modeTable.CopyTo(uhfValue, power.Length + frequency.Length);
    var uhf = LlrpTlvParameterCodec.Encode(new LlrpTlvParameter(
        (ushort)LlrpParameterType.UhfBandCapabilities,
        uhfValue));
    var regulatoryValue = new byte[4 + uhf.Length];
    BinaryPrimitives.WriteUInt16BigEndian(regulatoryValue, 840);
    BinaryPrimitives.WriteUInt16BigEndian(regulatoryValue.AsSpan(2), 1);
    uhf.CopyTo(regulatoryValue, 4);
    var regulatory = LlrpTlvParameterCodec.Encode(new LlrpTlvParameter(
        (ushort)LlrpParameterType.RegulatoryCapabilities,
        regulatoryValue));
    var payload = status.Concat(general).Concat(regulatory).ToArray();

    var capabilities = LlrpReaderCapabilitiesDecoder.Decode(new LlrpMessage(
        LlrpVersion.Version1_1,
        LlrpMessageType.GetReaderCapabilitiesResponse,
        1,
        payload));

    True(capabilities.Regulatory is not null, "Regulatory capabilities were not populated.");
    Equal((ushort)840, capabilities.Regulatory!.CountryCode);
    True(capabilities.Regulatory.FrequencyHopping, "Expected a frequency-hopping reader.");
    Equal(1, capabilities.Regulatory.TransmitPowerLevels.Count);
    Equal((ushort)7, capabilities.Regulatory.TransmitPowerLevels[0].Index);
    Equal((short)3025, capabilities.Regulatory.TransmitPowerLevels[0].CentiDbm);
    Equal(30.25, capabilities.Regulatory.TransmitPowerLevels[0].Dbm);
    Equal((byte)3, capabilities.Regulatory.FrequencyHopTables[0].Id);
    Equal((uint)903_250, capabilities.Regulatory.FrequencyHopTables[0].FrequenciesKhz[1]);
    Equal(1, capabilities.Regulatory.RfModes.Count);
    var mode = capabilities.Regulatory.RfModes[0];
    Equal((uint)1000, mode.ModeIdentifier);
    Equal("64/3", mode.DivideRatio);
    True(mode.EpcHagConformance, "Expected EPC HAG conformance.");
    Equal("Miller-4", mode.Modulation);
    Equal("PR-ASK", mode.ForwardLinkModulation);
    Equal("Dense-interrogator", mode.SpectralMask);
    Equal((uint)320_000, mode.BackscatterDataRateBps);
    Equal((uint)1_500, mode.PieValue);
    Equal((uint)6_250, mode.MinimumTariNanoseconds);
    Equal((uint)25_000, mode.MaximumTariNanoseconds);
    Equal((uint)6_250, mode.TariStepNanoseconds);
}

static void DecodesConfiguredRoSpecs()
{
    var status = LlrpTlvParameterCodec.Encode(new LlrpTlvParameter(
        (ushort)LlrpParameterType.LlrpStatus,
        new byte[] { 0, 0, 0, 0 }));
    var roSpecValue = new byte[6];
    BinaryPrimitives.WriteUInt32BigEndian(roSpecValue, 42);
    roSpecValue[4] = 3;
    roSpecValue[5] = 1;
    var roSpec = LlrpTlvParameterCodec.Encode(new LlrpTlvParameter(
        (ushort)LlrpParameterType.RoSpec,
        roSpecValue));
    var payload = status.Concat(roSpec).ToArray();

    var configured = LlrpRoSpecDecoder.Decode(new LlrpMessage(
        LlrpVersion.Version1_1,
        LlrpMessageType.GetRoSpecsResponse,
        1,
        payload));

    Equal(1, configured.Count);
    Equal((uint)42, configured[0].Id);
    Equal((byte)3, configured[0].Priority);
    Equal("Inactive", configured[0].State);
}

static void DecodesAntennaProperties()
{
    var status = LlrpTlvParameterCodec.Encode(new LlrpTlvParameter(
        (ushort)LlrpParameterType.LlrpStatus,
        new byte[] { 0, 0, 0, 0 }));
    var connectedValue = new byte[5];
    connectedValue[0] = 0x80;
    BinaryPrimitives.WriteUInt16BigEndian(connectedValue.AsSpan(1), 1);
    BinaryPrimitives.WriteInt16BigEndian(connectedValue.AsSpan(3), 615);
    var connected = LlrpTlvParameterCodec.Encode(new LlrpTlvParameter(
        (ushort)LlrpParameterType.AntennaProperties,
        connectedValue));
    var disconnectedValue = new byte[5];
    BinaryPrimitives.WriteUInt16BigEndian(disconnectedValue.AsSpan(1), 8);
    BinaryPrimitives.WriteInt16BigEndian(disconnectedValue.AsSpan(3), -125);
    var disconnected = LlrpTlvParameterCodec.Encode(new LlrpTlvParameter(
        (ushort)LlrpParameterType.AntennaProperties,
        disconnectedValue));
    var payload = status.Concat(disconnected).Concat(connected).ToArray();

    var antennas = LlrpAntennaPropertiesDecoder.Decode(new LlrpMessage(
        LlrpVersion.Version1_1,
        LlrpMessageType.GetReaderConfigResponse,
        1,
        payload));

    Equal(2, antennas.Count);
    Equal((ushort)1, antennas[0].AntennaId);
    True(antennas[0].Connected, "Antenna 1 should be connected.");
    Equal((short)615, antennas[0].GainCentiDbi);
    Equal(6.15, antennas[0].GainDbi);
    Equal((ushort)8, antennas[1].AntennaId);
    True(!antennas[1].Connected, "Antenna 8 should be disconnected.");
}

static void NegotiatesAndDiscoversCapabilities()
{
    var connection = new SimulatedLlrpConnection();
    var session = new LlrpReaderSession(connection);
    try
    {
        session.ConnectAsync(new ReaderEndpoint("simulated-reader")).GetAwaiter().GetResult();
        session.InitializeAsync(TimeSpan.FromSeconds(1)).GetAwaiter().GetResult();

        Equal(LlrpVersion.Version1_1, session.ProtocolVersion);
        True(session.Capabilities is not null, "Capabilities were not populated.");
        Equal((uint)25882, session.Capabilities!.ManufacturerEnterpriseNumber);
        Equal((uint)2001001, session.Capabilities.ModelNumber);
        Equal("sim-1.2.3", session.Capabilities.FirmwareVersion);
        Equal((ushort)4, session.Capabilities.MaximumAntennas);
        Equal((ushort)2, session.Capabilities.GpiCount!.Value);
        Equal((ushort)3, session.Capabilities.GpoCount!.Value);
    }
    finally
    {
        session.DisposeAsync().AsTask().GetAwaiter().GetResult();
    }
}

static void FallsBackForLegacyReaders()
{
    var connection = new SimulatedLlrpConnection(legacyVersionOnly: true);
    var session = new LlrpReaderSession(connection);
    try
    {
        session.ConnectAsync(new ReaderEndpoint("legacy-reader")).GetAwaiter().GetResult();
        session.InitializeAsync(TimeSpan.FromSeconds(1)).GetAwaiter().GetResult();

        Equal(LlrpVersion.Version1_0_1, session.ProtocolVersion);
        True(
            connection.SentMessages.All(message => message.Type is not LlrpMessageType.SetProtocolVersion),
            "A legacy reader must not receive SET_PROTOCOL_VERSION after rejecting version negotiation.");
        var capabilitiesRequest = connection.SentMessages.Single(message =>
            message.Type is LlrpMessageType.GetReaderCapabilities);
        Equal(LlrpVersion.Version1_0_1, capabilitiesRequest.Version);
    }
    finally
    {
        session.DisposeAsync().AsTask().GetAwaiter().GetResult();
    }
}

static void RunsInventoryAndDecodesTagReports()
{
    var connection = new SimulatedLlrpConnection();
    var session = new LlrpReaderSession(connection);
    try
    {
        session.ConnectAsync(new ReaderEndpoint("inventory-reader")).GetAwaiter().GetResult();
        session.InitializeAsync(TimeSpan.FromSeconds(1)).GetAwaiter().GetResult();
        session.StartInventoryAsync(
            new InventoryPlan(1001, [1, 2]),
            TimeSpan.FromSeconds(1)).GetAwaiter().GetResult();

        var observation = session.TagObservations.ReadAsync().AsTask()
            .WaitAsync(TimeSpan.FromSeconds(1)).GetAwaiter().GetResult();
        Equal("300833B2DDD9014000000001", observation.Epc);
        Equal((ushort)2, observation.AntennaId!.Value);
        Equal(-45d, observation.PeakRssiDbm!.Value);
        Equal((uint)3, observation.SeenCount);
        Equal((uint)1001, observation.RoSpecId!.Value);
        Equal(DateTimeOffset.FromUnixTimeSeconds(1_700_000_000), observation.ObservedAt);

        var variableLengthObservation = session.TagObservations.ReadAsync().AsTask()
            .WaitAsync(TimeSpan.FromSeconds(1)).GetAwaiter().GetResult();
        Equal("E200341201234567", variableLengthObservation.Epc);
        Equal((ushort)1, variableLengthObservation.AntennaId!.Value);

        session.StopInventoryAsync(1001, TimeSpan.FromSeconds(1)).GetAwaiter().GetResult();
        Equal(0, session.ActiveRoSpecIds.Count);

        var inventoryCommands = connection.SentMessages
            .Where(message => message.Type is
                LlrpMessageType.AddRoSpec or
                LlrpMessageType.EnableRoSpec or
                LlrpMessageType.StartRoSpec or
                LlrpMessageType.StopRoSpec or
                LlrpMessageType.DisableRoSpec or
                LlrpMessageType.DeleteRoSpec)
            .Select(message => message.Type)
            .ToArray();
        var expected = new[]
        {
            LlrpMessageType.AddRoSpec,
            LlrpMessageType.EnableRoSpec,
            LlrpMessageType.StartRoSpec,
            LlrpMessageType.StopRoSpec,
            LlrpMessageType.DisableRoSpec,
            LlrpMessageType.DeleteRoSpec
        };
        True(inventoryCommands.SequenceEqual(expected), "Inventory lifecycle commands were sent out of order.");
    }
    finally
    {
        session.DisposeAsync().AsTask().GetAwaiter().GetResult();
    }
}

static void StopsActiveInventoryWhenDisposed()
{
    var connection = new SimulatedLlrpConnection();
    var session = new LlrpReaderSession(connection);
    session.ConnectAsync(new ReaderEndpoint("shutdown-reader")).GetAwaiter().GetResult();
    session.InitializeAsync(TimeSpan.FromSeconds(1)).GetAwaiter().GetResult();
    session.StartInventoryAsync(
        new InventoryPlan(2002, [1]),
        TimeSpan.FromSeconds(1)).GetAwaiter().GetResult();

    session.DisposeAsync().AsTask().GetAwaiter().GetResult();

    True(
        connection.SentMessages.Any(message => message.Type is LlrpMessageType.StopRoSpec),
        "Disposal did not stop the active ROSpec.");
    True(
        connection.SentMessages.Any(message => message.Type is LlrpMessageType.DisableRoSpec),
        "Disposal did not disable the active ROSpec.");
    True(
        connection.SentMessages.Any(message => message.Type is LlrpMessageType.DeleteRoSpec),
        "Disposal did not delete the active ROSpec.");
}

static void EncodesEightAntennaInventory()
{
    var antennas = Enumerable.Range(1, 8).Select(value => (ushort)value).ToArray();
    var encoded = LlrpInventoryMessageBuilder.BuildAddRoSpec(new InventoryPlan(3003, antennas));
    var roSpec = LlrpTlvParameterCodec.DecodeMany(encoded.Span).Single();
    var children = LlrpTlvParameterCodec.DecodeMany(roSpec.Value.Span[6..]);
    var aiSpec = children.Single(parameter => parameter.Type == (ushort)LlrpParameterType.AiSpec);

    Equal((ushort)8, BinaryPrimitives.ReadUInt16BigEndian(aiSpec.Value.Span));
    for (var index = 0; index < antennas.Length; index++)
    {
        Equal(
            antennas[index],
            BinaryPrimitives.ReadUInt16BigEndian(aiSpec.Value.Span[(2 + index * 2)..]));
    }
}

static void EncodesAdvertisedRfTransmitterSettings()
{
    var capabilities = new ReaderCapabilities(
        25882,
        2001052,
        "test",
        8,
        false,
        true,
        0,
        0,
        new ReaderRegulatoryCapabilities(
            840,
            1,
            true,
            [new ReaderTransmitPowerLevel(7, 3025)],
            [new ReaderFrequencyHopTable(3, [902_750, 903_250])],
            Array.Empty<uint>(),
            Array.Empty<ReaderRfMode>()));
    var plan = new InventoryPlan(4004, [1, 8], TransmitPowerIndex: 7);
    var encoded = LlrpInventoryMessageBuilder.BuildAddRoSpec(plan, capabilities);
    var roSpec = LlrpTlvParameterCodec.DecodeMany(encoded.Span).Single();
    var roChildren = LlrpTlvParameterCodec.DecodeMany(roSpec.Value.Span[6..]);
    var aiSpec = roChildren.Single(parameter => parameter.Type == (ushort)LlrpParameterType.AiSpec);
    var inventoryOffset = 2 + (2 * 2);
    var aiChildren = LlrpTlvParameterCodec.DecodeMany(aiSpec.Value.Span[inventoryOffset..]);
    var inventory = aiChildren.Single(parameter => parameter.Type == (ushort)LlrpParameterType.InventoryParameterSpec);
    var configurations = LlrpTlvParameterCodec.DecodeMany(inventory.Value.Span[3..]);

    Equal(2, configurations.Count);
    foreach (var configuration in configurations)
    {
        var transmitter = LlrpTlvParameterCodec.DecodeMany(configuration.Value.Span[2..]).Single();
        Equal((ushort)LlrpParameterType.RfTransmitter, transmitter.Type);
        Equal((ushort)3, BinaryPrimitives.ReadUInt16BigEndian(transmitter.Value.Span));
        Equal((ushort)0, BinaryPrimitives.ReadUInt16BigEndian(transmitter.Value.Span[2..]));
        Equal((ushort)7, BinaryPrimitives.ReadUInt16BigEndian(transmitter.Value.Span[4..]));
    }

    Throws<ArgumentOutOfRangeException>(() =>
        LlrpInventoryMessageBuilder.BuildAddRoSpec(
            plan with { TransmitPowerIndex = 99 },
            capabilities));

    var fixedCapabilities = capabilities with
    {
        Regulatory = capabilities.Regulatory! with
        {
            FrequencyHopping = false,
            FrequencyHopTables = Array.Empty<ReaderFrequencyHopTable>(),
            FixedFrequenciesKhz = [866_300]
        }
    };
    var fixedEncoded = LlrpInventoryMessageBuilder.BuildAddRoSpec(plan, fixedCapabilities);
    var fixedRoSpec = LlrpTlvParameterCodec.DecodeMany(fixedEncoded.Span).Single();
    var fixedAiSpec = LlrpTlvParameterCodec.DecodeMany(fixedRoSpec.Value.Span[6..])
        .Single(parameter => parameter.Type == (ushort)LlrpParameterType.AiSpec);
    var fixedInventory = LlrpTlvParameterCodec.DecodeMany(fixedAiSpec.Value.Span[inventoryOffset..])
        .Single(parameter => parameter.Type == (ushort)LlrpParameterType.InventoryParameterSpec);
    var fixedConfiguration = LlrpTlvParameterCodec.DecodeMany(fixedInventory.Value.Span[3..]).First();
    var fixedTransmitter = LlrpTlvParameterCodec.DecodeMany(fixedConfiguration.Value.Span[2..]).Single();
    Equal((ushort)0, BinaryPrimitives.ReadUInt16BigEndian(fixedTransmitter.Value.Span));
    Equal((ushort)1, BinaryPrimitives.ReadUInt16BigEndian(fixedTransmitter.Value.Span[2..]));
}

static void EncodesMixedPerAntennaPowerSettings()
{
    var capabilities = new ReaderCapabilities(
        25882,
        2001052,
        "test",
        8,
        false,
        true,
        0,
        0,
        new ReaderRegulatoryCapabilities(
            840,
            1,
            true,
            [new ReaderTransmitPowerLevel(7, 1000), new ReaderTransmitPowerLevel(8, 1200)],
            [new ReaderFrequencyHopTable(1, [902_750])],
            Array.Empty<uint>(),
            Array.Empty<ReaderRfMode>()));
    var plan = new InventoryPlan(
        5005,
        [1, 2, 3, 4, 5, 6, 7, 8],
        AntennaPowerSettings:
        [
            new InventoryAntennaPowerSetting(1, 7),
            new InventoryAntennaPowerSetting(8, 8)
        ]);
    var encoded = LlrpInventoryMessageBuilder.BuildAddRoSpec(plan, capabilities);
    var roSpec = LlrpTlvParameterCodec.DecodeMany(encoded.Span).Single();
    var aiSpec = LlrpTlvParameterCodec.DecodeMany(roSpec.Value.Span[6..])
        .Single(parameter => parameter.Type == (ushort)LlrpParameterType.AiSpec);
    var inventoryOffset = 2 + (8 * 2);
    var inventory = LlrpTlvParameterCodec.DecodeMany(aiSpec.Value.Span[inventoryOffset..])
        .Single(parameter => parameter.Type == (ushort)LlrpParameterType.InventoryParameterSpec);
    var configurations = LlrpTlvParameterCodec.DecodeMany(inventory.Value.Span[3..]);

    Equal(2, configurations.Count);
    Equal((ushort)1, BinaryPrimitives.ReadUInt16BigEndian(configurations[0].Value.Span));
    Equal((ushort)8, BinaryPrimitives.ReadUInt16BigEndian(configurations[1].Value.Span));
    var firstTransmitter = LlrpTlvParameterCodec.DecodeMany(configurations[0].Value.Span[2..]).Single();
    var lastTransmitter = LlrpTlvParameterCodec.DecodeMany(configurations[1].Value.Span[2..]).Single();
    Equal((ushort)7, BinaryPrimitives.ReadUInt16BigEndian(firstTransmitter.Value.Span[4..]));
    Equal((ushort)8, BinaryPrimitives.ReadUInt16BigEndian(lastTransmitter.Value.Span[4..]));

    Throws<ArgumentException>(() => LlrpInventoryMessageBuilder.BuildAddRoSpec(
        plan with
        {
            AntennaPowerSettings =
            [
                new InventoryAntennaPowerSetting(1, 7),
                new InventoryAntennaPowerSetting(1, 8)
            ]
        },
        capabilities));
    Throws<ArgumentException>(() => LlrpInventoryMessageBuilder.BuildAddRoSpec(
        plan with { AntennaIds = [1], AntennaPowerSettings = [new InventoryAntennaPowerSetting(8, 8)] },
        capabilities));
    Throws<ArgumentOutOfRangeException>(() => LlrpInventoryMessageBuilder.BuildAddRoSpec(
        plan with { AntennaPowerSettings = [new InventoryAntennaPowerSetting(1, 99)] },
        capabilities));
}

static void EncodesAdvertisedGen2RfMode()
{
    var capabilities = new ReaderCapabilities(
        25882,
        2001052,
        "test",
        8,
        false,
        true,
        0,
        0,
        new ReaderRegulatoryCapabilities(
            840,
            1,
            true,
            [new ReaderTransmitPowerLevel(1, 1000)],
            [new ReaderFrequencyHopTable(1, [902_750])],
            Array.Empty<uint>(),
            [new ReaderRfMode(142, 1, false, 2, 0, 3, 256_000, 2_000, 20_000, 20_000, 0)]));
    var plan = new InventoryPlan(
        6006,
        [1, 2],
        AntennaPowerSettings: [new InventoryAntennaPowerSetting(1, 1)],
        RfModeIdentifier: 142);
    var encoded = LlrpInventoryMessageBuilder.BuildAddRoSpec(plan, capabilities);
    var roSpec = LlrpTlvParameterCodec.DecodeMany(encoded.Span).Single();
    var aiSpec = LlrpTlvParameterCodec.DecodeMany(roSpec.Value.Span[6..])
        .Single(parameter => parameter.Type == (ushort)LlrpParameterType.AiSpec);
    var inventoryOffset = 2 + (2 * 2);
    var inventory = LlrpTlvParameterCodec.DecodeMany(aiSpec.Value.Span[inventoryOffset..])
        .Single(parameter => parameter.Type == (ushort)LlrpParameterType.InventoryParameterSpec);
    var configurations = LlrpTlvParameterCodec.DecodeMany(inventory.Value.Span[3..]);

    Equal(2, configurations.Count);
    Equal(2, LlrpTlvParameterCodec.DecodeMany(configurations[0].Value.Span[2..]).Count);
    Equal(1, LlrpTlvParameterCodec.DecodeMany(configurations[1].Value.Span[2..]).Count);
    foreach (var configuration in configurations)
    {
        var command = LlrpTlvParameterCodec.DecodeMany(configuration.Value.Span[2..])
            .Single(parameter => parameter.Type == (ushort)LlrpParameterType.C1G2InventoryCommand);
        Equal((byte)0, command.Value.Span[0]);
        var rfControl = LlrpTlvParameterCodec.DecodeMany(command.Value.Span[1..]).Single();
        Equal((ushort)LlrpParameterType.C1G2RfControl, rfControl.Type);
        Equal((ushort)142, BinaryPrimitives.ReadUInt16BigEndian(rfControl.Value.Span));
        Equal((ushort)20_000, BinaryPrimitives.ReadUInt16BigEndian(rfControl.Value.Span[2..]));
    }

    Throws<ArgumentOutOfRangeException>(() => LlrpInventoryMessageBuilder.BuildAddRoSpec(
        plan with { RfModeIdentifier = 999 },
        capabilities));
}

static void EncodesGen2SingulationControls()
{
    var plan = new InventoryPlan(
        7007,
        [1, 2],
        Singulation: new Gen2SingulationSettings(3, 400));
    var encoded = LlrpInventoryMessageBuilder.BuildAddRoSpec(plan);
    var roSpec = LlrpTlvParameterCodec.DecodeMany(encoded.Span).Single();
    var aiSpec = LlrpTlvParameterCodec.DecodeMany(roSpec.Value.Span[6..])
        .Single(parameter => parameter.Type == (ushort)LlrpParameterType.AiSpec);
    var inventoryOffset = 2 + (2 * 2);
    var inventory = LlrpTlvParameterCodec.DecodeMany(aiSpec.Value.Span[inventoryOffset..])
        .Single(parameter => parameter.Type == (ushort)LlrpParameterType.InventoryParameterSpec);
    var configurations = LlrpTlvParameterCodec.DecodeMany(inventory.Value.Span[3..]);

    Equal(2, configurations.Count);
    foreach (var configuration in configurations)
    {
        var command = LlrpTlvParameterCodec.DecodeMany(configuration.Value.Span[2..]).Single();
        Equal((ushort)LlrpParameterType.C1G2InventoryCommand, command.Type);
        Equal((byte)0, command.Value.Span[0]);
        var singulation = LlrpTlvParameterCodec.DecodeMany(command.Value.Span[1..]).Single();
        Equal((ushort)LlrpParameterType.C1G2SingulationControl, singulation.Type);
        Equal((byte)0xC0, singulation.Value.Span[0]);
        Equal((ushort)400, BinaryPrimitives.ReadUInt16BigEndian(singulation.Value.Span[1..]));
        Equal((uint)0, BinaryPrimitives.ReadUInt32BigEndian(singulation.Value.Span[3..]));
    }

    Throws<ArgumentOutOfRangeException>(() => LlrpInventoryMessageBuilder.BuildAddRoSpec(
        plan with { Singulation = new Gen2SingulationSettings(4, 400) }));

    var stateAwareCapabilities = new ReaderCapabilities(
        0, 0, "test", 2, false, false, null, null,
        CanDoTagInventoryStateAwareSingulation: true);
    var targetPlan = plan with
    {
        Singulation = new Gen2SingulationSettings(2, 32, Target: Gen2InventoryTarget.B)
    };
    var targetRoSpec = LlrpTlvParameterCodec.DecodeMany(
        LlrpInventoryMessageBuilder.BuildAddRoSpec(targetPlan, stateAwareCapabilities).Span).Single();
    var targetAiSpec = LlrpTlvParameterCodec.DecodeMany(targetRoSpec.Value.Span[6..])
        .Single(parameter => parameter.Type == (ushort)LlrpParameterType.AiSpec);
    var targetInventory = LlrpTlvParameterCodec.DecodeMany(targetAiSpec.Value.Span[inventoryOffset..])
        .Single(parameter => parameter.Type == (ushort)LlrpParameterType.InventoryParameterSpec);
    var targetConfiguration = LlrpTlvParameterCodec.DecodeMany(targetInventory.Value.Span[3..]).First();
    var targetCommand = LlrpTlvParameterCodec.DecodeMany(targetConfiguration.Value.Span[2..]).Single();
    Equal((byte)0x80, targetCommand.Value.Span[0]);
    var targetSingulation = LlrpTlvParameterCodec.DecodeMany(targetCommand.Value.Span[1..]).Single();
    var action = LlrpTlvParameterCodec.DecodeMany(targetSingulation.Value.Span[7..]).Single();
    Equal((ushort)LlrpParameterType.C1G2TagInventoryStateAwareSingulationAction, action.Type);
    Equal((byte)0xA0, action.Value.Span[0]);

    Throws<ArgumentException>(() => LlrpInventoryMessageBuilder.BuildAddRoSpec(targetPlan));
}

static void EncodesEpcPrefixFilters()
{
    var plan = new InventoryPlan(8008, [1], EpcFilter: new Gen2EpcFilter("30:08-A", true));
    var roSpec = LlrpTlvParameterCodec.DecodeMany(
        LlrpInventoryMessageBuilder.BuildAddRoSpec(plan).Span).Single();
    var aiSpec = LlrpTlvParameterCodec.DecodeMany(roSpec.Value.Span[6..])
        .Single(parameter => parameter.Type == (ushort)LlrpParameterType.AiSpec);
    var inventory = LlrpTlvParameterCodec.DecodeMany(aiSpec.Value.Span[4..])
        .Single(parameter => parameter.Type == (ushort)LlrpParameterType.InventoryParameterSpec);
    var configuration = LlrpTlvParameterCodec.DecodeMany(inventory.Value.Span[3..]).Single();
    var command = LlrpTlvParameterCodec.DecodeMany(configuration.Value.Span[2..]).Single();
    Equal((ushort)LlrpParameterType.C1G2InventoryCommand, command.Type);
    Equal((byte)0, command.Value.Span[0]);

    var filter = LlrpTlvParameterCodec.DecodeMany(command.Value.Span[1..]).Single();
    Equal((ushort)LlrpParameterType.C1G2Filter, filter.Type);
    Equal((byte)0, filter.Value.Span[0]);
    var filterParts = LlrpTlvParameterCodec.DecodeMany(filter.Value.Span[1..]);
    Equal(2, filterParts.Count);
    var mask = filterParts[0];
    Equal((ushort)LlrpParameterType.C1G2TagInventoryMask, mask.Type);
    Equal((byte)0x40, mask.Value.Span[0]);
    Equal((ushort)32, BinaryPrimitives.ReadUInt16BigEndian(mask.Value.Span[1..]));
    Equal((ushort)20, BinaryPrimitives.ReadUInt16BigEndian(mask.Value.Span[3..]));
    True(mask.Value.Span[5..].SequenceEqual(new byte[] { 0x30, 0x08, 0xA0 }), "EPC mask bytes differ.");
    Equal((ushort)LlrpParameterType.C1G2TagInventoryStateUnawareFilterAction, filterParts[1].Type);
    Equal((byte)0, filterParts[1].Value.Span[0]);

    var excluded = plan with { EpcFilter = new Gen2EpcFilter("3008", false) };
    var excludedRoSpec = LlrpTlvParameterCodec.DecodeMany(
        LlrpInventoryMessageBuilder.BuildAddRoSpec(excluded).Span).Single();
    var excludedAi = LlrpTlvParameterCodec.DecodeMany(excludedRoSpec.Value.Span[6..])
        .Single(parameter => parameter.Type == (ushort)LlrpParameterType.AiSpec);
    var excludedInventory = LlrpTlvParameterCodec.DecodeMany(excludedAi.Value.Span[4..])
        .Single(parameter => parameter.Type == (ushort)LlrpParameterType.InventoryParameterSpec);
    var excludedConfiguration = LlrpTlvParameterCodec.DecodeMany(excludedInventory.Value.Span[3..]).Single();
    var excludedCommand = LlrpTlvParameterCodec.DecodeMany(excludedConfiguration.Value.Span[2..]).Single();
    var excludedFilter = LlrpTlvParameterCodec.DecodeMany(excludedCommand.Value.Span[1..]).Single();
    var excludedAction = LlrpTlvParameterCodec.DecodeMany(excludedFilter.Value.Span[1..])[1];
    Equal((byte)0x80, excludedAction.Value.Span[0]);

    Throws<ArgumentException>(() => LlrpInventoryMessageBuilder.BuildAddRoSpec(
        plan with { EpcFilter = new Gen2EpcFilter("30ZZ") }));
    var stateAwareCapabilities = new ReaderCapabilities(
        0, 0, "test", 1, false, false, null, null,
        CanDoTagInventoryStateAwareSingulation: true);
    Throws<ArgumentException>(() => LlrpInventoryMessageBuilder.BuildAddRoSpec(
        plan with { Singulation = new Gen2SingulationSettings(2, 32, Target: Gen2InventoryTarget.A) },
        stateAwareCapabilities));
}

static void StopsAndCleansTimedInventory()
{
    var plan = new InventoryPlan(9009, [1], DurationMilliseconds: 5_000);
    var roSpec = LlrpTlvParameterCodec.DecodeMany(
        LlrpInventoryMessageBuilder.BuildAddRoSpec(plan).Span).Single();
    var boundary = LlrpTlvParameterCodec.DecodeMany(roSpec.Value.Span[6..])
        .Single(parameter => parameter.Type == (ushort)LlrpParameterType.RoBoundarySpec);
    var stopTrigger = LlrpTlvParameterCodec.DecodeMany(boundary.Value.Span)
        .Single(parameter => parameter.Type == (ushort)LlrpParameterType.RoSpecStopTrigger);
    Equal((byte)1, stopTrigger.Value.Span[0]);
    Equal((uint)5_000, BinaryPrimitives.ReadUInt32BigEndian(stopTrigger.Value.Span[1..]));
    Throws<ArgumentOutOfRangeException>(() => LlrpInventoryMessageBuilder.BuildAddRoSpec(
        plan with { DurationMilliseconds = 0 }));

    var connection = new SimulatedLlrpConnection();
    var session = new LlrpReaderSession(connection);
    try
    {
        session.ConnectAsync(new ReaderEndpoint("timed-reader")).GetAwaiter().GetResult();
        session.InitializeAsync(TimeSpan.FromSeconds(1)).GetAwaiter().GetResult();
        session.StartInventoryAsync(
            plan with { DurationMilliseconds = 25 },
            TimeSpan.FromSeconds(1)).GetAwaiter().GetResult();

        True(
            SpinWait.SpinUntil(() => session.ActiveRoSpecIds.Count == 0, TimeSpan.FromSeconds(2)),
            "Timed inventory was not cleaned up.");
        var inventoryCommands = connection.SentMessages.Select(message => message.Type).ToArray();
        True(!inventoryCommands.Contains(LlrpMessageType.StopRoSpec), "Timed cleanup must not send STOP_ROSPEC.");
        True(inventoryCommands.Contains(LlrpMessageType.DisableRoSpec), "Timed cleanup did not disable the ROSpec.");
        True(inventoryCommands.Contains(LlrpMessageType.DeleteRoSpec), "Timed cleanup did not delete the ROSpec.");
    }
    finally
    {
        session.DisposeAsync().AsTask().GetAwaiter().GetResult();
    }
}

static void RunsTidReadOperation()
{
    const string epc = "300833B2DDD9014000000001";
    var plan = new TidReadPlan(77, epc, 1, 1001, 9, 0, 4);
    var accessSpec = LlrpTlvParameterCodec.DecodeMany(
        LlrpAccessMessageBuilder.BuildAddAccessSpec(plan).Span).Single();
    Equal((ushort)LlrpParameterType.AccessSpec, accessSpec.Type);
    Equal((uint)77, BinaryPrimitives.ReadUInt32BigEndian(accessSpec.Value.Span));
    Equal((ushort)1, BinaryPrimitives.ReadUInt16BigEndian(accessSpec.Value.Span[4..]));
    Equal((byte)1, accessSpec.Value.Span[6]);
    Equal((byte)0, accessSpec.Value.Span[7]);
    Equal((uint)1001, BinaryPrimitives.ReadUInt32BigEndian(accessSpec.Value.Span[8..]));

    var parts = LlrpTlvParameterCodec.DecodeMany(accessSpec.Value.Span[12..]);
    Equal(3, parts.Count);
    Equal((ushort)LlrpParameterType.AccessSpecStopTrigger, parts[0].Type);
    True(parts[0].Value.Span.SequenceEqual(new byte[] { 1, 0, 1 }), "AccessSpec stop trigger differs.");
    var commandParts = LlrpTlvParameterCodec.DecodeMany(parts[1].Value.Span);
    var tagSpec = commandParts.Single(parameter => parameter.Type == (ushort)LlrpParameterType.C1G2TagSpec);
    var target = LlrpTlvParameterCodec.DecodeMany(tagSpec.Value.Span).Single();
    Equal((byte)0x60, target.Value.Span[0]);
    Equal((ushort)32, BinaryPrimitives.ReadUInt16BigEndian(target.Value.Span[1..]));
    Equal((ushort)96, BinaryPrimitives.ReadUInt16BigEndian(target.Value.Span[3..]));
    True(target.Value.Span.Slice(5, 12).ToArray().All(value => value == 0xFF), "Target mask is not exact.");
    Equal((ushort)96, BinaryPrimitives.ReadUInt16BigEndian(target.Value.Span[17..]));
    True(target.Value.Span[19..].SequenceEqual(Convert.FromHexString(epc)), "Target EPC data differs.");
    var read = commandParts.Single(parameter => parameter.Type == (ushort)LlrpParameterType.C1G2Read);
    Equal((ushort)9, BinaryPrimitives.ReadUInt16BigEndian(read.Value.Span));
    Equal((uint)0, BinaryPrimitives.ReadUInt32BigEndian(read.Value.Span[2..]));
    Equal((byte)0x80, read.Value.Span[6]);
    Equal((ushort)0, BinaryPrimitives.ReadUInt16BigEndian(read.Value.Span[7..]));
    Equal((ushort)4, BinaryPrimitives.ReadUInt16BigEndian(read.Value.Span[9..]));
    Equal((byte)1, parts[2].Value.Span[0]);

    Throws<ArgumentException>(() => LlrpAccessMessageBuilder.BuildAddAccessSpec(plan with { Epc = "ABC" }));

    var decoded = LlrpTidReadResultDecoder.Decode(new LlrpMessage(
        LlrpVersion.Version1_0_1,
        LlrpMessageType.RoAccessReport,
        1,
        SimulatedLlrpConnection.BuildTidReport()));
    Equal(1, decoded.Count);
    Equal((uint)77, decoded[0].AccessSpecId);
    Equal((ushort)9, decoded[0].OpSpecId);
    Equal(epc, decoded[0].Epc);
    Equal(TidReadStatus.Success, decoded[0].Status);
    Equal("E28068940000502D", decoded[0].Tid);

    var connection = new SimulatedLlrpConnection();
    var session = new LlrpReaderSession(connection);
    try
    {
        session.ConnectAsync(new ReaderEndpoint("access-reader")).GetAwaiter().GetResult();
        session.InitializeAsync(TimeSpan.FromSeconds(1)).GetAwaiter().GetResult();
        session.StartInventoryAsync(new InventoryPlan(1001, [1]), TimeSpan.FromSeconds(1)).GetAwaiter().GetResult();
        var result = session.ReadTidAsync(plan, TimeSpan.FromSeconds(1)).GetAwaiter().GetResult();
        Equal(TidReadStatus.Success, result.Status);
        Equal("E28068940000502D", result.Tid);
        var sent = connection.SentMessages.Select(message => message.Type).ToArray();
        True(sent.Contains(LlrpMessageType.AddAccessSpec), "ADD_ACCESSSPEC was not sent.");
        True(sent.Contains(LlrpMessageType.EnableAccessSpec), "ENABLE_ACCESSSPEC was not sent.");
        True(sent.Contains(LlrpMessageType.DeleteAccessSpec), "DELETE_ACCESSSPEC cleanup was not sent.");
        session.StopInventoryAsync(1001, TimeSpan.FromSeconds(1)).GetAwaiter().GetResult();
    }
    finally
    {
        session.DisposeAsync().AsTask().GetAwaiter().GetResult();
    }
}

static string ParserEpc() => "A1A1A1A1A1A1A1A1A1A1A1A1";

static AccessRequest ParserRequest(AccessOperationRequest operation, bool confirm = false, bool confirmKill = false, string? confirmEpc = null) =>
    new(7, ParserEpc(), [operation], 1, 1001, confirm, confirmKill, confirmEpc);

static AccessRequestException Refused(AccessRequest request)
{
    try
    {
        AccessRequestParser.Parse(request);
    }
    catch (AccessRequestException exception)
    {
        return exception;
    }
    throw new InvalidOperationException("The request was not refused.");
}

static void RefusesUnconfirmedTagChanges()
{
    var read = new AccessOperationRequest("read", 1, "tid", 0, 6);
    var write = new AccessOperationRequest("write", 2, "user", 0, DataHex: "CAFEBEEF", AccessPassword: "00000000");
    var @lock = new AccessOperationRequest("lock", 3, Locks: [new AccessLockRequest("user", "unlock")]);
    var kill = new AccessOperationRequest("kill", 4, KillPassword: "11111111");

    // A read needs no confirmation.
    Equal(1, AccessRequestParser.Parse(ParserRequest(read)).Operations.Count);

    foreach (var operation in new[] { write, @lock, kill })
    {
        var refusal = Refused(ParserRequest(operation));
        Equal(403, refusal.StatusCode);
        Equal("confirmation_required", refusal.Code);
    }
    // One read next to a write does not make the plan harmless.
    var mixed = new AccessRequest(7, ParserEpc(), [read, write], 1, 1001);
    Equal(403, Refused(mixed).StatusCode);
    Equal(2, AccessRequestParser.Parse(mixed with { Confirm = true }).Operations.Count);

    // A write and a lock go through with confirm; a kill also needs confirmKill and the EPC typed again.
    Equal(1, AccessRequestParser.Parse(ParserRequest(write, confirm: true)).Operations.Count);
    Equal(1, AccessRequestParser.Parse(ParserRequest(@lock, confirm: true)).Operations.Count);
    Equal(403, Refused(ParserRequest(kill, confirm: true)).StatusCode);
    Equal(403, Refused(ParserRequest(kill, confirm: true, confirmKill: true)).StatusCode);
    Equal(403, Refused(ParserRequest(kill, confirm: true, confirmKill: true, confirmEpc: "A1A1A1A1A1A1A1A1A1A1A1A2")).StatusCode);
    Equal(403, Refused(ParserRequest(kill, confirm: false, confirmKill: true, confirmEpc: ParserEpc())).StatusCode);
    var killPlan = AccessRequestParser.Parse(ParserRequest(kill, confirm: true, confirmKill: true, confirmEpc: ParserEpc().ToLowerInvariant()));
    True(killPlan.Kills, "The confirmed plan has no kill.");
    Equal(0x11111111u, ((KillOperation)killPlan.Operations[0]).KillPassword);
}

static void KeepsPasswordsOutOfText()
{
    // Bad passwords are a 400 whose text does not repeat what was typed.
    foreach (var bad in new[] { "DEADBEE", "DEADBEEF0", "DEADBEEG", "12 45678" })
    {
        var refusal = Refused(ParserRequest(new AccessOperationRequest("read", 1, "tid", 0, 2, AccessPassword: bad)));
        Equal(400, refusal.StatusCode);
        True(!refusal.Message.Contains(bad.Trim(), StringComparison.OrdinalIgnoreCase), "The error repeats the password.");
    }
    Equal(400, Refused(ParserRequest(new AccessOperationRequest("kill", 1))).StatusCode);
    Equal(400, Refused(ParserRequest(new AccessOperationRequest("read", 1, "7", 0, 2))).StatusCode);
    Equal(400, Refused(ParserRequest(new AccessOperationRequest("erase", 1))).StatusCode);
    Equal(400, Refused(new AccessRequest(7, ParserEpc(), [], 1, 1001)).StatusCode);
    Equal(400, Refused(ParserRequest(new AccessOperationRequest("read", 1, "tid", 0, 99))).StatusCode);

    var operation = new AccessOperationRequest("write", 2, "user", 0, DataHex: "CAFEBEEF", AccessPassword: "DEADBEEF");
    var killOperation = new AccessOperationRequest("kill", 4, KillPassword: "C0FFEE11");
    var request = new AccessRequest(7, ParserEpc(), [operation, killOperation], 1, 1001, true, true, ParserEpc());
    var plan = AccessRequestParser.Parse(request);
    foreach (var text in new[] { operation.ToString(), killOperation.ToString(), plan.ToString(), string.Join(" ", plan.Operations.Select(o => o.ToString())) })
    {
        True(!text.Contains("DEADBEEF", StringComparison.OrdinalIgnoreCase) && !text.Contains("C0FFEE11", StringComparison.OrdinalIgnoreCase) &&
             !text.Contains("3735928559") && !text.Contains("3237998097"), "A password is in the text of a request or plan.");
    }
    var accessPassword = ((WriteOperation)plan.Operations[0]).AccessPassword;
    Equal(0xDEADBEEFu, accessPassword);
}

static LlrpMessage ConfigResponse(params string[] parameterHex) => new(
    LlrpVersion.Version1_0_1,
    LlrpMessageType.GetReaderConfigResponse,
    1,
    Convert.FromHexString(Tlv(LlrpParameterType.LlrpStatus, "00000000") + string.Concat(parameterHex)));

static void EncodesGpiTriggers()
{
    var start = DecodeRoSpec(new InventoryPlan(1001, [1], GpiStart: new GpiTrigger(2, High: true, TimeoutMilliseconds: 9999)));
    var startTrigger = start.Boundary.Single(p => p.Type == (ushort)LlrpParameterType.RoSpecStartTrigger);
    // Type 3, then GPITriggerValue (181): port 2, high, and a zero timeout (a start trigger's timeout is ignored).
    Equal("03" + Tlv(LlrpParameterType.GpiTriggerValue, "0002" + "80" + "00000000"), Convert.ToHexString(startTrigger.Value.Span));

    var stop = DecodeRoSpec(new InventoryPlan(1001, [1], GpiStart: new GpiTrigger(2, true), GpiStop: new GpiTrigger(2, High: false, TimeoutMilliseconds: 5000)));
    var stopTrigger = stop.Boundary.Single(p => p.Type == (ushort)LlrpParameterType.RoSpecStopTrigger);
    // Type 2, a zero duration, then GPITriggerValue: port 2, low, 5000 ms (0x1388).
    Equal("02" + "00000000" + Tlv(LlrpParameterType.GpiTriggerValue, "0002" + "00" + "00001388"), Convert.ToHexString(stopTrigger.Value.Span));

    var ai = DecodeRoSpec(new InventoryPlan(1001, [1], AiStop: new AiSpecStop(AiSpecStopKind.Gpi, Gpi: new GpiTrigger(4, true, 250))));
    var aiStop = ai.AiChildren.Single(p => p.Type == (ushort)LlrpParameterType.AiSpecStopTrigger);
    Equal("02" + "00000000" + Tlv(LlrpParameterType.GpiTriggerValue, "0004" + "80" + "000000FA"), Convert.ToHexString(aiStop.Value.Span));

    // Without a GPI trigger nothing changed: immediate stop trigger "null" (type 0) and a null start (type 0).
    var plain = DecodeRoSpec(new InventoryPlan(1001, [1]));
    Equal("0000000000", Convert.ToHexString(plain.Boundary.Single(p => p.Type == (ushort)LlrpParameterType.RoSpecStopTrigger).Value.Span));
}

static void RefusesBadGpiTriggers()
{
    Throws<ArgumentException>(() => LlrpInventoryMessageBuilder.BuildAddRoSpec(
        new InventoryPlan(1001, [1], PeriodicStart: new PeriodicStart(0, 1000), GpiStart: new GpiTrigger(1))));
    Throws<ArgumentException>(() => LlrpInventoryMessageBuilder.BuildAddRoSpec(
        new InventoryPlan(1001, [1], DurationMilliseconds: 1000, GpiStop: new GpiTrigger(1))));
    Throws<ArgumentOutOfRangeException>(() => LlrpInventoryMessageBuilder.BuildAddRoSpec(
        new InventoryPlan(1001, [1], GpiStart: new GpiTrigger(0))));
    Throws<ArgumentOutOfRangeException>(() => LlrpInventoryMessageBuilder.BuildAddRoSpec(
        new InventoryPlan(1001, [1], AiStop: new AiSpecStop(AiSpecStopKind.Gpi))));

    // The stub reader has two inputs: input 3 does not exist, and nothing is sent.
    var connection = new SimulatedLlrpConnection();
    var session = new LlrpReaderSession(connection);
    try
    {
        session.ConnectAsync(new ReaderEndpoint("gpi-reader")).GetAwaiter().GetResult();
        session.InitializeAsync(TimeSpan.FromSeconds(1)).GetAwaiter().GetResult();
        var refused = Throws3<ArgumentOutOfRangeException>(() =>
            session.StartInventoryAsync(new InventoryPlan(1001, [1], GpiStart: new GpiTrigger(3)), TimeSpan.FromSeconds(1)).GetAwaiter().GetResult());
        True(refused.Message.Contains("no input 3"), "The message does not name the input.");
        Equal(0, connection.SentMessages.Count(m => m.Type == LlrpMessageType.AddRoSpec));
    }
    finally
    {
        session.DisposeAsync().AsTask().GetAwaiter().GetResult();
    }
}

static TException Throws3<TException>(Action action) where TException : Exception
{
    try
    {
        action();
    }
    catch (TException exception)
    {
        return exception;
    }
    throw new InvalidOperationException($"Expected {typeof(TException).Name}.");
}

static void GpiStartedRoSpecWaitsForTheEdge()
{
    var connection = new SimulatedLlrpConnection();
    var session = new LlrpReaderSession(connection);
    try
    {
        session.ConnectAsync(new ReaderEndpoint("gpi-reader")).GetAwaiter().GetResult();
        session.InitializeAsync(TimeSpan.FromSeconds(1)).GetAwaiter().GetResult();
        session.StartInventoryAsync(new InventoryPlan(1001, [1], GpiStart: new GpiTrigger(2)), TimeSpan.FromSeconds(1)).GetAwaiter().GetResult();
        var sent = connection.SentMessages.Select(m => m.Type).ToArray();
        True(sent.Contains(LlrpMessageType.AddRoSpec) && sent.Contains(LlrpMessageType.EnableRoSpec), "The ROSpec was not added and enabled.");
        True(!sent.Contains(LlrpMessageType.StartRoSpec), "START_ROSPEC was sent for a ROSpec that waits for an input.");
        session.StopInventoryAsync(1001, TimeSpan.FromSeconds(1)).GetAwaiter().GetResult();
        True(connection.SentMessages.Select(m => m.Type).Contains(LlrpMessageType.DeleteRoSpec), "The ROSpec was not removed.");
    }
    finally
    {
        session.DisposeAsync().AsTask().GetAwaiter().GetResult();
    }
}

static LlrpMessage RoSpecEnded(uint roSpecId) => new(
    LlrpVersion.Version1_0_1,
    LlrpMessageType.ReaderEventNotification,
    9100,
    Convert.FromHexString(Tlv(
        (LlrpParameterType)246,
        Tlv((LlrpParameterType)128, "0000000000002710") + Tlv((LlrpParameterType)249, "01" + roSpecId.ToString("X8") + "00000000"))));

static bool WaitUntil(Func<bool> condition)
{
    for (var attempt = 0; attempt < 100; attempt++)
    {
        if (condition())
        {
            return true;
        }
        Thread.Sleep(20);
    }
    return false;
}

static void RemovesRoSpecEndedByInput()
{
    var connection = new SimulatedLlrpConnection();
    var session = new LlrpReaderSession(connection);
    try
    {
        session.ConnectAsync(new ReaderEndpoint("gpi-reader")).GetAwaiter().GetResult();
        session.InitializeAsync(TimeSpan.FromSeconds(1)).GetAwaiter().GetResult();
        session.StartInventoryAsync(new InventoryPlan(1001, [1], GpiStop: new GpiTrigger(1, false)), TimeSpan.FromSeconds(1)).GetAwaiter().GetResult();
        // The session asked for ROSpec events itself (event 2 is on in the spec), before the ROSpec was enabled.
        var sent = connection.SentMessages.Select(m => m.Type).ToList();
        True(sent.IndexOf(LlrpMessageType.SetReaderConfig) is > 0 && sent.IndexOf(LlrpMessageType.SetReaderConfig) < sent.IndexOf(LlrpMessageType.EnableRoSpec), "ROSpec events were not requested before the ROSpec was enabled.");
        True(Convert.ToHexString(connection.SentMessages.First(m => m.Type == LlrpMessageType.SetReaderConfig).Payload.Span).Contains("00F50007000280"), "The ROSpec event type is not on.");
        Equal(1, session.ActiveRoSpecIds.Count);

        connection.Push(RoSpecEnded(1001));
        True(WaitUntil(() => session.ActiveRoSpecIds.Count == 0), "The ended ROSpec is still listed as active.");
        True(connection.SentMessages.Any(m => m.Type == LlrpMessageType.DeleteRoSpec), "The ended ROSpec was not deleted on the reader.");
        // A second event for the same ROSpec changes nothing.
        connection.Push(RoSpecEnded(1001));
        Thread.Sleep(100);
        Equal(1, connection.SentMessages.Count(m => m.Type == LlrpMessageType.DeleteRoSpec));
    }
    finally
    {
        session.DisposeAsync().AsTask().GetAwaiter().GetResult();
    }
}

static void KeepsRearmingRoSpec()
{
    var connection = new SimulatedLlrpConnection();
    var session = new LlrpReaderSession(connection);
    try
    {
        session.ConnectAsync(new ReaderEndpoint("gpi-reader")).GetAwaiter().GetResult();
        session.InitializeAsync(TimeSpan.FromSeconds(1)).GetAwaiter().GetResult();
        session.StartInventoryAsync(
            new InventoryPlan(1001, [1], GpiStart: new GpiTrigger(1, true), GpiStop: new GpiTrigger(1, false)),
            TimeSpan.FromSeconds(1)).GetAwaiter().GetResult();
        connection.Push(RoSpecEnded(1001));
        Thread.Sleep(300);
        // The reader arms it again by itself: it is still the session's ROSpec and nothing was deleted.
        Equal(1, session.ActiveRoSpecIds.Count);
        Equal(0, connection.SentMessages.Count(m => m.Type == LlrpMessageType.DeleteRoSpec));
    }
    finally
    {
        session.DisposeAsync().AsTask().GetAwaiter().GetResult();
    }
}

static void DecodesGpioState()
{
    // Four inputs (port 3 unknown, port 4 disabled) and four outputs (2 and 4 on), in a shuffled order.
    var inputs = ConfigResponse(
        Tlv((LlrpParameterType)225, "0002" + "80" + "00"),
        Tlv((LlrpParameterType)225, "0001" + "80" + "01"),
        Tlv((LlrpParameterType)225, "0004" + "00" + "00"),
        Tlv((LlrpParameterType)225, "0003" + "80" + "02"));
    var gpio = LlrpGpioMessages.DecodeGpio(inputs);
    Equal(4, gpio.Inputs.Count);
    Equal(0, gpio.Outputs.Count);
    True(gpio.Inputs.Select(input => input.Port).SequenceEqual(new ushort[] { 1, 2, 3, 4 }), "Inputs are not in port order.");
    True(gpio.Inputs.Select(input => input.State).SequenceEqual(new[] { "high", "low", "unknown", "low" }), "Input states differ.");
    True(gpio.Inputs.Select(input => input.Enabled).SequenceEqual(new[] { true, true, true, false }), "Input enable bits differ.");

    var outputs = ConfigResponse(
        Tlv((LlrpParameterType)219, "0004" + "80"),
        Tlv((LlrpParameterType)219, "0001" + "00"),
        Tlv((LlrpParameterType)219, "0003" + "00"),
        Tlv((LlrpParameterType)219, "0002" + "80"));
    var written = LlrpGpioMessages.DecodeGpio(outputs);
    True(written.Outputs.Select(output => output.On).SequenceEqual(new[] { false, true, false, true }), "Output states differ.");

    Throws<LlrpProtocolException>(() => LlrpGpioMessages.DecodeGpio(ConfigResponse(Tlv((LlrpParameterType)225, "0001" + "80" + "07"))));
    Throws<LlrpProtocolException>(() => LlrpGpioMessages.DecodeGpio(ConfigResponse(Tlv((LlrpParameterType)225, "0001" + "80"))));
    Throws<LlrpProtocolException>(() => LlrpGpioMessages.DecodeGpio(ConfigResponse(Tlv((LlrpParameterType)219, "0001"))));
}

static void EncodesGpoAndEventSpec()
{
    // SET_READER_CONFIG: the reset flag, then GPOWriteData (219) for output 2 on.
    Equal("00" + "00DB0007" + "0002" + "80", Convert.ToHexString(LlrpGpioMessages.BuildSetGpo(2, true)));
    Equal("00" + "00DB0007" + "0003" + "00", Convert.ToHexString(LlrpGpioMessages.BuildSetGpo(3, false)));
    Throws<ArgumentOutOfRangeException>(() => LlrpGpioMessages.BuildSetGpo(0, true));
    // ReaderEventNotificationSpec (244) with EventNotificationState (245) for GPI 1, ROSpec 2 and AISpec 6.
    Equal(
        "00" + "00F40019" + "00F50007" + "0001" + "80" + "00F50007" + "0002" + "80" + "00F50007" + "0006" + "00",
        Convert.ToHexString(LlrpGpioMessages.BuildSetEventNotifications(gpi: true, rospec: true, aispec: false)));
}

static void DecodesReaderEvents()
{
    var data = Tlv(
        (LlrpParameterType)246,
        Tlv((LlrpParameterType)128, "0000000000002710") +
        Tlv((LlrpParameterType)248, "0003" + "80") +
        Tlv((LlrpParameterType)249, "00" + "000003E9" + "00000000") +
        Tlv((LlrpParameterType)254, "00" + "000003E9" + "0000"));
    var events = LlrpGpioMessages.DecodeEvents(new LlrpMessage(
        LlrpVersion.Version1_0_1, LlrpMessageType.ReaderEventNotification, 5, Convert.FromHexString(data)));
    Equal(3, events.Count);
    Equal("gpi", events[0].Kind);
    Equal((ushort)3, events[0].Port!.Value);
    Equal(true, events[0].High!.Value);
    Equal(10000UL, events[0].TimestampMicroseconds!.Value);
    Equal("rospec", events[1].Kind);
    Equal("start", events[1].Name);
    Equal(1001u, events[1].RoSpecId!.Value);
    Equal("aispec", events[2].Kind);
    Equal((ushort)0, events[2].SpecIndex!.Value);

    var low = Tlv((LlrpParameterType)246, Tlv((LlrpParameterType)129, "0000000000000001") + Tlv((LlrpParameterType)248, "0002" + "00"));
    Equal(false, LlrpGpioMessages.DecodeEvents(new LlrpMessage(
        LlrpVersion.Version1_0_1, LlrpMessageType.ReaderEventNotification, 6, Convert.FromHexString(low)))[0].High!.Value);
    // A GPIEvent that is too short is a protocol error, not silence.
    Throws<LlrpProtocolException>(() => LlrpGpioMessages.DecodeEvents(new LlrpMessage(
        LlrpVersion.Version1_0_1, LlrpMessageType.ReaderEventNotification, 7,
        Convert.FromHexString(Tlv((LlrpParameterType)246, Tlv((LlrpParameterType)248, "0002"))))));
}

static void SessionReadsAndSwitchesGpio()
{
    var connection = new SimulatedLlrpConnection();
    var session = new LlrpReaderSession(connection);
    try
    {
        session.ConnectAsync(new ReaderEndpoint("gpio-reader")).GetAwaiter().GetResult();
        session.InitializeAsync(TimeSpan.FromSeconds(1)).GetAwaiter().GetResult();
        var gpio = session.GetGpioAsync(TimeSpan.FromSeconds(1)).GetAwaiter().GetResult();
        Equal(2, gpio.Inputs.Count);   // the stub's capabilities say two inputs and three outputs
        Equal(3, gpio.Outputs.Count);
        session.SetGpoAsync(2, true, TimeSpan.FromSeconds(1)).GetAwaiter().GetResult();
        var set = connection.SentMessages.Last(message => message.Type == LlrpMessageType.SetReaderConfig);
        Equal("00" + "00DB0007" + "0002" + "80", Convert.ToHexString(set.Payload.Span));
        session.SetEventNotificationsAsync(true, true, true, TimeSpan.FromSeconds(1)).GetAwaiter().GetResult();
        Equal(2, connection.SentMessages.Count(message => message.Type == LlrpMessageType.SetReaderConfig));
    }
    finally
    {
        session.DisposeAsync().AsTask().GetAwaiter().GetResult();
    }
}

static void SessionRefusesMissingGpioPorts()
{
    var connection = new SimulatedLlrpConnection();
    var session = new LlrpReaderSession(connection);
    try
    {
        session.ConnectAsync(new ReaderEndpoint("gpio-reader")).GetAwaiter().GetResult();
        session.InitializeAsync(TimeSpan.FromSeconds(1)).GetAwaiter().GetResult();
        Throws<ArgumentOutOfRangeException>(() => session.SetGpoAsync(4, true, TimeSpan.FromSeconds(1)).GetAwaiter().GetResult());
        Throws<ArgumentOutOfRangeException>(() => session.SetGpoAsync(0, true, TimeSpan.FromSeconds(1)).GetAwaiter().GetResult());
        Equal(0, connection.SentMessages.Count(message => message.Type == LlrpMessageType.SetReaderConfig));
    }
    finally
    {
        session.DisposeAsync().AsTask().GetAwaiter().GetResult();
    }
}

static LlrpReaderSession OpenAccessSession(SimulatedLlrpConnection connection)
{
    var session = new LlrpReaderSession(connection);
    session.ConnectAsync(new ReaderEndpoint("access-reader")).GetAwaiter().GetResult();
    session.InitializeAsync(TimeSpan.FromSeconds(1)).GetAwaiter().GetResult();
    session.StartInventoryAsync(new InventoryPlan(1001, [1]), TimeSpan.FromSeconds(1)).GetAwaiter().GetResult();
    return session;
}

static TagAccessPlan TwoOperationPlan() => new(
    77,
    "300833B2DDD9014000000001",
    [new ReadOperation(9, TagMemoryBank.Tid, 0, 4), new WriteOperation(10, TagMemoryBank.User, 0, "11112222")],
    1,
    1001);

static void RunsTwoOperationsInOneAccessSpec()
{
    var connection = new SimulatedLlrpConnection();
    var session = OpenAccessSession(connection);
    try
    {
        var result = session.ExecuteAccessAsync(TwoOperationPlan(), TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1)).GetAwaiter().GetResult();
        Equal((uint)77, result.AccessSpecId);
        Equal("300833B2DDD9014000000001", result.Epc);
        Equal("E28068940000502D", result.Results.Single(r => r.Kind == "read").DataHex);
        var adds = connection.SentMessages.Where(m => m.Type == LlrpMessageType.AddAccessSpec).ToArray();
        Equal(1, adds.Length);
        var accessSpec = LlrpTlvParameterCodec.DecodeMany(adds[0].Payload.Span).Single();
        var parts = LlrpTlvParameterCodec.DecodeMany(accessSpec.Value.Span[12..]);
        var command = LlrpTlvParameterCodec.DecodeMany(parts[1].Value.Span);
        Equal(1, command.Count(p => p.Type == (ushort)LlrpParameterType.C1G2Read));
        Equal(1, command.Count(p => p.Type == (ushort)LlrpParameterType.C1G2Write));
        Equal(1, connection.SentMessages.Count(m => m.Type == LlrpMessageType.DeleteAccessSpec));
    }
    finally
    {
        session.DisposeAsync().AsTask().GetAwaiter().GetResult();
    }
}

static void RefusedAccessSpecLeavesNothing()
{
    var connection = new SimulatedLlrpConnection { AddAccessSpecFails = true };
    var session = OpenAccessSession(connection);
    try
    {
        Throws<LlrpProtocolException>(() =>
            session.ExecuteAccessAsync(TwoOperationPlan(), TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1)).GetAwaiter().GetResult());
        Equal(0, connection.SentMessages.Count(m => m.Type == LlrpMessageType.EnableAccessSpec));
        Equal(0, connection.SentMessages.Count(m => m.Type == LlrpMessageType.DeleteAccessSpec));
        // The same AccessSpecID can be used again: nothing stayed pending.
        connection.AddAccessSpecFails = false;
        var result = session.ExecuteAccessAsync(TwoOperationPlan(), TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(1)).GetAwaiter().GetResult();
        Equal("300833B2DDD9014000000001", result.Epc);
    }
    finally
    {
        session.DisposeAsync().AsTask().GetAwaiter().GetResult();
    }
}

static void MissingAccessReportDeletesTheSpec()
{
    var connection = new SimulatedLlrpConnection { SilentAccessReport = true };
    var session = OpenAccessSession(connection);
    try
    {
        Throws<TimeoutException>(() =>
            session.ExecuteAccessAsync(TwoOperationPlan(), TimeSpan.FromSeconds(1), TimeSpan.FromMilliseconds(200)).GetAwaiter().GetResult());
        Equal(1, connection.SentMessages.Count(m => m.Type == LlrpMessageType.DeleteAccessSpec));
    }
    finally
    {
        session.DisposeAsync().AsTask().GetAwaiter().GetResult();
    }
}

static void TracesEveryMessageAsOneJsonLine()
{
    var inner = new SimulatedLlrpConnection();
    var writer = new StringWriter();
    var traced = new TracingLlrpConnection(inner, writer, () => new DateTimeOffset(2026, 12, 14, 16, 30, 0, 123, TimeSpan.Zero));
    var request = new LlrpMessage(LlrpVersion.Version1_1, LlrpMessageType.GetReaderCapabilities, 7, new byte[] { 0 });
    traced.ConnectAsync("traced-reader").AsTask().GetAwaiter().GetResult();
    traced.SendAsync(request).AsTask().GetAwaiter().GetResult();
    var response = traced.ReceiveAsync().AsTask().GetAwaiter().GetResult();
    Equal(LlrpMessageType.GetReaderCapabilitiesResponse, response.Type);
    traced.DisposeAsync().AsTask().GetAwaiter().GetResult();

    var lines = writer.ToString().Split('\n', StringSplitOptions.RemoveEmptyEntries);
    Equal(2, lines.Length);
    var sent = Convert.ToHexString(LlrpMessageCodec.Encode(request)).ToLowerInvariant();
    var received = Convert.ToHexString(LlrpMessageCodec.Encode(response)).ToLowerInvariant();
    Equal("{\"t\":\"2026-12-14T16:30:00.123Z\",\"dir\":\"tx\",\"hex\":\"" + sent + "\"}", lines[0]);
    Equal("{\"t\":\"2026-12-14T16:30:00.123Z\",\"dir\":\"rx\",\"hex\":\"" + received + "\"}", lines[1]);
}

static void ValidatesAccessPlans()
{
    const string epc = "A1A1A1A1A1A1A1A1A1A1A1A1";
    TagAccessPlan Plan(params TagOperation[] operations) => new(7, epc, operations);
    var read = new ReadOperation(1, TagMemoryBank.Tid, 0, 6);
    var write = new WriteOperation(2, TagMemoryBank.User, 0, "CAFEBEEF");
    var lockUser = new LockOperation(3, [new LockSetting(LockField.User, LockPrivilege.Unlock)]);
    var kill = new KillOperation(4, 0x11111111);

    Plan(read).Validate();
    Plan(read, write, lockUser, kill).Validate();
    Plan(new ReadOperation(1, TagMemoryBank.Epc, 2, 31)).Validate();
    Plan(new WriteOperation(1, TagMemoryBank.User, 0, new string('A', 128))).Validate();
    Plan(new LockOperation(1, Enum.GetValues<LockField>().Select(field => new LockSetting(field, LockPrivilege.ReadWrite)).ToArray())).Validate();
    new TagAccessPlan(7, "A1 A1:A1-A1", [read]).Validate();

    Throws<ArgumentOutOfRangeException>(() => (Plan(read) with { AccessSpecId = 0 }).Validate());
    Throws<ArgumentException>(() => (Plan(read) with { Epc = "ABC" }).Validate());
    Throws<ArgumentException>(() => Plan().Validate());
    Throws<ArgumentException>(() => Plan(read, write, lockUser, kill, new ReadOperation(5, TagMemoryBank.Epc, 0, 1)).Validate());
    Throws<ArgumentException>(() => Plan(read, read).Validate());
    Throws<ArgumentException>(() => Plan(read with { OpSpecId = 0 }).Validate());
    Throws<ArgumentOutOfRangeException>(() => Plan(read with { WordCount = 0 }).Validate());
    Throws<ArgumentOutOfRangeException>(() => Plan(read with { WordCount = 32 }).Validate());
    Throws<ArgumentOutOfRangeException>(() => Plan(read with { Bank = (TagMemoryBank)4 }).Validate());
    Throws<ArgumentException>(() => Plan(write with { DataHex = "CAFEBE" }).Validate());
    Throws<ArgumentOutOfRangeException>(() => Plan(write with { DataHex = new string('A', 132) }).Validate());
    Throws<ArgumentException>(() => Plan(write with { DataHex = "XYZZ" }).Validate());
    Throws<ArgumentException>(() => Plan(lockUser with { Locks = [] }).Validate());
    Throws<ArgumentException>(() => Plan(lockUser with { Locks = [new LockSetting(LockField.User, LockPrivilege.Unlock), new LockSetting(LockField.User, LockPrivilege.PermaLock)] }).Validate());
    Throws<ArgumentException>(() => Plan(lockUser with { Locks = [new LockSetting(LockField.User, (LockPrivilege)4)] }).Validate());
    Throws<ArgumentException>(() => Plan(kill with { KillPassword = 0 }).Validate());

    True(!Plan(read).ChangesTag && Plan(read, write).ChangesTag && Plan(kill).Kills && !Plan(write).Kills, "ChangesTag or Kills is wrong.");
    Equal("memory locked", TagAccessCodes.Name("write", 2));
    Equal("no response from the tag", TagAccessCodes.Name("read", 2));
    Equal("no response from the tag", TagAccessCodes.Name("write", 5));
    Equal("no response from the tag", TagAccessCodes.Name("lock", 3));
    Equal("no response from the tag", TagAccessCodes.Name("kill", 4));
    True(TagAccessCodes.Name("read", 7) is null && TagAccessCodes.Name("lock", 5) is null, "An undefined code has a name.");
}

static string OperationHex(TagAccessPlan plan, LlrpParameterType type)
{
    var accessSpec = LlrpTlvParameterCodec.DecodeMany(LlrpAccessMessageBuilder.BuildAddAccessSpec(plan).Span).Single();
    var parts = LlrpTlvParameterCodec.DecodeMany(accessSpec.Value.Span[12..]);
    var command = parts.Single(part => part.Type == (ushort)LlrpParameterType.AccessCommand);
    var operation = LlrpTlvParameterCodec.DecodeMany(command.Value.Span).Single(part => part.Type == (ushort)type);
    return Convert.ToHexString(LlrpTlvParameterCodec.Encode(operation));
}

static void EncodesTagOperationsLikeThePicoVectors()
{
    // The expected bytes are the OpSpec parameters of the ADD_ACCESSSPEC vectors that the Pico reader's library accepts
    // (firmware_v2/libs/llrp/tests/llrp_vectors_access.h: ok_read_epc, ok_write_user, ok_lock_five_payloads, ok_kill), which
    // were made by an independent Python implementation written from the figures of the standard.
    const string epc = "A1A1A1A1A1A1A1A1A1A1A1A1";
    TagAccessPlan Plan(TagOperation operation) => new(1, epc, [operation]);
    Equal("0155000F" + "0001" + "00000000" + "40" + "0002" + "0006",
        OperationHex(Plan(new ReadOperation(1, TagMemoryBank.Epc, 2, 6)), LlrpParameterType.C1G2Read));
    Equal("01560013" + "0002" + "DEADBEEF" + "C0" + "0000" + "0002" + "11112222",
        OperationHex(Plan(new WriteOperation(2, TagMemoryBank.User, 0, "11112222", 0xDEADBEEF)), LlrpParameterType.C1G2Write));
    Equal("01580028" + "0004" + "0000CAFE" + "01590006" + "0000" + "01590006" + "0101" + "01590006" + "0202" + "01590006" + "0303" + "01590006" + "0104",
        OperationHex(Plan(new LockOperation(4, [
            new LockSetting(LockField.KillPassword, LockPrivilege.ReadWrite),
            new LockSetting(LockField.AccessPassword, LockPrivilege.PermaLock),
            new LockSetting(LockField.Epc, LockPrivilege.PermaUnlock),
            new LockSetting(LockField.Tid, LockPrivilege.Unlock),
            new LockSetting(LockField.User, LockPrivilege.PermaLock)], 0xCAFE)), LlrpParameterType.C1G2Lock));
    Equal("0157000A" + "0003" + "12345678",
        OperationHex(Plan(new KillOperation(3, 0x12345678)), LlrpParameterType.C1G2Kill));

    // Four operations in one AccessSpec keep their order after the tag spec.
    var accessSpec = LlrpTlvParameterCodec.DecodeMany(LlrpAccessMessageBuilder.BuildAddAccessSpec(new TagAccessPlan(9, epc, [
        new ReadOperation(1, TagMemoryBank.Tid, 0, 6),
        new WriteOperation(2, TagMemoryBank.User, 0, "CAFE"),
        new LockOperation(3, [new LockSetting(LockField.User, LockPrivilege.Unlock)]),
        new KillOperation(4, 1)])).Span).Single();
    var command = LlrpTlvParameterCodec.DecodeMany(accessSpec.Value.Span[12..]).Single(part => part.Type == (ushort)LlrpParameterType.AccessCommand);
    var types = LlrpTlvParameterCodec.DecodeMany(command.Value.Span).Select(part => part.Type).ToArray();
    True(types.SequenceEqual(new[]
    {
        (ushort)LlrpParameterType.C1G2TagSpec, (ushort)LlrpParameterType.C1G2Read, (ushort)LlrpParameterType.C1G2Write,
        (ushort)LlrpParameterType.C1G2Lock, (ushort)LlrpParameterType.C1G2Kill
    }), "The operations are not in order after the tag spec.");
}

static byte[] AccessReport(string epcAndSpecHex, params string[] resultsHex)
{
    var inner = epcAndSpecHex + string.Concat(resultsHex);
    return Convert.FromHexString(Tlv(LlrpParameterType.TagReportData, inner));
}

static LlrpMessage ReportMessage(byte[] payload) => new(LlrpVersion.Version1_0_1, LlrpMessageType.RoAccessReport, 1, payload);

static string ReportHead() => "8D" + "300833B2DDD9014000000001" + "90" + "00000007";

static void DecodesAccessResults()
{
    var report = AccessReport(
        ReportHead(),
        Tlv(LlrpParameterType.C1G2ReadOpSpecResult, "00" + "0001" + "0002" + "11001101"),
        Tlv(LlrpParameterType.C1G2WriteOpSpecResult, "00" + "0002" + "0002"),
        Tlv(LlrpParameterType.C1G2LockOpSpecResult, "00" + "0003"),
        Tlv(LlrpParameterType.C1G2KillOpSpecResult, "04" + "0004"));
    var decoded = LlrpAccessResultDecoder.Decode(ReportMessage(report)).Single();
    Equal((uint)7, decoded.AccessSpecId);
    Equal("300833B2DDD9014000000001", decoded.Epc);
    Equal(4, decoded.Results.Count);
    Equal("read", decoded.Results[0].Kind);
    Equal("11001101", decoded.Results[0].DataHex);
    Equal((ushort)2, decoded.Results[0].Words);
    Equal("write", decoded.Results[1].Kind);
    Equal((ushort)2, decoded.Results[1].Words);
    Equal("lock", decoded.Results[2].Kind);
    Equal("success", decoded.Results[2].CodeName);
    Equal("kill", decoded.Results[3].Kind);
    Equal((byte)4, decoded.Results[3].Code);
    Equal("no response from the tag", decoded.Results[3].CodeName);
    True(decoded.Results.Select(result => result.OpSpecId).SequenceEqual(new ushort[] { 1, 2, 3, 4 }), "The results are not in the order of the operations.");

    // A failed read carries no data, and a plain inventory report carries no results at all.
    var failed = LlrpAccessResultDecoder.Decode(ReportMessage(AccessReport(
        ReportHead(), Tlv(LlrpParameterType.C1G2ReadOpSpecResult, "05" + "0001" + "0000")))).Single();
    Equal("memory locked", failed.Results.Single().CodeName);
    True(failed.Results.Single().DataHex is null, "A failed read has data.");
    Equal(0, LlrpAccessResultDecoder.Decode(ReportMessage(AccessReport(ReportHead()))).Count);

    // The TID view still sees the read.
    var tid = LlrpTidReadResultDecoder.Decode(ReportMessage(report)).Single();
    Equal(TidReadStatus.Success, tid.Status);
    Equal("11001101", tid.Tid);
}

static void RefusesDamagedAccessResults()
{
    LlrpMessage Report(params string[] results) => ReportMessage(AccessReport(ReportHead(), results));
    Throws<LlrpProtocolException>(() => LlrpAccessResultDecoder.Decode(Report(Tlv(LlrpParameterType.C1G2ReadOpSpecResult, "00" + "0001" + "0002" + "1100"))));
    Throws<LlrpProtocolException>(() => LlrpAccessResultDecoder.Decode(Report(Tlv(LlrpParameterType.C1G2ReadOpSpecResult, "07" + "0001" + "0000"))));
    Throws<LlrpProtocolException>(() => LlrpAccessResultDecoder.Decode(Report(Tlv(LlrpParameterType.C1G2WriteOpSpecResult, "07" + "0001" + "0000"))));
    Throws<LlrpProtocolException>(() => LlrpAccessResultDecoder.Decode(Report(Tlv(LlrpParameterType.C1G2LockOpSpecResult, "05" + "0001"))));
    Throws<LlrpProtocolException>(() => LlrpAccessResultDecoder.Decode(Report(Tlv(LlrpParameterType.C1G2KillOpSpecResult, "06" + "0001"))));
    Throws<LlrpProtocolException>(() => LlrpAccessResultDecoder.Decode(Report(Tlv(LlrpParameterType.C1G2KillOpSpecResult, "00"))));
    Throws<LlrpProtocolException>(() => LlrpAccessResultDecoder.Decode(Report(Tlv(LlrpParameterType.C1G2LockOpSpecResult, "00" + "0001" + "00"))));
    // No AccessSpecID: the report cannot be tied to a request.
    Throws<LlrpProtocolException>(() => LlrpAccessResultDecoder.Decode(ReportMessage(AccessReport(
        "8D" + "300833B2DDD9014000000001", Tlv(LlrpParameterType.C1G2LockOpSpecResult, "00" + "0001")))));
    Throws<LlrpProtocolException>(() => LlrpAccessResultDecoder.Decode(
        new LlrpMessage(LlrpVersion.Version1_0_1, LlrpMessageType.GetReaderConfigResponse, 1, ReadOnlyMemory<byte>.Empty)));
}

static void AsksForAccessSpecId()
{
    var report = DecodeRoSpec(new InventoryPlan(1, [1])).Report;
    var selector = LlrpTlvParameterCodec.DecodeMany(report.Value.Span[3..]).Single(
        parameter => parameter.Type == (ushort)LlrpParameterType.TagReportContentSelector);
    Equal((ushort)0x97C0, BinaryPrimitives.ReadUInt16BigEndian(selector.Value.Span));
}

static void TraceHidesAccessPasswords()
{
    // A Write of one word with the access password DEADBEEF, an unrelated Read with 01020304 and a Kill with 0BADF00D.
    var write = Tlv(LlrpParameterType.C1G2Write, "0002" + "DEADBEEF" + "C0" + "0000" + "0001" + "CAFE");
    var read = Tlv(LlrpParameterType.C1G2Read, "0003" + "01020304" + "80" + "0000" + "0002");
    var kill = Tlv(LlrpParameterType.C1G2Kill, "0004" + "0BADF00D");
    var command = Tlv(LlrpParameterType.AccessCommand, write + read + kill);
    var spec = Tlv(LlrpParameterType.AccessSpec, "00000007" + "0001" + "01" + "00" + "00000001" + command);
    var message = new LlrpMessage(LlrpVersion.Version1_0_1, LlrpMessageType.AddAccessSpec, 5, Convert.FromHexString(spec));

    var inner = new SimulatedLlrpConnection();
    var writer = new StringWriter();
    var traced = new TracingLlrpConnection(inner, writer, () => new DateTimeOffset(2026, 12, 16, 9, 0, 0, TimeSpan.Zero));
    traced.ConnectAsync("traced-reader").AsTask().GetAwaiter().GetResult();
    traced.SendAsync(message).AsTask().GetAwaiter().GetResult();
    traced.DisposeAsync().AsTask().GetAwaiter().GetResult();

    var line = writer.ToString().ToLowerInvariant();
    True(!line.Contains("deadbeef") && !line.Contains("01020304") && !line.Contains("0badf00d"), "A password reached the trace.");
    var expected = Tlv(LlrpParameterType.AccessSpec, "00000007" + "0001" + "01" + "00" + "00000001" + Tlv(
        LlrpParameterType.AccessCommand,
        Tlv(LlrpParameterType.C1G2Write, "0002" + "00000000" + "C0" + "0000" + "0001" + "CAFE") +
        Tlv(LlrpParameterType.C1G2Read, "0003" + "00000000" + "80" + "0000" + "0002") +
        Tlv(LlrpParameterType.C1G2Kill, "0004" + "00000000")));
    True(line.Contains(Convert.ToHexString(LlrpMessageCodec.Encode(message with { Payload = Convert.FromHexString(expected) })).ToLowerInvariant()),
        "The traced message is not the original with its passwords zeroed.");
    // The message that was sent is not changed.
    True(inner.SentMessages.Single().Payload.Span.SequenceEqual(message.Payload.Span), "The sent message was changed.");
    True(Convert.ToHexString(message.Payload.Span).Contains("DEADBEEF"), "The original lost its password.");
}

static string Tlv(LlrpParameterType type, string valueHex)
{
    var value = Convert.FromHexString(valueHex);
    return Convert.ToHexString(LlrpTlvParameterCodec.Encode(new LlrpTlvParameter((ushort)type, value)));
}

static (LlrpTlvParameter RoSpec, IReadOnlyList<LlrpTlvParameter> Boundary, IReadOnlyList<LlrpTlvParameter> AiChildren, LlrpTlvParameter Report)
    DecodeRoSpec(InventoryPlan plan)
{
    var roSpec = LlrpTlvParameterCodec.DecodeMany(LlrpInventoryMessageBuilder.BuildAddRoSpec(plan).Span).Single();
    var children = LlrpTlvParameterCodec.DecodeMany(roSpec.Value.Span[6..]);
    var boundary = LlrpTlvParameterCodec.DecodeMany(
        children.Single(parameter => parameter.Type == (ushort)LlrpParameterType.RoBoundarySpec).Value.Span);
    var aiSpec = children.Single(parameter => parameter.Type == (ushort)LlrpParameterType.AiSpec);
    var aiChildren = LlrpTlvParameterCodec.DecodeMany(aiSpec.Value.Span[(2 + (plan.EffectiveAntennaIds.Count * 2))..]);
    var report = children.Single(parameter => parameter.Type == (ushort)LlrpParameterType.RoReportSpec);
    return (roSpec, boundary, aiChildren, report);
}

static void EncodesPeriodicStart()
{
    var immediate = DecodeRoSpec(new InventoryPlan(1, [1]));
    var immediateStart = immediate.Boundary.Single(parameter => parameter.Type == (ushort)LlrpParameterType.RoSpecStartTrigger);
    Equal(1, immediateStart.Value.Length);
    Equal((byte)0, immediateStart.Value.Span[0]);

    var periodic = DecodeRoSpec(new InventoryPlan(2, [1], PeriodicStart: new PeriodicStart(500, 4_000)));
    var start = periodic.Boundary.Single(parameter => parameter.Type == (ushort)LlrpParameterType.RoSpecStartTrigger);
    Equal((byte)2, start.Value.Span[0]);
    var value = LlrpTlvParameterCodec.DecodeMany(start.Value.Span[1..]).Single();
    Equal((ushort)LlrpParameterType.PeriodicTriggerValue, value.Type);
    Equal(8, value.Value.Length);
    Equal((uint)500, BinaryPrimitives.ReadUInt32BigEndian(value.Value.Span));
    Equal((uint)4_000, BinaryPrimitives.ReadUInt32BigEndian(value.Value.Span[4..]));
    Throws<ArgumentOutOfRangeException>(() => LlrpInventoryMessageBuilder.BuildAddRoSpec(
        new InventoryPlan(3, [1], PeriodicStart: new PeriodicStart(0, 0))));
}

static void EncodesAiSpecStopTriggers()
{
    var none = DecodeRoSpec(new InventoryPlan(1, [1])).AiChildren
        .Single(parameter => parameter.Type == (ushort)LlrpParameterType.AiSpecStopTrigger);
    True(none.Value.Span.SequenceEqual(new byte[5]), "The default AISpec stop must stay the null trigger.");

    var duration = DecodeRoSpec(new InventoryPlan(2, [1], AiStop: new AiSpecStop(AiSpecStopKind.Duration, 2_500))).AiChildren
        .Single(parameter => parameter.Type == (ushort)LlrpParameterType.AiSpecStopTrigger);
    Equal((byte)1, duration.Value.Span[0]);
    Equal((uint)2_500, BinaryPrimitives.ReadUInt32BigEndian(duration.Value.Span[1..]));
    Equal(5, duration.Value.Length);

    var observation = new TagObservationStop(TagObservationKind.NTagsOrTimeout, NumberOfTags: 3, TimeoutMilliseconds: 1_500);
    var tags = DecodeRoSpec(new InventoryPlan(3, [1, 2], AiStop: new AiSpecStop(AiSpecStopKind.TagObservation, TagObservation: observation))).AiChildren
        .Single(parameter => parameter.Type == (ushort)LlrpParameterType.AiSpecStopTrigger);
    Equal((byte)3, tags.Value.Span[0]);
    var nested = LlrpTlvParameterCodec.DecodeMany(tags.Value.Span[5..]).Single();
    Equal((ushort)LlrpParameterType.TagObservationTrigger, nested.Type);
    Equal(12, nested.Value.Length);
    Equal((byte)0, nested.Value.Span[0]);
    Equal((ushort)3, BinaryPrimitives.ReadUInt16BigEndian(nested.Value.Span[2..]));
    Equal((ushort)0, BinaryPrimitives.ReadUInt16BigEndian(nested.Value.Span[4..]));
    Equal((ushort)0, BinaryPrimitives.ReadUInt16BigEndian(nested.Value.Span[6..]));
    Equal((uint)1_500, BinaryPrimitives.ReadUInt32BigEndian(nested.Value.Span[8..]));

    var idle = new TagObservationStop(TagObservationKind.IdleTimeOrTimeout, IdleMilliseconds: 400, TimeoutMilliseconds: 5_000);
    var quiet = DecodeRoSpec(new InventoryPlan(4, [1], AiStop: new AiSpecStop(AiSpecStopKind.TagObservation, TagObservation: idle))).AiChildren
        .Single(parameter => parameter.Type == (ushort)LlrpParameterType.AiSpecStopTrigger);
    var quietValue = LlrpTlvParameterCodec.DecodeMany(quiet.Value.Span[5..]).Single();
    Equal((byte)1, quietValue.Value.Span[0]);
    Equal((ushort)400, BinaryPrimitives.ReadUInt16BigEndian(quietValue.Value.Span[6..]));

    Throws<ArgumentOutOfRangeException>(() => LlrpInventoryMessageBuilder.BuildAddRoSpec(
        new InventoryPlan(5, [1], AiStop: new AiSpecStop(AiSpecStopKind.Duration, 0))));
    Throws<ArgumentOutOfRangeException>(() => LlrpInventoryMessageBuilder.BuildAddRoSpec(
        new InventoryPlan(6, [1], AiStop: new AiSpecStop(AiSpecStopKind.TagObservation))));
    Throws<ArgumentOutOfRangeException>(() => LlrpInventoryMessageBuilder.BuildAddRoSpec(
        new InventoryPlan(7, [1], AiStop: new AiSpecStop(
            AiSpecStopKind.TagObservation,
            TagObservation: new TagObservationStop(TagObservationKind.NTagsOrTimeout, NumberOfTags: 0, TimeoutMilliseconds: 100)))));
}

static void EncodesReportTriggers()
{
    var defaultReport = DecodeRoSpec(new InventoryPlan(1, [1], ReportEveryTags: 4)).Report;
    Equal((byte)1, defaultReport.Value.Span[0]);
    Equal((ushort)4, BinaryPrimitives.ReadUInt16BigEndian(defaultReport.Value.Span[1..]));
    var endOfRoSpec = DecodeRoSpec(new InventoryPlan(2, [1], ReportTrigger: RoReportTrigger.UponNTagsOrEndOfRoSpec)).Report;
    Equal((byte)2, endOfRoSpec.Value.Span[0]);
    var none = DecodeRoSpec(new InventoryPlan(3, [1], ReportTrigger: RoReportTrigger.None)).Report;
    Equal((byte)0, none.Value.Span[0]);
    Throws<ArgumentOutOfRangeException>(() => LlrpInventoryMessageBuilder.BuildAddRoSpec(
        new InventoryPlan(4, [1], ReportTrigger: (RoReportTrigger)9)));
}

static void DoesNotStartAPeriodicRoSpecItself()
{
    var connection = new SimulatedLlrpConnection();
    var session = new LlrpReaderSession(connection);
    try
    {
        session.ConnectAsync(new ReaderEndpoint("periodic-reader")).GetAwaiter().GetResult();
        session.InitializeAsync(TimeSpan.FromSeconds(1)).GetAwaiter().GetResult();
        session.StartInventoryAsync(
            new InventoryPlan(11, [1], PeriodicStart: new PeriodicStart(0, 2_000)),
            TimeSpan.FromSeconds(1)).GetAwaiter().GetResult();
        var sent = connection.SentMessages.Select(message => message.Type).ToArray();
        True(sent.Contains(LlrpMessageType.AddRoSpec), "The periodic ROSpec was not added.");
        True(sent.Contains(LlrpMessageType.EnableRoSpec), "The periodic ROSpec was not enabled.");
        True(!sent.Contains(LlrpMessageType.StartRoSpec), "A periodic ROSpec starts by its trigger, not by START_ROSPEC.");
        Equal(1, session.ActiveRoSpecIds.Count);
    }
    finally
    {
        session.DisposeAsync().AsTask().GetAwaiter().GetResult();
    }
}

static void CleansUpARoSpecThatEndedByItself()
{
    // A ROSpec whose AISpec stopped on its own trigger is no longer running: the reader refuses STOP_ROSPEC for it.
    var connection = new SimulatedLlrpConnection(stopRoSpecFails: true);
    var session = new LlrpReaderSession(connection);
    try
    {
        session.ConnectAsync(new ReaderEndpoint("ended-reader")).GetAwaiter().GetResult();
        session.InitializeAsync(TimeSpan.FromSeconds(1)).GetAwaiter().GetResult();
        session.StartInventoryAsync(
            new InventoryPlan(21, [1], AiStop: new AiSpecStop(AiSpecStopKind.Duration, 500)),
            TimeSpan.FromSeconds(1)).GetAwaiter().GetResult();
        session.StopInventoryAsync(21, TimeSpan.FromSeconds(1)).GetAwaiter().GetResult();
        var sent = connection.SentMessages.Select(message => message.Type).ToArray();
        True(sent.Contains(LlrpMessageType.StopRoSpec), "STOP_ROSPEC was not tried.");
        True(sent.Contains(LlrpMessageType.DisableRoSpec), "The ROSpec was not disabled after a refused stop.");
        True(sent.Contains(LlrpMessageType.DeleteRoSpec), "The ROSpec was not deleted after a refused stop.");
        Equal(0, session.ActiveRoSpecIds.Count);
    }
    finally
    {
        session.DisposeAsync().AsTask().GetAwaiter().GetResult();
    }
}

static void Equal<T>(T expected, T actual)
{
    if (!EqualityComparer<T>.Default.Equals(expected, actual))
    {
        throw new InvalidOperationException($"Expected {expected}, got {actual}.");
    }
}

static void True(bool condition, string message)
{
    if (!condition)
    {
        throw new InvalidOperationException(message);
    }
}

static TException Throws<TException>(Action action) where TException : Exception
{
    try
    {
        action();
    }
    catch (TException exception)
    {
        return exception;
    }

    throw new InvalidOperationException($"Expected {typeof(TException).Name}.");
}

sealed class SimulatedLlrpConnection : ILlrpConnection
{
    private readonly Channel<LlrpMessage> _responses = Channel.CreateUnbounded<LlrpMessage>();
    private readonly bool _legacyVersionOnly;
    private readonly bool _stopRoSpecFails;

    public SimulatedLlrpConnection(bool legacyVersionOnly = false, bool stopRoSpecFails = false)
    {
        _legacyVersionOnly = legacyVersionOnly;
        _stopRoSpecFails = stopRoSpecFails;
    }

    public bool IsConnected { get; private set; }
    public List<LlrpMessage> SentMessages { get; } = [];
    /// <summary>Delivers a message the way a reader would send it unasked.</summary>
    public void Push(LlrpMessage message) => _responses.Writer.TryWrite(message);

    public bool AddAccessSpecFails { get; set; }
    public bool SilentAccessReport { get; set; }

    public ValueTask ConnectAsync(string host, int port = 5084, CancellationToken cancellationToken = default)
    {
        IsConnected = true;
        return ValueTask.CompletedTask;
    }

    public ValueTask SendAsync(LlrpMessage message, CancellationToken cancellationToken = default)
    {
        SentMessages.Add(message);
        var response = message.Type switch
        {
            LlrpMessageType.GetSupportedVersion when _legacyVersionOnly => new LlrpMessage(
                LlrpVersion.Version1_1,
                LlrpMessageType.ErrorMessage,
                message.MessageId,
                BuildStatus(LlrpStatusCode.UnsupportedVersion)),
            LlrpMessageType.GetSupportedVersion => new LlrpMessage(
                LlrpVersion.Version1_1,
                LlrpMessageType.GetSupportedVersionResponse,
                message.MessageId,
                BuildVersionResponse()),
            LlrpMessageType.SetProtocolVersion => new LlrpMessage(
                LlrpVersion.Version1_1,
                LlrpMessageType.SetProtocolVersionResponse,
                message.MessageId,
                BuildSuccessStatus()),
            LlrpMessageType.GetReaderCapabilities => new LlrpMessage(
                LlrpVersion.Version1_1,
                LlrpMessageType.GetReaderCapabilitiesResponse,
                message.MessageId,
                BuildCapabilitiesResponse()),
            LlrpMessageType.GetRoSpecs => new LlrpMessage(
                message.Version,
                LlrpMessageType.GetRoSpecsResponse,
                message.MessageId,
                BuildSuccessStatus()),
            LlrpMessageType.GetReaderConfig when message.Payload.Span[2] == 9 => new LlrpMessage(
                message.Version,
                LlrpMessageType.GetReaderConfigResponse,
                message.MessageId,
                BuildSuccessStatus().Concat(Enumerable.Range(1, 2).SelectMany(port => LlrpTlvParameterCodec.Encode(
                    new LlrpTlvParameter(225, new byte[] { 0, (byte)port, 0x80, 0 })))).ToArray()),
            LlrpMessageType.GetReaderConfig when message.Payload.Span[2] == 10 => new LlrpMessage(
                message.Version,
                LlrpMessageType.GetReaderConfigResponse,
                message.MessageId,
                BuildSuccessStatus().Concat(Enumerable.Range(1, 3).SelectMany(port => LlrpTlvParameterCodec.Encode(
                    new LlrpTlvParameter(219, new byte[] { 0, (byte)port, 0 })))).ToArray()),
            LlrpMessageType.GetReaderConfig => new LlrpMessage(
                message.Version,
                LlrpMessageType.GetReaderConfigResponse,
                message.MessageId,
                BuildAntennaPropertiesResponse()),
            LlrpMessageType.SetReaderConfig => BuildSuccessResponse(message, LlrpMessageType.SetReaderConfigResponse),
            LlrpMessageType.AddRoSpec => BuildSuccessResponse(message, LlrpMessageType.AddRoSpecResponse),
            LlrpMessageType.EnableRoSpec => BuildSuccessResponse(message, LlrpMessageType.EnableRoSpecResponse),
            LlrpMessageType.StartRoSpec => BuildSuccessResponse(message, LlrpMessageType.StartRoSpecResponse),
            LlrpMessageType.StopRoSpec when _stopRoSpecFails => new LlrpMessage(
                message.Version,
                LlrpMessageType.StopRoSpecResponse,
                message.MessageId,
                BuildStatus(LlrpStatusCode.DeviceError)),
            LlrpMessageType.StopRoSpec => BuildSuccessResponse(message, LlrpMessageType.StopRoSpecResponse),
            LlrpMessageType.DisableRoSpec => BuildSuccessResponse(message, LlrpMessageType.DisableRoSpecResponse),
            LlrpMessageType.DeleteRoSpec => BuildSuccessResponse(message, LlrpMessageType.DeleteRoSpecResponse),
            LlrpMessageType.AddAccessSpec when AddAccessSpecFails => new LlrpMessage(
                message.Version,
                LlrpMessageType.AddAccessSpecResponse,
                message.MessageId,
                BuildStatus(LlrpStatusCode.DeviceError)),
            LlrpMessageType.AddAccessSpec => BuildSuccessResponse(message, LlrpMessageType.AddAccessSpecResponse),
            LlrpMessageType.EnableAccessSpec => BuildSuccessResponse(message, LlrpMessageType.EnableAccessSpecResponse),
            LlrpMessageType.DeleteAccessSpec => BuildSuccessResponse(message, LlrpMessageType.DeleteAccessSpecResponse),
            _ => null
        };

        if (response is not null)
        {
            _responses.Writer.TryWrite(response);
        }

        if (message.Type is LlrpMessageType.StartRoSpec)
        {
            _responses.Writer.TryWrite(new LlrpMessage(
                message.Version,
                LlrpMessageType.RoAccessReport,
                9000,
                BuildTagReport()));
        }
        if (message.Type is LlrpMessageType.EnableAccessSpec && !SilentAccessReport)
        {
            _responses.Writer.TryWrite(new LlrpMessage(
                message.Version,
                LlrpMessageType.RoAccessReport,
                9001,
                BuildTidReport()));
        }

        return ValueTask.CompletedTask;
    }

    public ValueTask<LlrpMessage> ReceiveAsync(CancellationToken cancellationToken = default) =>
        _responses.Reader.ReadAsync(cancellationToken);

    public ValueTask DisposeAsync()
    {
        IsConnected = false;
        _responses.Writer.TryComplete();
        return ValueTask.CompletedTask;
    }

    private static byte[] BuildVersionResponse()
    {
        var status = BuildSuccessStatus();
        var bytes = new byte[2 + status.Length];
        bytes[0] = (byte)LlrpVersion.Version1_0_1;
        bytes[1] = (byte)LlrpVersion.Version1_1;
        status.CopyTo(bytes, 2);
        return bytes;
    }

    private static LlrpMessage BuildSuccessResponse(LlrpMessage request, LlrpMessageType responseType) =>
        new(request.Version, responseType, request.MessageId, BuildSuccessStatus());

    private static byte[] BuildTagReport()
    {
        var epc = Convert.FromHexString("300833B2DDD9014000000001");
        var inner = new byte[1 + 12 + 5 + 3 + 2 + 9 + 3];
        var offset = 0;
        inner[offset++] = 0x8D;
        epc.CopyTo(inner, offset);
        offset += epc.Length;

        inner[offset++] = 0x89;
        BinaryPrimitives.WriteUInt32BigEndian(inner.AsSpan(offset), 1001);
        offset += 4;
        inner[offset++] = 0x81;
        BinaryPrimitives.WriteUInt16BigEndian(inner.AsSpan(offset), 2);
        offset += 2;
        inner[offset++] = 0x86;
        inner[offset++] = unchecked((byte)-45);
        inner[offset++] = 0x82;
        BinaryPrimitives.WriteUInt64BigEndian(inner.AsSpan(offset), 1_700_000_000_000_000);
        offset += 8;
        inner[offset++] = 0x88;
        BinaryPrimitives.WriteUInt16BigEndian(inner.AsSpan(offset), 3);

        var firstTag = LlrpTlvParameterCodec.Encode(new LlrpTlvParameter(
            (ushort)LlrpParameterType.TagReportData,
            inner));

        var variableEpc = Convert.FromHexString("E200341201234567");
        var epcValue = new byte[2 + variableEpc.Length];
        BinaryPrimitives.WriteUInt16BigEndian(epcValue, 64);
        variableEpc.CopyTo(epcValue, 2);
        var epcData = LlrpTlvParameterCodec.Encode(new LlrpTlvParameter(
            (ushort)LlrpParameterType.EpcData,
            epcValue));
        var secondInner = new byte[epcData.Length + 3];
        epcData.CopyTo(secondInner, 0);
        secondInner[epcData.Length] = 0x81;
        BinaryPrimitives.WriteUInt16BigEndian(secondInner.AsSpan(epcData.Length + 1), 1);
        var secondTag = LlrpTlvParameterCodec.Encode(new LlrpTlvParameter(
            (ushort)LlrpParameterType.TagReportData,
            secondInner));

        var report = new byte[firstTag.Length + secondTag.Length];
        firstTag.CopyTo(report, 0);
        secondTag.CopyTo(report, firstTag.Length);
        return report;
    }

    public static byte[] BuildTidReport()
    {
        var epc = Convert.FromHexString("300833B2DDD9014000000001");
        var resultValue = new byte[13];
        resultValue[0] = 0;
        BinaryPrimitives.WriteUInt16BigEndian(resultValue.AsSpan(1), 9);
        BinaryPrimitives.WriteUInt16BigEndian(resultValue.AsSpan(3), 4);
        Convert.FromHexString("E28068940000502D").CopyTo(resultValue, 5);
        var readResult = LlrpTlvParameterCodec.Encode(new LlrpTlvParameter(
            (ushort)LlrpParameterType.C1G2ReadOpSpecResult,
            resultValue));
        var inner = new byte[13 + 5 + readResult.Length];
        inner[0] = 0x8D;
        epc.CopyTo(inner, 1);
        inner[13] = 0x90;
        BinaryPrimitives.WriteUInt32BigEndian(inner.AsSpan(14), 77);
        readResult.CopyTo(inner, 18);
        return LlrpTlvParameterCodec.Encode(new LlrpTlvParameter(
            (ushort)LlrpParameterType.TagReportData,
            inner));
    }

    private static byte[] BuildCapabilitiesResponse()
    {
        var firmware = Encoding.UTF8.GetBytes("sim-1.2.3");
        var gpioValue = new byte[4];
        BinaryPrimitives.WriteUInt16BigEndian(gpioValue, 2);
        BinaryPrimitives.WriteUInt16BigEndian(gpioValue.AsSpan(2), 3);
        var gpio = LlrpTlvParameterCodec.Encode(new LlrpTlvParameter(
            (ushort)LlrpParameterType.GpioCapabilities,
            gpioValue));

        var generalValue = new byte[14 + firmware.Length + gpio.Length];
        BinaryPrimitives.WriteUInt16BigEndian(generalValue, 4);
        generalValue[2] = 0xC0;
        BinaryPrimitives.WriteUInt32BigEndian(generalValue.AsSpan(4), 25882);
        BinaryPrimitives.WriteUInt32BigEndian(generalValue.AsSpan(8), 2001001);
        BinaryPrimitives.WriteUInt16BigEndian(generalValue.AsSpan(12), (ushort)firmware.Length);
        firmware.CopyTo(generalValue, 14);
        gpio.CopyTo(generalValue, 14 + firmware.Length);

        var general = LlrpTlvParameterCodec.Encode(new LlrpTlvParameter(
            (ushort)LlrpParameterType.GeneralDeviceCapabilities,
            generalValue));
        var status = BuildSuccessStatus();
        var response = new byte[status.Length + general.Length];
        status.CopyTo(response, 0);
        general.CopyTo(response, status.Length);
        return response;
    }

    private static byte[] BuildAntennaPropertiesResponse()
    {
        var value = new byte[5];
        value[0] = 0x80;
        BinaryPrimitives.WriteUInt16BigEndian(value.AsSpan(1), 1);
        BinaryPrimitives.WriteInt16BigEndian(value.AsSpan(3), 600);
        var antenna = LlrpTlvParameterCodec.Encode(new LlrpTlvParameter(
            (ushort)LlrpParameterType.AntennaProperties,
            value));
        return BuildSuccessStatus().Concat(antenna).ToArray();
    }

    private static byte[] BuildSuccessStatus() => BuildStatus(LlrpStatusCode.Success);

    private static byte[] BuildStatus(LlrpStatusCode code) =>
        LlrpTlvParameterCodec.Encode(new LlrpTlvParameter(
            (ushort)LlrpParameterType.LlrpStatus,
            new byte[] { (byte)((ushort)code >> 8), (byte)code, 0, 0 }));
}

sealed class SequencedAddressResolver(params IPAddress[][] responses) : ILlrpAddressResolver
{
    private int _callCount;

    public int CallCount => _callCount;

    public ValueTask<IPAddress[]> ResolveAsync(string host, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var call = Interlocked.Increment(ref _callCount);
        return ValueTask.FromResult(responses[Math.Min(call - 1, responses.Length - 1)]);
    }
}


sealed class FakeResolver(Func<CancellationToken, IPAddress[]> answer) : ILlrpAddressResolver
{
    public ValueTask<IPAddress[]> ResolveAsync(string host, CancellationToken cancellationToken) =>
        new(Task.Run(() => answer(cancellationToken), CancellationToken.None));
}
