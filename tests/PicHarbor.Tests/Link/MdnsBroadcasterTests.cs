using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Threading.Channels;
using PicHarbor.Core.Link;
using Shouldly;
using Xunit;

namespace PicHarbor.Tests.Link;

public sealed class MdnsBroadcasterTests
{
    private const string SampleFingerprint = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";

    [Fact]
    public void TxtRecord_roundtrips_picharbor_fields_with_utf8_name()
    {
        var entries = new Dictionary<string, string>
        {
            [LinkProtocol.MdnsTxtKeyVersion] = "1",
            [LinkProtocol.MdnsTxtKeyName] = "小明的电脑-Studio",
            [LinkProtocol.MdnsTxtKeyFingerprint] = SampleFingerprint,
        };

        byte[] encoded = MdnsTxtRecord.Encode(entries);
        IReadOnlyDictionary<string, string> decoded = MdnsTxtRecord.Decode(encoded);

        decoded[LinkProtocol.MdnsTxtKeyFingerprint].ShouldBe(SampleFingerprint);
        decoded[LinkProtocol.MdnsTxtKeyName].ShouldBe("小明的电脑-Studio");
        decoded[LinkProtocol.MdnsTxtKeyVersion].ShouldBe("1");
        decoded.Count.ShouldBe(3);

        // Verify deterministic ordinal key order: fp, name, v
        int firstLen = encoded[0];
        Encoding.UTF8.GetString(encoded, 1, firstLen).ShouldStartWith("fp=");
        int secondOffset = 1 + firstLen;
        int secondLen = encoded[secondOffset];
        Encoding.UTF8.GetString(encoded, secondOffset + 1, secondLen).ShouldStartWith("name=");
        int thirdOffset = secondOffset + 1 + secondLen;
        int thirdLen = encoded[thirdOffset];
        Encoding.UTF8.GetString(encoded, thirdOffset + 1, thirdLen).ShouldBe("v=1");
    }

    [Fact]
    public void TxtRecord_empty_dictionary_encodes_single_zero_byte_and_decodes_empty()
    {
        byte[] encoded = MdnsTxtRecord.Encode(new Dictionary<string, string>());
        encoded.ShouldBe(new byte[] { 0x00 });
        MdnsTxtRecord.Decode(encoded).ShouldBeEmpty();
    }

    [Fact]
    public void TxtRecord_truncates_overlong_utf8_value_on_rune_boundary()
    {
        string longChineseName = new string('中', 120); // 360 UTF-8 bytes
        byte[] encoded = MdnsTxtRecord.Encode(new Dictionary<string, string> { ["name"] = longChineseName });

        int len = encoded[0];
        len.ShouldBeLessThanOrEqualTo(MdnsTxtRecord.MaxEntryBytes);
        encoded.Length.ShouldBe(1 + len);

        IReadOnlyDictionary<string, string> decoded = MdnsTxtRecord.Decode(encoded);
        string value = decoded["name"];
        value.Length.ShouldBe((MdnsTxtRecord.MaxEntryBytes - "name=".Length) / 3);
        value.All(static ch => ch == '中').ShouldBeTrue();
    }

    [Fact]
    public void TxtRecord_decode_handles_edge_cases_and_invalid_lengths()
    {
        using var ms = new MemoryStream();
        WriteTxtChunk(ms, "=ignored");
        WriteTxtChunk(ms, "flag");
        WriteTxtChunk(ms, "Key=first");
        WriteTxtChunk(ms, "key=second");
        ms.WriteByte(0x00);

        IReadOnlyDictionary<string, string> decoded = MdnsTxtRecord.Decode(ms.ToArray());
        decoded.Count.ShouldBe(2);
        decoded["flag"].ShouldBe(string.Empty);
        decoded["key"].ShouldBe("first");

        // Length byte exceeds remaining buffer
        Should.Throw<FormatException>(() => MdnsTxtRecord.Decode(new byte[] { 0x05, (byte)'a', (byte)'=' }));

        // Invalid keys on encode
        Should.Throw<ArgumentException>(() => MdnsTxtRecord.Encode(new Dictionary<string, string> { [""] = "1" }));
        Should.Throw<ArgumentException>(() => MdnsTxtRecord.Encode(new Dictionary<string, string> { ["a=b"] = "1" }));
        Should.Throw<ArgumentException>(() => MdnsTxtRecord.Encode(new Dictionary<string, string> { ["中文"] = "1" }));
    }

    [Fact]
    public async Task Broadcaster_announces_responds_to_queries_and_revokes_on_dispose()
    {
        var transport = new FakeMdnsTransport(IPAddress.Parse("192.168.1.42"));
        var info = MdnsServiceInfo.ForLinkHost("Desk-PC", 51234, SampleFingerprint, transport.LocalAddresses);
        var broadcaster = new MdnsBroadcaster(transport, info, repeatAnnouncementDelay: TimeSpan.FromMilliseconds(10));

        broadcaster.Start();
        broadcaster.IsActive.ShouldBeTrue();

        // Wait for initial announcement
        byte[] announce = await transport.WaitForMulticastAsync(0, TestContext.Current.CancellationToken);
        MdnsPacket.TryParseResponse(announce, out ushort txId, out var answers, out _).ShouldBeTrue();
        txId.ShouldBe((ushort)0);

        var ptr = answers.Single(r => r.Type == MdnsPacket.TypePtr);
        ptr.Labels.ShouldBe(["_picharbor", "_tcp", "local"]);
        ptr.Ttl.ShouldBe(MdnsBroadcaster.DefaultTtlSeconds);

        var srv = answers.Single(r => r.Type == MdnsPacket.TypeSrv);
        srv.Ttl.ShouldBe(MdnsBroadcaster.DefaultTtlSeconds);
        BinaryPrimitives.ReadUInt16BigEndian(srv.RData.AsSpan(4, 2)).ShouldBe((ushort)51234);

        var txt = answers.Single(r => r.Type == MdnsPacket.TypeTxt);
        var decodedTxt = MdnsTxtRecord.Decode(txt.RData);
        decodedTxt["fp"].ShouldBe(SampleFingerprint);
        decodedTxt["name"].ShouldBe("Desk-PC");
        decodedTxt["v"].ShouldBe("1");

        var aRecord = answers.Single(r => r.Type == MdnsPacket.TypeA);
        new IPAddress(aRecord.RData).ShouldBe(IPAddress.Parse("192.168.1.42"));

        // Inject a unicast PTR query for _picharbor._tcp.local (legacy source port != 5353)
        byte[] query = MdnsPacket.BuildQuery(
            transactionId: 0x1234,
            [new MdnsQuestion(["_picharbor", "_tcp", "local"], MdnsPacket.TypePtr, MdnsPacket.ClassIn)]);
        var remote = new IPEndPoint(IPAddress.Parse("192.168.1.99"), 54321);
        transport.EnqueueReceive(query, remote);

        var unicast = await transport.WaitForUnicastAsync(0, TestContext.Current.CancellationToken);
        unicast.Target.ShouldBe(remote);
        MdnsPacket.TryParseResponse(unicast.Payload, out ushort respId, out var qAnswers, out var qAdditionals).ShouldBeTrue();
        respId.ShouldBe((ushort)0x1234);
        qAnswers.ShouldContain(r => r.Type == MdnsPacket.TypePtr);
        qAdditionals.ShouldContain(r => r.Type == MdnsPacket.TypeSrv);
        qAdditionals.ShouldContain(r => r.Type == MdnsPacket.TypeTxt);
        qAdditionals.ShouldContain(r => r.Type == MdnsPacket.TypeA);

        // Dispose should send goodbye packet (TTL=0) and close transport
        await broadcaster.DisposeAsync();
        broadcaster.IsActive.ShouldBeFalse();
        transport.DisposedCount.ShouldBe(1);

        byte[] goodbye = transport.MulticastPackets[^1];
        MdnsPacket.TryParseResponse(goodbye, out _, out var goodbyeAnswers, out _).ShouldBeTrue();
        goodbyeAnswers.Count.ShouldBe(4);
        goodbyeAnswers.All(r => r.Ttl == MdnsBroadcaster.GoodbyeTtlSeconds).ShouldBeTrue();
        goodbyeAnswers.All(r => (r.Class & MdnsPacket.CacheFlushFlag) == 0).ShouldBeTrue();

        // Second dispose is a safe no-op
        int countAfterFirstDispose = transport.MulticastPackets.Count;
        await broadcaster.DisposeAsync();
        transport.MulticastPackets.Count.ShouldBe(countAfterFirstDispose);
        transport.DisposedCount.ShouldBe(1);
    }

    [Fact]
    public async Task LinkHost_starts_and_revokes_mdns_broadcast_with_listening_port_and_txt()
    {
        var transport = new FakeMdnsTransport(IPAddress.Parse("192.168.10.20"));
        var logs = new ConcurrentQueue<string>();

        var host = LinkHost.Start(new LinkHostOptions
        {
            ComputerName = "Kanbara-Workstation",
            FixedCode = "123456",
            Beacon = false,
            Mdns = true,
            EphemeralCertificate = true,
            MdnsTransportFactory = () => transport,
            MdnsLog = logs.Enqueue,
            MdnsRepeatAnnouncementDelay = TimeSpan.FromMilliseconds(10),
        });

        try
        {
            host.IsMdnsActive.ShouldBeTrue();
            host.MdnsService.ShouldNotBeNull();
            host.MdnsService!.ServiceType.ShouldBe(LinkProtocol.MdnsServiceType);
            host.MdnsService.Port.ShouldBe(host.Port);
            host.MdnsService.TxtRecords[LinkProtocol.MdnsTxtKeyFingerprint].ShouldBe(host.Fingerprint);
            host.MdnsService.TxtRecords[LinkProtocol.MdnsTxtKeyFingerprint].Length.ShouldBe(64);
            host.MdnsService.TxtRecords[LinkProtocol.MdnsTxtKeyName].ShouldBe("Kanbara-Workstation");
            host.MdnsService.TxtRecords[LinkProtocol.MdnsTxtKeyVersion].ShouldBe("1");

            byte[] announce = await transport.WaitForMulticastAsync(0, TestContext.Current.CancellationToken);
            MdnsPacket.TryParseResponse(announce, out _, out var answers, out _).ShouldBeTrue();
            var srv = answers.Single(r => r.Type == MdnsPacket.TypeSrv);
            BinaryPrimitives.ReadUInt16BigEndian(srv.RData.AsSpan(4, 2)).ShouldBe((ushort)host.Port);
        }
        finally
        {
            await host.DisposeAsync();
        }

        host.IsMdnsActive.ShouldBeFalse();
        transport.DisposedCount.ShouldBe(1);
        byte[] goodbye = transport.MulticastPackets[^1];
        MdnsPacket.TryParseResponse(goodbye, out _, out var goodbyeAnswers, out _).ShouldBeTrue();
        goodbyeAnswers.All(r => r.Ttl == MdnsBroadcaster.GoodbyeTtlSeconds).ShouldBeTrue();
    }

    [Fact]
    public async Task LinkHost_continues_listening_when_mdns_start_fails()
    {
        var logs = new ConcurrentQueue<string>();

        await using var host = LinkHost.Start(new LinkHostOptions
        {
            ComputerName = "Fallback-PC",
            FixedCode = "123456",
            Beacon = false,
            Mdns = true,
            EphemeralCertificate = true,
            MdnsTransportFactory = () => throw new InvalidOperationException("simulated port 5353 failure"),
            MdnsLog = logs.Enqueue,
        });

        host.IsMdnsActive.ShouldBeFalse();
        host.MdnsService.ShouldBeNull();
        logs.ShouldContain(msg => msg.Contains("simulated port 5353 failure", StringComparison.Ordinal));

        // Verify LiveLink HTTPS endpoint still works normally
        await using var client = new LinkClient("127.0.0.1", host.Port, host.Fingerprint);
        using var info = await client.ExchangeAsync("GET", "/v1/info", null, TestContext.Current.CancellationToken);
        info.RootElement.GetProperty("fp").GetString().ShouldBe(host.Fingerprint);
        info.RootElement.GetProperty("port").GetInt32().ShouldBe(host.Port);
    }

    [Fact]
    public async Task LinkHost_does_not_start_mdns_when_beacon_and_mdns_disabled()
    {
        bool factoryCalled = false;
        await using var host = LinkHost.Start(new LinkHostOptions
        {
            FixedCode = "123456",
            Beacon = false,
            EphemeralCertificate = true,
            MdnsTransportFactory = () =>
            {
                factoryCalled = true;
                return new FakeMdnsTransport(IPAddress.Parse("192.168.1.5"));
            },
        });

        factoryCalled.ShouldBeFalse();
        host.IsMdnsActive.ShouldBeFalse();
    }

    private static void WriteTxtChunk(Stream stream, string text)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(text);
        stream.WriteByte((byte)bytes.Length);
        stream.Write(bytes, 0, bytes.Length);
    }

    private sealed class FakeMdnsTransport : IMdnsTransport
    {
        private readonly Channel<(byte[] Payload, IPEndPoint Remote)> incoming = Channel.CreateUnbounded<(byte[], IPEndPoint)>();
        private readonly List<byte[]> multicastPackets = [];
        private readonly List<(byte[] Payload, IPEndPoint Target)> unicastPackets = [];
        private readonly object sync = new();
        private readonly SemaphoreSlim multicastSignal = new(0);
        private readonly SemaphoreSlim unicastSignal = new(0);
        private int disposedCount;

        public FakeMdnsTransport(params IPAddress[] addresses)
        {
            LocalAddresses = addresses;
        }

        public IReadOnlyList<IPAddress> LocalAddresses { get; }

        public int DisposedCount => Volatile.Read(ref disposedCount);

        public IReadOnlyList<byte[]> MulticastPackets
        {
            get { lock (sync) return multicastPackets.ToList(); }
        }

        public void EnqueueReceive(byte[] payload, IPEndPoint remote) => incoming.Writer.TryWrite((payload, remote));

        public async Task<byte[]> WaitForMulticastAsync(int index, CancellationToken ct)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(5));
            while (true)
            {
                lock (sync)
                {
                    if (multicastPackets.Count > index)
                    {
                        return multicastPackets[index];
                    }
                }

                await multicastSignal.WaitAsync(timeout.Token).ConfigureAwait(false);
            }
        }

        public async Task<(byte[] Payload, IPEndPoint Target)> WaitForUnicastAsync(int index, CancellationToken ct)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
            timeout.CancelAfter(TimeSpan.FromSeconds(5));
            while (true)
            {
                lock (sync)
                {
                    if (unicastPackets.Count > index)
                    {
                        return unicastPackets[index];
                    }
                }

                await unicastSignal.WaitAsync(timeout.Token).ConfigureAwait(false);
            }
        }

        public Task SendMulticastAsync(byte[] payload, CancellationToken cancellationToken)
        {
            lock (sync)
            {
                multicastPackets.Add(payload);
            }

            multicastSignal.Release();
            return Task.CompletedTask;
        }

        public Task SendUnicastAsync(byte[] payload, IPEndPoint target, CancellationToken cancellationToken)
        {
            lock (sync)
            {
                unicastPackets.Add((payload, target));
            }

            unicastSignal.Release();
            return Task.CompletedTask;
        }

        public async Task<(byte[] Payload, IPEndPoint RemoteEndPoint)?> ReceiveAsync(CancellationToken cancellationToken)
        {
            if (await incoming.Reader.WaitToReadAsync(cancellationToken).ConfigureAwait(false)
                && incoming.Reader.TryRead(out var item))
            {
                return item;
            }

            return null;
        }

        public ValueTask DisposeAsync()
        {
            Interlocked.Increment(ref disposedCount);
            incoming.Writer.TryComplete();
            return ValueTask.CompletedTask;
        }
    }
}
