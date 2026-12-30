using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

public sealed record RouteResult(string Outcome, string? Detail = null);
public readonly record struct RecentOutboundFrameSummary(byte Class, ushort Opcode, int PlainLength, int WireLength, bool Compressed);
public sealed record RouteContext(GameSession Session, Func<byte[], CancellationToken, ValueTask> SendAsync,
    Func<string,string?,ValueTask> RecordResultAsync)
{
    internal Client110ClearProjector? ProjectPartyClear {get;init;}
    internal LocalQuestTicketDto? ItemAction {get;init;}
    internal Guid? PreBakalLivePeerRevivalRun {get;init;}
    internal System.Collections.Immutable.ImmutableArray<LocalDungeonMonster> Client110RoomMonsters {get;init;}=[];
    internal Func<RouteContext,ushort,LocalCharacterView,bool,CancellationToken,ValueTask>? MoveAppearance {get;init;}
    public Func<byte[],Func<bool>?,CancellationToken,ValueTask>? SendCompletedAsync {get;init;}
    public LocalPlayerConnections? Players {get;init;}
    public string AuthenticatedAccount { get; init; } = LocalAccountSnapshot.LocalAccount;
    public string AdvertisedAddress {get;init;}="127.0.0.1";
    public int ChannelId { get; init; } = 19;
    public bool NativePartyNotices { get; init; }
    public bool NativeChannelInformation { get; init; }
    public bool NativeChannelInformationPreSent { get; init; }
    public bool Client110Bridge { get; init; }
    public ILocalUniqueAvatarActionCatalog? Client110AvatarActions {get;init;}
    public ILocalFateCatalog? Client110Fate {get;init;}
    public bool NativeTownProfile140 {get;init;}
    public DateTimeOffset? AradOnlineSince {get;init;}
    public long? NativeRequestPosition {get;init;}
    public bool? NativeRequestIsNew {get;init;}
    // ACK1 and every N11 view use this connection's same server-assigned UDP key.
    public uint NativePeerKey {get;init;}
    internal LocalPartyPeerRoutes? PeerRoutes {get;init;}
    internal Func<WirePacket, RouteContext, CancellationToken, ValueTask<RouteResult?>>? SharedDungeonHandler {get;init;}
    internal Action<RouteContext, Guid>? ScheduleSharedDungeonLoading {get;init;}
    internal LocalPartyMovieReturnCommand? SharedMovieReturn {get;init;}
    public LocalPartyRelaySourceDirectory? RelaySources {get;init;}
    public System.Net.IPAddress? GamePeerAddress {get;init;}
    public LocalPartyUdpIdentifyServer? UdpIdentify {get;init;}
    public Func<int?>? TcpRttMs {get;init;}
    internal void RecordRelaySource(uint outerAddress,ushort port,byte natType)
    {
        if(GamePeerAddress is not {} address)return;
        uint gameWire=System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(address.GetAddressBytes());
        bool sameIp=natType!=5&&gameWire==outerAddress;
        RelaySources?.Register(Session.Id,sameIp?port:(ushort)0);
        if(natType is 1 or 2 or 3 or 4 or 6&&port!=0)
        {
            Span<byte> raw=stackalloc byte[4];
            System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(raw,outerAddress);
            var observedIp=new System.Net.IPAddress(raw);
            if(!sameIp&&LocalPartyRelaySourceDirectory.IsPublicUnicast(observedIp))
                RelaySources?.RegisterSecondaryAddress(Session.Id,observedIp);
            else
                RelaySources?.RegisterSecondaryAddress(Session.Id,null);
            UdpIdentify?.PinSessionEndpoint(Session.Id,observedIp,port);
        }
        else
        {
            RelaySources?.RegisterSecondaryAddress(Session.Id,null);
        }
    }
    public System.Net.IPEndPoint? NativeTcpRelayEndpoint {get;init;}
    public Func<bool>? IsNativePartyTcpRegistered {get;init;}
    public LocalPartyIdentifyEndpoint? NativePeerIdentify {get;init;}
    // Read-only views over TcpServer's live connections, not another online registry.
    public Func<IReadOnlyList<RouteContext>>? OnlinePeers {get;init;}
    internal Func<Guid,RouteContext?>? FindOnlinePeer {get;init;}
    internal RouteContext? OnlinePeer(Guid sessionId)
    {
        var peer=FindOnlinePeer is {} find?find(sessionId):OnlinePeers?.Invoke().FirstOrDefault(p=>p.Session.Id==sessionId);
        return peer is not null&&peer.Session.Id==sessionId&&peer.Session.Snapshot.Active?peer:null;
    }
    // Projection bytes are snapshotted on enqueue. Completion runs only after the final frame is written.
    public Func<IReadOnlyList<byte[]>,Func<bool>,Action,bool>? TrySendProjection {get;init;}
    // Required cross-player notices share frame arrays. Do not mutate them after enqueue.
    // A saturated recipient is retired without blocking the party owner.
    public Func<IReadOnlyList<byte[]>,Func<bool>,bool>? TrySendBatch {get;init;}
    // Splits multi-frame cross-player bursts so no single TrySendBatch call
    // exceeds TcpServer's 32-frame / bounded-byte batch limit.
    internal bool TrySendBatchChunked(IReadOnlyList<byte[]> frames,Func<bool> guard,int maxFramesPerBatch=24,int maxBytesPerBatch=32768)
    {
        if(TrySendBatch is not {} enqueue)return false;
        int count=frames.Count;
        if(count==0)return true;
        if(count<=maxFramesPerBatch)
        {
            long totalBytes=0;
            for(int i=0;i<count;i++)totalBytes+=frames[i].Length;
            if(totalBytes<=maxBytesPerBatch||count==1)return enqueue(frames,guard);
        }
        var chunk=new List<byte[]>(Math.Min(count,maxFramesPerBatch));
        long chunkBytes=0;
        for(int i=0;i<count;i++)
        {
            var frame=frames[i];
            if(chunk.Count>0&&(chunk.Count>=maxFramesPerBatch||chunkBytes+frame.Length>maxBytesPerBatch))
            {
                if(!enqueue(chunk.ToArray(),guard))return false;
                chunk.Clear();
                chunkBytes=0;
            }
            chunk.Add(frame);
            chunkBytes+=frame.Length;
        }
        return chunk.Count==0||enqueue(chunk.ToArray(),guard);
    }
    public ILocalSkillCatalog? SkillCatalog {get;init;}
    internal Func<uint,LocalQuestTicketDefinition?>? PreparedQuestTicket {get;init;}
    public ILocalPetNameCatalog? PetNames { get; init; }
    public IReadOnlyDictionary<uint,uint>? CashPurchaseLimits { get; init; }
    public IReadOnlyDictionary<uint,LocalCashPurchasePolicy>? CashPurchasePolicies { get; init; }
    public IReadOnlyDictionary<uint,uint>? CharacterCashPurchaseLimits { get; init; }
    public IReadOnlyDictionary<uint,LocalCashPurchasePolicy>? CharacterCashPurchasePolicies { get; init; }
    // The ordinary C43 handler collects only after existing route/party/projection
    // gates admit it. Other handlers never consume this connection-local callback.
    public LocalDungeonPickupDispatch? DungeonPickups {get;init;}
    // The 110CN solo C39 handler collects buffered death reports in wire order
    // so AoE room clears commit in one transaction instead of N serial transactions.
    public LocalDungeonDeathDispatch? DungeonDeaths {get;init;}
    public Func<IReadOnlyList<RecentOutboundFrameSummary>>? RecentOutboundFrames {get;init;}
}
public sealed class LocalDungeonPickupDispatch(
    Func<ValueTask<IReadOnlyList<WirePacket>>> collect,
    Func<int,Func<ValueTask<RouteResult>>,ValueTask<RouteResult>> project)
{
    // Immutable cumulative response view; the GameSession still owns the one
    // final committed snapshot. Acquisition wrappers use this view for N13/N14.
    public LocalAssetsSnapshot? ProjectionAssets {get;private set;}
    public ValueTask<IReadOnlyList<WirePacket>> CollectAsync()=>collect();
    public ValueTask<RouteResult> ProjectAsync(int index,LocalAssetsSnapshot? assets,Func<ValueTask<RouteResult>> action)
    {ProjectionAssets=assets;return project(index,action);}
}
public sealed class LocalDungeonDeathDispatch(
    Func<ValueTask<IReadOnlyList<WirePacket>>> collect,
    Func<int,Func<ValueTask<RouteResult>>,ValueTask<RouteResult>> project)
{
    public ValueTask<IReadOnlyList<WirePacket>> CollectAsync()=>collect();
    public ValueTask<RouteResult> ProjectAsync(int index,Func<ValueTask<RouteResult>> action)=>project(index,action);
}
public interface IFrameHandler
{
    ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken cancellationToken);
}
public interface IConnectionLifecycle
{
    ValueTask OpenedAsync(TransportKind transport, RouteContext context, CancellationToken token);
    ValueTask ClosedAsync(TransportKind transport, GameSession session);
}
public sealed class RouteRegistry
{
    private readonly Dictionary<RouteKey, IFrameHandler> _handlers = [];
    public RouteRegistry(IEnumerable<KeyValuePair<RouteKey, IFrameHandler>> registrations)
    {
        foreach (var route in registrations)
            if (!_handlers.TryAdd(route.Key, route.Value)) throw new InvalidOperationException($"Duplicate route: {route.Key}");
    }
    internal IEnumerable<RouteKey> Keys => _handlers.Keys;
    public bool TryGet(RouteKey key, out IFrameHandler handler) => _handlers.TryGetValue(key, out handler!);
    public static RouteRegistry Foundation(IEnumerable<KeyValuePair<RouteKey,IFrameHandler>>? extensions=null, bool preserveEntryEvidence=true)
    {
        var routes = new List<KeyValuePair<RouteKey,IFrameHandler>>();
        var extra=extensions?.ToArray() ?? [];
        void Game(ushort op, string name, Func<WirePacket, object> parse) => routes.Add(new(
            new(TransportKind.Game,PacketDirection.ClientToServer,1,op), new EvidenceOnlyHandler(name,parse)));
        if(preserveEntryEvidence)Game(4,"SelectCharacter",p => RequestParser.Select(p.Body));
        if(!extra.Any(r=>r.Key==new RouteKey(TransportKind.Game,PacketDirection.ClientToServer,1,19)))
            Game(19,"EquipmentMove",p => RequestParser.Move(p.Body));
        if(!extra.Any(r=>r.Key==new RouteKey(TransportKind.Game,PacketDirection.ClientToServer,1,16)))
            Game(16,"EnterDungeon",p => RequestParser.Enter(p.Body));
        if(!extra.Any(r=>r.Key==new RouteKey(TransportKind.Game,PacketDirection.ClientToServer,1,37)))
            Game(37,"LoadComplete",p => { var r=new PacketReader(p.Body); var x=(r.U32(),r.U32());r.End();return x; });
        foreach (var (op,length) in preserveEntryEvidence ? new (ushort,int)[] {(11,32),(9,0),(17,24)} : [])
            routes.Add(new(new(TransportKind.Channel,PacketDirection.ClientToServer,0,op),
                new EvidenceOnlyHandler($"Channel{op}",p => p.Body.Length == length ? p.Body : throw new ProtocolException("Channel request body length mismatch"))));
        routes.AddRange(extra);
        return new(routes);
    }
}
internal sealed class EvidenceOnlyHandler(string name, Func<WirePacket,object> parse) : IFrameHandler
{
    public async ValueTask<RouteResult> HandleAsync(WirePacket packet, RouteContext context, CancellationToken cancellationToken)
    {
        _ = parse(packet); // Protocol DTO is adapted to a foundation observation, never a gameplay command.
        await context.Session.SubmitAsync(new ObserveFrameCommand(name),cancellationToken);
        return new("PENDING", "Evidence parsed; gameplay is not implemented; no reply sent");
    }
}
