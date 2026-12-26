using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.Globalization;
using System.IO.Pipes;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Host;

public sealed record LocalGmOperatorReply(string Status,Guid OperationId,string? Reason=null,long CurrentCera=0,
    LocalGmCeraAuditResult? Grant=null,long CharacterRevision=0,long AccountRevision=0,bool ReadBack=false,
    long CurrentGold=0,LocalGmWalletAuditResult? WalletGrant=null,LocalGmWisdomSupplyResult? WisdomSupply=null,ushort CurrentFatigue=0,
    LocalGmMailAuditResult? MailGrant=null,int ClearedQuests=0,ushort[]? PreservedQuests=null);
public sealed record LocalGmMailBatchCommand(LocalGmMailGrantCommand[] Items);
public sealed record LocalGmMailBatchReply(LocalGmOperatorReply[] Replies);
public sealed record LocalGmWalletBatchCommand(LocalGmWalletGrantCommand[] WalletItems);
public sealed record LocalGmWalletBatchReply(LocalGmOperatorReply[] Replies);

/// <summary>Same-OS-user IPC submits to serial session owners or the current writer's offline grant contract.</summary>
public sealed partial class LocalGmOperatorService(string root,LocalGmPolicy policy,ILogger<LocalGmOperatorService> log,
    LocalPvfItemTemplates? items=null, Guid databaseId=default, ILocalGmOfflineGrantStore? offline=null,
    LocalGmWeiyangMailRules? weiyangMail=null, LocalCommerceCatalog? commerce=null,
    Func<Guid,RouteContext?>? findOnlineContext=null, ILocalQuestCatalog? quests=null,
    bool unlockSpecialChannelQuests=false, LocalPlayerConnections? connections=null,
    ILocalClient110GrowthCatalog? growth110=null, ILocalSkillCatalog? skills=null,
    Client110FameCatalog? fameCatalog=null, ILocalCollectBoxes? collectBoxes=null) : BackgroundService
{
    private readonly ILocalGmOfflineGrantStore? offlineStore = offline;
    private readonly LocalPlayerConnections? playerConnections = connections;
    private readonly ILocalSkillCatalog? _skills = skills;
    private readonly Client110FameCatalog? fameCatalog = fameCatalog;
    private readonly ILocalCollectBoxes? _collectBoxes = collectBoxes;
    private const int MaximumRequestFrame = 512 * 1024;
    private const int MaximumResponseFrame = 2 * 1024 * 1024;
    private static readonly JsonSerializerOptions Json=new(){MaxDepth=8,UnmappedMemberHandling=JsonUnmappedMemberHandling.Disallow};
    private static readonly JsonSerializerOptions AdminJson=new(){MaxDepth=12,PropertyNameCaseInsensitive=true};
    private readonly ConcurrentDictionary<Guid,GameSession> _sessions=new();
    public static string PipeName(string root, Guid databaseId = default)
    {
        string scope = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)).ToUpperInvariant();
        if (databaseId != Guid.Empty)
            scope += "\nMySql:" + databaseId.ToString("N");
        return "Serve100.CeraOps." + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(scope)))[..24];
    }
    public GameSession Register(GameSession session)
    {
        if(!_sessions.TryAdd(session.Id,session))throw new InvalidOperationException("Operator owner is already registered");
        _=session.Completion.ContinueWith(_=>_sessions.TryRemove(session.Id,out var removed),CancellationToken.None,
            TaskContinuationOptions.ExecuteSynchronously,TaskScheduler.Default);
        return session;
    }
    public async Task<LocalGmOperatorReply> GrantAsync(LocalGmCeraGrantCommand intent,CancellationToken token)
    {
        if(!policy.CanUse(intent.Account))return new("Forbidden",intent.OperationId,"Account is not authorized for operator CERA grants");
        var candidates=_sessions.Values.Select(session=>(Session:session,Snapshot:session.Snapshot))
            .Where(row=>row.Snapshot.Active&&row.Snapshot.Get<LocalAccountSnapshot>() is {} account
                &&LocalEntryRules.Owns(account,row.Session.Id)&&account.Account==intent.Account&&account.Selected?.Id==intent.Character)
            .OrderByDescending(row=>row.Snapshot.Get<LocalAccountSnapshot>()!.Epoch).ToArray();
        if(candidates.Length==0)return new("Rejected",intent.OperationId,"No current selected online owner for the requested account and character");
        if(candidates.Length>1&&candidates[0].Snapshot.Get<LocalAccountSnapshot>()!.Epoch==candidates[1].Snapshot.Get<LocalAccountSnapshot>()!.Epoch)
            return new("Rejected",intent.OperationId,"Selected operator owner is ambiguous");
        var session=candidates[0].Session;
        var first=(await session.SubmitAsync(intent,token)).Outcome as LocalGmOutcome
            ??throw new InvalidDataException("Operator command has an unexpected owner result");
        if(first.Result is not (LocalGmStatus.Granted or LocalGmStatus.Replay))return new(first.Status,intent.OperationId,first.Reason);
        // A second execution of the SAME stable operation is a cold SQL read and verified receipt replay, never a second grant.
        var read=(await session.SubmitAsync(intent,token)).Outcome as LocalGmOutcome
            ??throw new InvalidDataException("Operator readback has an unexpected owner result");
        if(read.Result!=LocalGmStatus.Replay||read.Assets is not {} assets)
            return new(first.Status,intent.OperationId,"Grant completed; readback was not confirmed: "+read.Status,ReadBack:false);
        string key=$"gm-cera:{intent.OperationId:N}";
        if(!assets.Receipts.TryGetValue(key,out var receipt))throw new InvalidDataException("Committed CERA receipt is absent from cold readback");
        var result=JsonSerializer.Deserialize<LocalGmCeraAuditResult>(receipt.Result)
            ??throw new InvalidDataException("Committed CERA result is absent");
        log.LogInformation("OperatorCeraResult {OperationId} {Account} {Character} {Amount} {Status} {Before} {After} {Current} {CharacterRevision} {AccountRevision}",
            intent.OperationId,intent.Account,intent.Character,intent.Amount,first.Status,result.Before,result.After,assets.Cera,assets.Revision,assets.AccountRevision);
        return new(first.Status,intent.OperationId,CurrentCera:assets.Cera,Grant:result,
            CharacterRevision:assets.Revision,AccountRevision:assets.AccountRevision,ReadBack:true);
    }
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
        var pipe = RunPipeAsync(lifetime.Token);
        var mail = PumpMailAsync(lifetime.Token);
        try { await await Task.WhenAny(pipe, mail); }
        finally
        {
            await lifetime.CancelAsync();
            try { await Task.WhenAll(pipe, mail); }
            catch (OperationCanceledException) when (lifetime.IsCancellationRequested) { }
        }
    }
    private async Task RunPipeAsync(CancellationToken stoppingToken)
    {
        string name=PipeName(root,databaseId);
        log.LogInformation("OperatorCeraPipeReady {PipeName} Access=CurrentOSUser GMPolicyRequired=true",name);
        while(!stoppingToken.IsCancellationRequested)
        {
            using var pipe=new NamedPipeServerStream(name,PipeDirection.InOut,1,PipeTransmissionMode.Byte,
                PipeOptions.Asynchronous|PipeOptions.CurrentUserOnly);
            try {await pipe.WaitForConnectionAsync(stoppingToken);}
            catch(OperationCanceledException) when(stoppingToken.IsCancellationRequested){break;}
            using var requestTimeout=CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
            requestTimeout.CancelAfter(TimeSpan.FromSeconds(15));
            var requestToken=requestTimeout.Token;
            Guid operationId=Guid.Empty;
            try
            {
                byte[] body=await ReadFrameAsync(pipe,MaximumRequestFrame,requestToken);
                using var document=JsonDocument.Parse(body,new JsonDocumentOptions{MaxDepth=8});
                if(document.RootElement.TryGetProperty("Op",out var opProp)&&opProp.ValueKind==JsonValueKind.String)
                {
                    var adminReq=JsonSerializer.Deserialize<LocalGmAdminRequest>(body,AdminJson)
                        ??throw new InvalidDataException("Admin request is absent");
                    operationId=adminReq.OperationId;
                    var adminReply=await HandleAdminAsync(adminReq,requestToken);
                    await WriteFrameAsync(pipe,JsonSerializer.SerializeToUtf8Bytes(adminReply,AdminJson),MaximumResponseFrame,requestToken);
                    continue;
                }
                if(document.RootElement.TryGetProperty("Items",out _))
                {
                    var batch=JsonSerializer.Deserialize<LocalGmMailBatchCommand>(body,Json)??throw new InvalidDataException("Mail batch intent is absent");
                    using var batchTimeout=CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
                    batchTimeout.CancelAfter(TimeSpan.FromSeconds(120));
                    var batchReply=await GrantMailBatchAsync(batch,batchTimeout.Token);
                    await WriteFrameAsync(pipe,JsonSerializer.SerializeToUtf8Bytes(batchReply,Json),MaximumResponseFrame,batchTimeout.Token);
                    continue;
                }
                if(document.RootElement.TryGetProperty("WalletItems",out _))
                {
                    var batch=JsonSerializer.Deserialize<LocalGmWalletBatchCommand>(body,Json)??throw new InvalidDataException("Wallet batch intent is absent");
                    using var batchTimeout=CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
                    batchTimeout.CancelAfter(TimeSpan.FromSeconds(120));
                    var batchReply=await GrantWalletBatchAsync(batch,batchTimeout.Token);
                    await WriteFrameAsync(pipe,JsonSerializer.SerializeToUtf8Bytes(batchReply,Json),MaximumResponseFrame,batchTimeout.Token);
                    continue;
                }
                LocalGmOperatorReply reply;
                if(document.RootElement.TryGetProperty("StoneCount",out _))
                {
                    var intent=JsonSerializer.Deserialize<LocalGmWisdomSupplyCommand>(body,Json)??throw new InvalidDataException("Supply intent is absent");
                    operationId=intent.OperationId;reply=await SupplyWisdomAsync(intent,requestToken);
                }
                else if(document.RootElement.TryGetProperty("CeraAmount",out _))
                {
                    var intent=JsonSerializer.Deserialize<LocalGmWalletGrantCommand>(body,Json)??throw new InvalidDataException("Wallet intent is absent");
                    operationId=intent.OperationId;reply=await GrantWalletAsync(intent,requestToken);
                }
                else if(document.RootElement.TryGetProperty("ChapterKey",out _))
                {
                    var intent=JsonSerializer.Deserialize<LocalGmQuestChapterCommand>(body,Json)??throw new InvalidDataException("Quest chapter intent is absent");
                    operationId=intent.OperationId;reply=await ApplyQuestChapterAsync(intent,requestToken);
                }
                else if(document.RootElement.TryGetProperty("TemplateId",out _))
                {
                    var intent=JsonSerializer.Deserialize<LocalGmMailGrantCommand>(body,Json)??throw new InvalidDataException("Mail intent is absent");
                    operationId=intent.OperationId;reply=await GrantMailAsync(intent,requestToken);
                }
                else
                {
                    var intent=JsonSerializer.Deserialize<LocalGmCeraGrantCommand>(body,Json)??throw new InvalidDataException("Operator request is absent");
                    operationId=intent.OperationId;reply=await GrantAsync(intent,requestToken);
                }
                await WriteFrameAsync(pipe,JsonSerializer.SerializeToUtf8Bytes(reply,Json),MaximumResponseFrame,requestToken);
            }
            catch(OperationCanceledException) when(stoppingToken.IsCancellationRequested){break;}
            catch(Exception error)
            {
                // Unknown COMMIT is preserved by GameSession retirement. Never substitute a new operation ID or retry automatically.
                log.LogWarning(error,"OperatorCeraRequestFailed {OperationId}",operationId);
                if(pipe.IsConnected)
                    try
                    {
                        using var replyTimeout=new CancellationTokenSource(TimeSpan.FromSeconds(2));
                        string status=error is JsonException or InvalidDataException?"Rejected":"Unconfirmed";
                        string reason=error.Message.Length<=512?error.Message:error.Message[..512];
                        await WriteFrameAsync(pipe,JsonSerializer.SerializeToUtf8Bytes(new LocalGmOperatorReply(status,operationId,reason),Json),replyTimeout.Token);
                    }
                    catch(Exception replyFailure) when(replyFailure is IOException or OperationCanceledException or ObjectDisposedException){ }
            }
        }
    }
    public override async Task StopAsync(CancellationToken token)
    {try{await base.StopAsync(token);}finally{_sessions.Clear();}}

    public static async Task<LocalGmOperatorReply> CallAsync(string root,LocalGmCeraGrantCommand intent,CancellationToken token,Guid databaseId=default)
    {
        using var pipe=new NamedPipeClientStream(".",PipeName(root,databaseId),PipeDirection.InOut,PipeOptions.Asynchronous|PipeOptions.CurrentUserOnly);
        await pipe.ConnectAsync(5000,token);
        await WriteFrameAsync(pipe,JsonSerializer.SerializeToUtf8Bytes(intent,Json),token);
        return JsonSerializer.Deserialize<LocalGmOperatorReply>(await ReadFrameAsync(pipe,token),Json)
            ??throw new InvalidDataException("Operator response is absent");
    }
    public static async Task<int> RunClientAsync(string[] args)
    {
        var values=new Dictionary<string,string>(StringComparer.Ordinal);
        for(int at=0;at<args.Length;at+=2)
            if(at+1>=args.Length||args[at] is not ("--root" or "--database-id" or "--gm-cera" or "--account" or "--character" or "--operation-id" or "--reason")
                ||!values.TryAdd(args[at],args[at+1]))throw new ArgumentException("Operator arguments require unique --gm-cera --account --character --operation-id --reason with optional --root and --database-id");
        string Value(string name)=>values.TryGetValue(name,out string? value)?value:throw new ArgumentException("Missing "+name);
        if(!long.TryParse(Value("--gm-cera"),NumberStyles.None,CultureInfo.InvariantCulture,out long amount)||amount is <=0 or >int.MaxValue
            ||!ushort.TryParse(Value("--character"),NumberStyles.None,CultureInfo.InvariantCulture,out ushort character)||character==0
            ||!Guid.TryParse(Value("--operation-id"),out Guid operationId)||operationId==Guid.Empty)throw new ArgumentException("Invalid operator grant quantity, character or stable operation ID");
        var intent=new LocalGmCeraGrantCommand(Value("--account"),character,amount,operationId,Value("--reason"));
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(20));
        string root=values.GetValueOrDefault("--root",Directory.GetCurrentDirectory());
        var result=await CallAsync(root,intent,timeout.Token,MySqlRuntimeConfiguration.OperatorDatabaseId(root,values.GetValueOrDefault("--database-id")));
        Console.WriteLine(JsonSerializer.Serialize(result));
        return (result.Status is "Granted" or "Replay")&&result.ReadBack?0:1;
    }
    public static async Task<LocalGmOperatorReply> CallWalletAsync(string root,LocalGmWalletGrantCommand intent,CancellationToken token,Guid databaseId=default)
    {
        using var pipe=new NamedPipeClientStream(".",PipeName(root,databaseId),PipeDirection.InOut,PipeOptions.Asynchronous|PipeOptions.CurrentUserOnly);
        await pipe.ConnectAsync(5000,token);
        await WriteFrameAsync(pipe,JsonSerializer.SerializeToUtf8Bytes(intent,Json),token);
        return JsonSerializer.Deserialize<LocalGmOperatorReply>(await ReadFrameAsync(pipe,token),Json)??throw new InvalidDataException("Wallet response is absent");
    }
    public static async Task<int> RunWalletClientAsync(string[] args)
    {
        var values=new Dictionary<string,string>(StringComparer.Ordinal);
        for(int at=0;at<args.Length;at+=2)
            if(at+1>=args.Length||args[at] is not ("--root" or "--database-id" or "--gm-wallet" or "--cera" or "--gold" or "--account" or "--character" or "--reason")
                ||!values.TryAdd(args[at],args[at+1]))throw new ArgumentException("Wallet arguments require unique --gm-wallet <character-bound GUID> --cera --gold --account --character --reason with optional --root and --database-id");
        string Value(string key)=>values.TryGetValue(key,out var value)?value:throw new ArgumentException("Missing "+key);
        if(!long.TryParse(Value("--cera"),NumberStyles.None,CultureInfo.InvariantCulture,out long cera)
            ||!long.TryParse(Value("--gold"),NumberStyles.None,CultureInfo.InvariantCulture,out long gold)
            ||!ushort.TryParse(Value("--character"),NumberStyles.None,CultureInfo.InvariantCulture,out ushort character)
            ||!Guid.TryParse(Value("--gm-wallet"),out var operation))throw new ArgumentException("Invalid wallet arguments");
        var intent=new LocalGmWalletGrantCommand(Value("--account"),character,cera,gold,operation,Value("--reason"));
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(20));
        string root=values.GetValueOrDefault("--root",Directory.GetCurrentDirectory());
        var result=await CallWalletAsync(root,intent,timeout.Token,MySqlRuntimeConfiguration.OperatorDatabaseId(root,values.GetValueOrDefault("--database-id")));
        Console.WriteLine(JsonSerializer.Serialize(result));
        return (result.Status is "Granted" or "Replay")&&result.ReadBack?0:1;
    }
    private static ValueTask<byte[]> ReadFrameAsync(Stream stream,CancellationToken token)
        =>ReadFrameAsync(stream,MaximumResponseFrame,token);
    private static async ValueTask<byte[]> ReadFrameAsync(Stream stream,int maxBytes,CancellationToken token)
    {
        byte[] header=new byte[4];await stream.ReadExactlyAsync(header,token);
        int length=BinaryPrimitives.ReadInt32LittleEndian(header);
        if(length is <=0 || length>maxBytes)throw new InvalidDataException("Operator IPC frame exceeds its bounded size");
        byte[] body=new byte[length];await stream.ReadExactlyAsync(body,token);return body;
    }
    private static ValueTask WriteFrameAsync(Stream stream,byte[] body,CancellationToken token)
        =>WriteFrameAsync(stream,body,MaximumRequestFrame,token);
    private static async ValueTask WriteFrameAsync(Stream stream,byte[] body,int maxBytes,CancellationToken token)
    {
        if(body.Length is <=0 || body.Length>maxBytes)throw new InvalidDataException("Operator IPC result exceeds its bounded size");
        byte[] header=new byte[4];BinaryPrimitives.WriteInt32LittleEndian(header,body.Length);
        await stream.WriteAsync(header,token);await stream.WriteAsync(body,token);await stream.FlushAsync(token);
    }
}
