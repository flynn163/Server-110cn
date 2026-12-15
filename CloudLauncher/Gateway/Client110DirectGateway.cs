using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using DNF100.Updates;
using Serve100.Host;

namespace HF100.CloudGateway;

/// <summary>
/// 110CN 原生直连网关签发器：
///   - 负责探测本机 110CN 频道服就绪状态；
///   - 为已登录账号签发 16 字节 HMAC-SHA256 原生 C1 登录票据与直连目标地址。
/// </summary>
internal sealed class Client110DirectGateway : IDisposable
{
    internal const string Profile = UpdateRules.Profile110;
    internal const string TransportName = "native-c1-direct-v1";
    private readonly byte[] key;
    private readonly string gameAddress;
    private readonly int channelPort;
    private readonly IPAddress probeAddress;
    private readonly SemaphoreSlim gate = new(1, 1);
    internal DanjinAccess Jars { get; }
    internal DamageAccess Damage { get; }
    private long lastProbe;
    private bool lastReady;

    internal string GameAddress => gameAddress;
    internal int ChannelPort => channelPort;

    internal Client110DirectGateway(byte[] key, string gameAddress, int channelPort = 28001, IPAddress? probeAddress = null, string? damageDirectory = null, string? jarDirectory = null)
    {
        if (key is null || key.Length != 32
            || !IPAddress.TryParse(gameAddress, out var address) || address.AddressFamily != AddressFamily.InterNetwork
            || address.ToString() != gameAddress || address.Equals(IPAddress.Any) || address.Equals(IPAddress.Broadcast)
            || address.Equals(IPAddress.Loopback) || address.GetAddressBytes()[0] is 0 or >= 224
            || channelPort is < 1 or > 65535)
            throw new ArgumentException("Invalid 110CN direct cloud endpoint or key.");
        Damage = new(damageDirectory ?? DamageFeed.DirectoryPath());
        this.key = (byte[])key.Clone();
        Jars = new(jarDirectory ?? DNF110.Danjin.DanjinMailbox.Root(),this.key);
        this.gameAddress = gameAddress;
        this.channelPort = channelPort;
        this.probeAddress = probeAddress ?? IPAddress.Loopback;
    }

    internal async Task<bool> IsReadyAsync(CancellationToken token)
    {
        await gate.WaitAsync(token);
        try
        {
            long now = Environment.TickCount64;
            if (lastProbe != 0 && now - lastProbe < 1000) return lastReady;
            using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
            deadline.CancelAfter(TimeSpan.FromSeconds(3));
            try
            {
                using var client = new TcpClient(AddressFamily.InterNetwork) { NoDelay = true };
                await client.ConnectAsync(probeAddress, channelPort, deadline.Token);
                lastReady = true;
            }
            catch (Exception error) when (error is SocketException or IOException
                || error is OperationCanceledException && !token.IsCancellationRequested)
            {
                lastReady = false;
            }
            lastProbe = now;
            return lastReady;
        }
        finally { gate.Release(); }
    }

    internal Client110DirectLaunchAdmission Issue(SessionStore.Session session)
    {
        var now = DateTimeOffset.UtcNow;
        if (session.ExpiresUtc <= now || session.Stop.IsCancellationRequested)
            throw new InvalidOperationException("Direct launch session expired.");
        if (!uint.TryParse(session.Mid, NumberStyles.None, CultureInfo.InvariantCulture, out uint uin) || uin == 0)
            throw new InvalidOperationException("Account identity is incompatible with 110CN UIN.");
        DateTimeOffset expires = session.ExpiresUtc < now.AddHours(12) ? session.ExpiresUtc : now.AddHours(12);
        byte[] token16 = Client110NativeTicket.Create(key, uin, now, expires);
        return new Client110DirectLaunchAdmission(
            Profile,
            session.Mid,
            uin,
            Convert.ToHexString(token16),
            TransportName,
            gameAddress,
            channelPort,
            expires) { DpsTicket = Damage.Issue(session.Mid, expires), JarTicket=Jars.Issue(session.Mid,token16,expires) };
    }

    public void Dispose()
    {
        CryptographicOperations.ZeroMemory(key);
        Damage.Dispose();
        Jars.Dispose();
        gate.Dispose();
    }
}

internal sealed record Client110DirectLaunchAdmission(
    string Profile,
    string AccountMid,
    uint Uin,
    string NativeTokenHex,
    string Transport,
    string ChannelHost,
    int ChannelPort,
    DateTimeOffset ExpiresUtc)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? DpsTicket { get; init; }
    [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? JarTicket { get; init; }
}
