using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using Serve100.Protocol;

namespace Serve100.Host;

/// <summary>
/// 110CN 公网直连无注入入场认证器。
/// 流程：
///   1. 新游戏连接建立后先发送原生 N1（含随机 334B 加密种子），此时不触碰数据库；
///   2. 在严格超时内读取并解密客户端帧：允许少量无状态前置握手帧（op=1554/637，直接回包），随后必须收到 Game C1；
///   3. 解析 C1 中的 UIN 与 16 字节 HMAC 票据并验签，成功返回绑定账号 cloud:&lt;uin&gt; 及加密器；
///   4. 将已收到的首帧 C1（及任何同批粘包帧）交还 TcpServer 正常派发。
/// </summary>
public sealed class Client110DirectAdmission : IDisposable
{
    private const int MaxPreLoginHandshakeFrames = 4;
    private readonly byte[] _key;
    private readonly Func<int, string?> _channelNameResolver;
    private readonly TimeSpan _timeout;
    internal SalvageCatalog? Salvage {get;init;}

    public Client110DirectAdmission(byte[] key, Func<int, string?>? channelNameResolver = null, TimeSpan? timeout = null)
    {
        if (key is null || key.Length != 32)
            throw new ArgumentException("110CN direct admission requires a 32-byte key.", nameof(key));
        _key = (byte[])key.Clone();
        _channelNameResolver = channelNameResolver ?? (_ => null);
        _timeout = timeout ?? TimeSpan.FromSeconds(8);
    }

    public sealed record AdmittedConnection(string Account, Client110PacketCrypto Crypto, byte[][] PrefetchedFrames, IPAddress? PeerAddress)
    {
        internal string? JarBinding { get; init; }
    }

    internal Task RunDanjinAsync(string root, Func<string,string,RouteContext?> resolve,
        Microsoft.Extensions.Logging.ILogger log, CancellationToken token)
        => DanjinAssistant.RunAsync(root,_key,resolve,log,token,Salvage);

    public async Task<AdmittedConnection> AuthenticateAsync(Socket socket, FrameAccumulator frameBuffer, int channelId,
        LocalPartyIdentifyEndpoint? peerIdentify, int maximumFrameBytes, CancellationToken token)
    {
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(_timeout);

        byte[] material = RandomNumberGenerator.GetBytes(LocalChannelInformationPackets.CodecMaterialLength);
        var crypto = new Client110PacketCrypto(material);
        try
        {
            byte channel = checked((byte)channelId);
            byte[] n1Body = LocalChannelInformationPackets.Create(
                channel,
                DateTimeOffset.UtcNow.ToUnixTimeSeconds(),
                material,
                _channelNameResolver(channelId),
                peerIdentify is { } identify ? [identify.Address] : null,
                peerIdentify?.PrimaryPort ?? 0,
                peerIdentify?.SecondaryPort ?? 0,
                serverGroup: (byte)Client110ChannelDirectoryPackets.DefaultServerGroup,
                client110: true);
            byte[] n1Wire = Client110PacketCodec.EncodeGameS2C(0, LocalChannelInformationPackets.Opcode, n1Body, crypto: null);
            await SendAllAsync(socket, n1Wire, "Peer closed while sending 110CN N1.", deadline.Token);

            byte[] buffer = new byte[4096];
            var pending = new Queue<byte[]>();
            int preLoginCount = 0;

            while (true)
            {
                while (pending.Count == 0)
                {
                    int count = await socket.ReceiveAsync(buffer, SocketFlags.None, deadline.Token);
                    if (count == 0)
                        throw new CloudDirectAdmissionRejectedException("Peer disconnected before sending 110CN C1.");
                    foreach (byte[] frame in frameBuffer.Push(buffer.AsSpan(0, count)))
                        pending.Enqueue(frame);
                }

                byte[] raw = pending.Dequeue();
                WirePacket packet = Client110PacketCodec.DecodeGameC2S(raw, crypto, maximumFrameBytes);
                if (packet.Class == 1 && packet.Opcode is 1554 or 637)
                {
                    if (++preLoginCount > MaxPreLoginHandshakeFrames)
                        throw new CloudDirectAdmissionRejectedException("Too many pre-login handshake frames before 110CN C1.");
                    byte[] replyBody = packet.Opcode == 1554 ? [1] : [1, 0];
                    byte[] replyWire = Client110PacketCodec.EncodeGameS2C(1, packet.Opcode, replyBody, crypto);
                    await SendAllAsync(socket, replyWire, $"Peer closed while sending 110CN pre-login handshake op={packet.Opcode}.", deadline.Token);
                    continue;
                }

                if (packet.Class != 1 || packet.Opcode != 1)
                    throw new CloudDirectAdmissionRejectedException($"Expected 110CN C1 (or pre-login handshake), got class={packet.Class} op={packet.Opcode}.");

                var (uin, ticket) = Client110NativeTicket.ParseC1Credentials(packet.Body);
                string account = Client110NativeTicket.Verify(_key, uin, ticket, DateTimeOffset.UtcNow);
                IPAddress? peer = (socket.RemoteEndPoint as IPEndPoint)?.Address;
                if (peer is { IsIPv4MappedToIPv6: true })
                    peer = peer.MapToIPv4();

                byte[][] prefetched = new byte[1 + pending.Count][];
                prefetched[0] = raw;
                int index = 1;
                while (pending.Count > 0)
                    prefetched[index++] = pending.Dequeue();

                return new AdmittedConnection(account, crypto, prefetched, peer)
                { JarBinding=DNF110.Danjin.DanjinMailbox.Binding(ticket) };
            }
        }
        catch (CloudDirectAdmissionRejectedException)
        {
            crypto.Dispose();
            throw;
        }
        catch (Exception error) when (error is InvalidDataException or ProtocolException)
        {
            crypto.Dispose();
            throw new CloudDirectAdmissionRejectedException(error.Message);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            crypto.Dispose();
            throw new CloudDirectAdmissionRejectedException("Timed out waiting for authenticated 110CN C1.");
        }
        catch (Exception error) when (error is SocketException or IOException)
        {
            crypto.Dispose();
            throw new CloudDirectAdmissionRejectedException("Network error during 110CN C1 admission.");
        }
        catch
        {
            crypto.Dispose();
            throw;
        }
    }

    private static async Task SendAllAsync(Socket socket, byte[] wire, string closedMessage, CancellationToken token)
    {
        int sent = 0;
        while (sent < wire.Length)
        {
            int count = await socket.SendAsync(wire.AsMemory(sent), SocketFlags.None, token);
            if (count == 0)
                throw new CloudDirectAdmissionRejectedException(closedMessage);
            sent += count;
        }
    }

    public void Dispose()
    {
        CryptographicOperations.ZeroMemory(_key);
    }
}
