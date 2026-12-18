using System.Buffers.Binary;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Logging.Abstractions;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

public static class Client110DirectCloudTests
{
    public static IEnumerable<(string, Func<Task>)> Cases()
    {
        yield return ("110CN native ticket round-trip, tamper rejection, expiry and lifetime bounds",
            () => { NativeTicketRoundTripsAndRejectsTampering(); return Task.CompletedTask; });
        yield return ("110CN direct cloud ServerOptions allows public/127.0.0.2, rejects 127.0.0.1 and preserves 100-cap rules",
            () => { ServerOptionsValidation(); return Task.CompletedTask; });
        yield return ("110CN direct admission admits valid HMAC C1 over real TCP socket and rejects forged C1",
            DirectAdmissionRealTcpSocketAsync);
        yield return ("110CN direct admission drains coalesced login through a bounded queue and releases the slot for reconnect",
            DirectAdmissionBoundedQueueReconnectAsync);
        yield return ("110CN direct admission answers pre-login 1554/637 handshakes before C1 and rejects abuse",
            DirectAdmissionPreLoginHandshakeAsync);
    }

    private static byte[] TestKey() => Enumerable.Range(0, 32).Select(i => (byte)(0xA0 + i)).ToArray();

    private static byte[] BuildSynthetic110C1Body(uint uin, byte[] token16)
    {
        string envelope = $"dnfchina:{Convert.ToHexString(token16)}:0:";
        byte[] ascii = Encoding.ASCII.GetBytes(envelope);
        byte[] body = new byte[616];
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(0, 4), uin);
        body[4] = 0x31;
        body[5] = 0xFF;
        BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(6, 4), ascii.Length);
        ascii.CopyTo(body.AsSpan(10));
        return body;
    }

    private static void NativeTicketRoundTripsAndRejectsTampering()
    {
        byte[] key = TestKey();
        DateTimeOffset now = new(2026, 11, 25, 8, 0, 0, TimeSpan.Zero);
        byte[] token = Client110NativeTicket.Create(key, 42u, now, now.AddHours(6));
        Check.Equal(16, token.Length);

        byte[] c1Body = BuildSynthetic110C1Body(42u, token);
        var (parsedUin, parsedToken) = Client110NativeTicket.ParseC1Credentials(c1Body);
        Check.Equal(42u, parsedUin);
        Check.True(token.SequenceEqual(parsedToken), "Parsed token bytes must match issued token");

        string account = Client110NativeTicket.Verify(key, parsedUin, parsedToken, now.AddMinutes(5));
        Check.Equal("cloud:42", account);

        // 即使 C1 头部 [0..3] 与签发 UIN 不同（例如客户端固定填 1），v2 自包含票据仍正确识别 cloud:42
        string accountWithDifferentHeader = Client110NativeTicket.Verify(key, 1u, parsedToken, now.AddMinutes(5));
        Check.Equal("cloud:42", accountWithDifferentHeader);

        byte[] tamperedTag = (byte[])token.Clone();
        tamperedTag[15] ^= 0x01;
        Check.Throws<InvalidDataException>(() => Client110NativeTicket.Verify(key, 42u, tamperedTag, now.AddMinutes(5)));

        byte[] tamperedUin = (byte[])token.Clone();
        tamperedUin[0] ^= 0x01;
        Check.Throws<InvalidDataException>(() => Client110NativeTicket.Verify(key, 42u, tamperedUin, now.AddMinutes(5)));

        Check.Throws<InvalidDataException>(() => Client110NativeTicket.Verify(key, 42u, token, now.AddHours(6).AddSeconds(1)));
        Check.Throws<ArgumentOutOfRangeException>(() => Client110NativeTicket.Create(key, 42u, now, now.AddHours(13)));

        // 异常 strLen 但体中含有合法 dnfchina:<32HEX>:0: 时，兜底提取并通过 HMAC 验签
        byte[] shiftedBody = new byte[c1Body.Length + 4];
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(shiftedBody.AsSpan(0, 4), 42u);
        System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(shiftedBody.AsSpan(6, 4), 9999);
        c1Body.AsSpan(10).CopyTo(shiftedBody.AsSpan(14));
        var (fallbackUin, fallbackToken) = Client110NativeTicket.ParseC1Credentials(shiftedBody);
        Check.Equal(42u, fallbackUin);
        Check.True(token.SequenceEqual(fallbackToken), "Fallback C1 scanner must extract exact 16B token");
        Check.Equal("cloud:42", Client110NativeTicket.Verify(key, fallbackUin, fallbackToken, now.AddMinutes(5)));

        // 无合法凭据时应附带诊断长度与头部摘要
        byte[] malformed = new byte[20];
        System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(malformed.AsSpan(6, 4), 5000);
        try
        {
            Client110NativeTicket.ParseC1Credentials(malformed);
            throw new InvalidOperationException("Expected malformed C1 body to throw");
        }
        catch (InvalidDataException ex)
        {
            Check.True(ex.Message.Contains("len=20", StringComparison.Ordinal) && ex.Message.Contains("head=", StringComparison.Ordinal),
                $"Expected diagnostic fields in exception message, got: {ex.Message}");
        }
    }

    private static void ServerOptionsValidation()
    {
        new ServerOptions
        {
            Address = "0.0.0.0",
            AdvertisedAddress = "103.236.92.250",
            Client110BridgeEnabled = true,
            CloudDirectEnabled = true,
            ChannelPort = 28001,
            GamePort = 28019
        }.Validate();

        new ServerOptions
        {
            Address = "127.0.0.1",
            AdvertisedAddress = "127.0.0.2",
            Client110BridgeEnabled = true,
            CloudDirectEnabled = true,
            ChannelPort = 28001,
            GamePort = 28019
        }.Validate();

        Check.Throws<InvalidOperationException>(() => new ServerOptions
        {
            Address = "0.0.0.0",
            AdvertisedAddress = "127.0.0.1",
            Client110BridgeEnabled = true,
            CloudDirectEnabled = true,
            ChannelPort = 28001,
            GamePort = 28019
        }.Validate());

        // 100 级直连继续严格拒绝回环地址，确保零回归
        Check.Throws<InvalidOperationException>(() => new ServerOptions
        {
            Address = "0.0.0.0",
            AdvertisedAddress = "127.0.0.2",
            Client110BridgeEnabled = false,
            CloudDirectEnabled = true,
            ChannelPort = 7001,
            GamePort = 10019
        }.Validate());
    }

    private static async Task DirectAdmissionRealTcpSocketAsync()
    {
        byte[] key = TestKey();
        string? observedAccount = null;
        var admittedSignal = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);

        var options = new ServerOptions
        {
            Address = "127.0.0.1",
            AdvertisedAddress = "127.0.0.2",
            Client110BridgeEnabled = true,
            CloudDirectEnabled = true,
            ChannelPort = 0,
            GamePort = 0
        };

        var routes = RouteRegistry.Foundation([
            new KeyValuePair<RouteKey, IFrameHandler>(
                new RouteKey(TransportKind.Game, PacketDirection.ClientToServer, 1, 1),
                new LambdaFrameHandler((packet, ctx, ct) =>
                {
                    observedAccount = ctx.AuthenticatedAccount;
                    admittedSignal.TrySetResult(ctx.AuthenticatedAccount);
                    return ValueTask.FromResult(new RouteResult("Admitted", ctx.AuthenticatedAccount));
                }))
        ]);

        using var admission = new Client110DirectAdmission(key, _ => "普通频道", TimeSpan.FromSeconds(5));
        await using var server = new TcpServer(
            options,
            routes,
            new NullDiagnosticSink(),
            NullLogger.Instance,
            nativeChannelInformation: true,
            client110DirectAdmission: admission);
        await server.StartAsync();

        // 1. 合法票据直连：先收 N1 -> 加密发 C1 -> 验签通过并绑定 cloud:77
        using (var client = new TcpClient())
        {
            await client.ConnectAsync(IPAddress.Loopback, server.GamePort);
            NetworkStream stream = client.GetStream();

            byte[] n1Wire = await ReadExact110S2CFrameAsync(stream);
            Check.Equal((byte)0, n1Wire[0]);
            Check.Equal((ushort)1, BinaryPrimitives.ReadUInt16LittleEndian(n1Wire.AsSpan(1, 2)));
            byte[] n1Plain = Client110PacketCrypto.DecryptN1(n1Wire.AsSpan(16));
            Check.True(Client110PacketCodec.TryExtractN1CodecMaterial(n1Plain, out byte[] material), "N1 must include 334B codec material");

            using var crypto = new Client110PacketCrypto(material);
            byte[] token = Client110NativeTicket.Create(key, 77u, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow.AddHours(2));
            byte[] c1Plain = BuildSynthetic110C1Body(77u, token);
            byte[] c1Wire = Encode110C2SFrame(1, 1, 1, c1Plain, crypto);
            await stream.WriteAsync(c1Wire);

            string account = await admittedSignal.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Check.Equal("cloud:77", account);
            Check.Equal("cloud:77", observedAccount);
        }

        // 2. 伪造票据直连：立拒并关闭连接，不触发业务处理器
        using (var badClient = new TcpClient())
        {
            await badClient.ConnectAsync(IPAddress.Loopback, server.GamePort);
            NetworkStream stream = badClient.GetStream();

            byte[] n1Wire = await ReadExact110S2CFrameAsync(stream);
            byte[] n1Plain = Client110PacketCrypto.DecryptN1(n1Wire.AsSpan(16));
            Check.True(Client110PacketCodec.TryExtractN1CodecMaterial(n1Plain, out byte[] material), "N1 must include 334B codec material");

            using var crypto = new Client110PacketCrypto(material);
            byte[] badToken = RandomNumberGenerator.GetBytes(16);
            byte[] c1Plain = BuildSynthetic110C1Body(99u, badToken);
            byte[] c1Wire = Encode110C2SFrame(1, 1, 1, c1Plain, crypto);
            await stream.WriteAsync(c1Wire);

            byte[] probe = new byte[16];
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            int read = await stream.ReadAsync(probe, cts.Token);
            Check.Equal(0, read);
            Check.Equal("cloud:77", observedAccount);
        }
    }

    private static async Task DirectAdmissionBoundedQueueReconnectAsync()
    {
        var key = TestKey();
        var options = new ServerOptions
        {
            Address = "127.0.0.1", AdvertisedAddress = "127.0.0.2",
            Client110BridgeEnabled = true, CloudDirectEnabled = true,
            ChannelPort = 0, GamePort = 0, MaximumConnections = 1, ReceiveQueueCapacity = 1
        };
        var received = new List<(Guid Session, string Account, ushort Opcode, ushort Sequence)>();
        var dispatched = System.Threading.Channels.Channel.CreateBounded<ushort>(3);
        var handler = new LambdaFrameHandler((packet, context, _) =>
        {
            received.Add((context.Session.Id, context.AuthenticatedAccount, packet.Opcode, packet.Sequence));
            Check.True(dispatched.Writer.TryWrite(packet.Opcode));
            return ValueTask.FromResult(new RouteResult("Received"));
        });
        var routes = new RouteRegistry([
            new(new(TransportKind.Game, PacketDirection.ClientToServer, 1, 1), handler),
            new(new(TransportKind.Game, PacketDirection.ClientToServer, 1, 2), handler),
            new(new(TransportKind.Game, PacketDirection.ClientToServer, 1, 166), handler)
        ]);
        using var admission = new Client110DirectAdmission(key, _ => "普通频道", TimeSpan.FromSeconds(5));
        var server = new TcpServer(options, routes, new NullDiagnosticSink(), NullLogger.Instance,
            nativeChannelInformation: true, client110DirectAdmission: admission);
        try
        {
            await server.StartAsync();
            for (int pass = 1; pass <= 2; pass++)
            {
                using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
                using (var client = new TcpClient())
                {
                    await client.ConnectAsync(IPAddress.Loopback, server.GamePort, deadline.Token);
                    var stream = client.GetStream();
                    var n1 = await ReadExact110S2CFrameAsync(stream).WaitAsync(deadline.Token);
                    Check.True(Client110PacketCodec.TryExtractN1CodecMaterial(Client110PacketCrypto.DecryptN1(n1.AsSpan(16)), out var material));
                    using var crypto = new Client110PacketCrypto(material);
                    var ticket = Client110NativeTicket.Create(key, 77u, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow.AddHours(2));
                    var login = Encode110C2SFrame(1, 1, 1, BuildSynthetic110C1Body(77u, ticket), crypto);
                    byte[] endpoint = new PacketWriter().U8(1).Raw([127, 0, 0, 1]).Raw([127, 0, 0, 1])
                        .U8(0x27).U8(0x10).U32(1500).Block("direct110"u8).Bytes();
                    var peer = Encode110C2SFrame(1, 2, 2, endpoint, crypto);
                    var poll = Encode110C2SFrame(1, 166, 3, [], crypto);
                    // The login and peer request may arrive in one read, followed by a partial frame.
                    byte[] firstWrite = [.. login, .. peer, .. poll[..5]];
                    await stream.WriteAsync(firstWrite, deadline.Token);
                    Check.Equal((ushort)1, await dispatched.Reader.ReadAsync(deadline.Token));
                    Check.Equal((ushort)2, await dispatched.Reader.ReadAsync(deadline.Token));
                    await stream.WriteAsync(poll.AsMemory(5), deadline.Token);
                    Check.Equal((ushort)166, await dispatched.Reader.ReadAsync(deadline.Token));
                }
                await Check.Eventually(() => server.ClosedConnections == pass && server.AvailableConnectionSlots == 1
                    && server.ActiveConnections == 0, "Disconnected login must release the only connection slot");
                Check.Equal(pass * 3, received.Count);
                var owner = received[^3].Session;
                Check.Equal((owner, "cloud:77", (ushort)1, (ushort)1), received[^3]);
                Check.Equal((owner, "cloud:77", (ushort)2, (ushort)2), received[^2]);
                Check.Equal((owner, "cloud:77", (ushort)166, (ushort)3), received[^1]);
                if (pass == 2) Check.True(owner != received[0].Session);
            }
        }
        finally
        {
            await server.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5));
        }
    }

    private static async Task DirectAdmissionPreLoginHandshakeAsync()
    {
        byte[] key = TestKey();
        var admittedSignal = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);

        var options = new ServerOptions
        {
            Address = "127.0.0.1",
            AdvertisedAddress = "127.0.0.2",
            Client110BridgeEnabled = true,
            CloudDirectEnabled = true,
            ChannelPort = 0,
            GamePort = 0
        };

        var routes = RouteRegistry.Foundation([
            new KeyValuePair<RouteKey, IFrameHandler>(
                new RouteKey(TransportKind.Game, PacketDirection.ClientToServer, 1, 1),
                new LambdaFrameHandler((packet, ctx, ct) =>
                {
                    admittedSignal.TrySetResult(ctx.AuthenticatedAccount);
                    return ValueTask.FromResult(new RouteResult("Admitted", ctx.AuthenticatedAccount));
                }))
        ]);

        using var admission = new Client110DirectAdmission(key, _ => "普通频道", TimeSpan.FromSeconds(5));
        await using var server = new TcpServer(
            options,
            routes,
            new NullDiagnosticSink(),
            NullLogger.Instance,
            nativeChannelInformation: true,
            client110DirectAdmission: admission);
        await server.StartAsync();

        // 1. 真实客户端顺序：N1 -> op=1554 -> 收到应答 -> op=637 -> 收到应答 -> C1 验签入场
        using (var client = new TcpClient())
        {
            await client.ConnectAsync(IPAddress.Loopback, server.GamePort);
            NetworkStream stream = client.GetStream();

            byte[] n1Wire = await ReadExact110S2CFrameAsync(stream);
            byte[] n1Plain = Client110PacketCrypto.DecryptN1(n1Wire.AsSpan(16));
            Check.True(Client110PacketCodec.TryExtractN1CodecMaterial(n1Plain, out byte[] material), "N1 must include 334B codec material");

            using var crypto = new Client110PacketCrypto(material);

            await stream.WriteAsync(Encode110C2SFrame(1, 1554, 1, [], crypto));
            byte[] reply1554 = await ReadExact110S2CFrameAsync(stream);
            Check.Equal((byte)1, reply1554[0]);
            Check.Equal((ushort)1554, BinaryPrimitives.ReadUInt16LittleEndian(reply1554.AsSpan(1, 2)));

            await stream.WriteAsync(Encode110C2SFrame(1, 637, 2, [], crypto));
            byte[] reply637 = await ReadExact110S2CFrameAsync(stream);
            Check.Equal((byte)1, reply637[0]);
            Check.Equal((ushort)637, BinaryPrimitives.ReadUInt16LittleEndian(reply637.AsSpan(1, 2)));

            byte[] token = Client110NativeTicket.Create(key, 88u, DateTimeOffset.UtcNow, DateTimeOffset.UtcNow.AddHours(2));
            // 模拟真实客户端 C1[0..3] 固定为 1 而票据内嵌真实账号 uin=88 的场景
            byte[] c1Wire = Encode110C2SFrame(1, 1, 3, BuildSynthetic110C1Body(1u, token), crypto);
            await stream.WriteAsync(c1Wire);

            string account = await admittedSignal.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Check.Equal("cloud:88", account);
        }

        // 2. 非白名单前置 opcode 仍立即踢断
        using (var badOpClient = new TcpClient())
        {
            await badOpClient.ConnectAsync(IPAddress.Loopback, server.GamePort);
            NetworkStream stream = badOpClient.GetStream();
            byte[] n1Wire = await ReadExact110S2CFrameAsync(stream);
            byte[] n1Plain = Client110PacketCrypto.DecryptN1(n1Wire.AsSpan(16));
            Check.True(Client110PacketCodec.TryExtractN1CodecMaterial(n1Plain, out byte[] material), "N1 must include 334B codec material");

            using var crypto = new Client110PacketCrypto(material);
            await stream.WriteAsync(Encode110C2SFrame(1, 999, 1, [], crypto));

            byte[] probe = new byte[16];
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            Check.Equal(0, await stream.ReadAsync(probe, cts.Token));
        }

        // 3. 前置握手帧超过上限（第 5 帧）立即踢断
        using (var floodClient = new TcpClient())
        {
            await floodClient.ConnectAsync(IPAddress.Loopback, server.GamePort);
            NetworkStream stream = floodClient.GetStream();
            byte[] n1Wire = await ReadExact110S2CFrameAsync(stream);
            byte[] n1Plain = Client110PacketCrypto.DecryptN1(n1Wire.AsSpan(16));
            Check.True(Client110PacketCodec.TryExtractN1CodecMaterial(n1Plain, out byte[] material), "N1 must include 334B codec material");

            using var crypto = new Client110PacketCrypto(material);
            for (int i = 1; i <= 4; i++)
            {
                await stream.WriteAsync(Encode110C2SFrame(1, 1554, (ushort)i, [], crypto));
                byte[] reply = await ReadExact110S2CFrameAsync(stream);
                Check.Equal((ushort)1554, BinaryPrimitives.ReadUInt16LittleEndian(reply.AsSpan(1, 2)));
            }
            await stream.WriteAsync(Encode110C2SFrame(1, 1554, 5, [], crypto));

            byte[] probe = new byte[16];
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            Check.Equal(0, await stream.ReadAsync(probe, cts.Token));
        }
    }

    private static async Task<byte[]> ReadExact110S2CFrameAsync(NetworkStream stream)
    {
        byte[] header = new byte[16];
        await stream.ReadExactlyAsync(header);
        int totalLen = BinaryPrimitives.ReadInt32LittleEndian(header.AsSpan(3, 4));
        byte[] full = new byte[totalLen];
        header.CopyTo(full, 0);
        if (totalLen > 16)
            await stream.ReadExactlyAsync(full.AsMemory(16, totalLen - 16));
        return full;
    }

    private static byte[] Encode110C2SFrame(byte cls, ushort opcode, ushort seq, byte[] plainBody, Client110PacketCrypto crypto)
    {
        int paddedLen = (plainBody.Length + 7) & ~7;
        byte[] padded = new byte[paddedLen];
        plainBody.CopyTo(padded, 0);

        byte[] crcSpan = new byte[2 + paddedLen];
        BinaryPrimitives.WriteUInt16LittleEndian(crcSpan, seq);
        padded.CopyTo(crcSpan.AsSpan(2));
        uint crc = PacketCodec.Checksum(crcSpan);

        byte[] encrypted = crypto.Encrypt(opcode, padded);
        int totalLen = 13 + encrypted.Length;
        byte[] wire = new byte[totalLen];
        wire[0] = cls;
        BinaryPrimitives.WriteUInt16LittleEndian(wire.AsSpan(1), opcode);
        BinaryPrimitives.WriteInt32LittleEndian(wire.AsSpan(3), totalLen);
        BinaryPrimitives.WriteUInt32LittleEndian(wire.AsSpan(7), crc);
        BinaryPrimitives.WriteUInt16LittleEndian(wire.AsSpan(11), seq);
        encrypted.CopyTo(wire.AsSpan(13));
        return wire;
    }

    private sealed class LambdaFrameHandler(Func<WirePacket, RouteContext, CancellationToken, ValueTask<RouteResult>> fn) : IFrameHandler
    {
        public ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken cancellationToken)
            => fn(packet, context, cancellationToken);
    }

    private sealed class NullDiagnosticSink : IDiagnosticSink
    {
        public ValueTask RecordAsync(FrameTrace trace, CancellationToken cancellationToken = default) => ValueTask.CompletedTask;
    }
}
