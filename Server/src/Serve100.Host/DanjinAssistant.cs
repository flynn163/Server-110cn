using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DNF110.Danjin;
using Microsoft.Extensions.Logging;
using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

internal static partial class DanjinAssistant
{
    // Only the last operation per live owner, accessed under its projection gate.
    private sealed class Receipt { public JarReply? Last; public JarReply? Salvage; }
    private static readonly ConditionalWeakTable<GameSession,Receipt> Receipts = new();

    internal static async Task RunAsync(string root, byte[] key, Func<string,string,RouteContext?> resolve,
        ILogger log, CancellationToken stop, SalvageCatalog? catalog=null)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(120));
        int sweep = 0;
        try
        {
            while (await timer.WaitForNextTickAsync(stop))
            {
                try
                {
                    if (++sweep >= 250)
                    {
                        sweep = 0;
                        foreach (string file in Directory.EnumerateFiles(root, "*.jar*"))
                        {
                            string name = Path.GetFileName(file);
                            if (name.Length > 32 && Guid.TryParseExact(name[..32], "N", out _)
                                && name[32..] is ".jar" or ".jar.reply" or ".jar.tmp" or ".jar.reply.tmp"
                                && File.GetLastWriteTimeUtc(file) < DateTime.UtcNow.AddMinutes(-1))
                                DanjinMailbox.Remove(file);
                        }
                    }
                    await Parallel.ForEachAsync(Directory.EnumerateFiles(root, "*.jar").Take(32),
                        new ParallelOptions { MaxDegreeOfParallelism = 8, CancellationToken = stop },
                        async (file, ct) =>
                        {
                            try
                            {
                                if (!Guid.TryParseExact(Path.GetFileNameWithoutExtension(file),"N",out var id)) return;
                                var req = DanjinMailbox.Read<JarRequest>(file,key);
                                DanjinMailbox.Remove(file);
                                var left = req.Deadline - DateTimeOffset.UtcNow;
                                if (req.Id != id || left <= TimeSpan.Zero || left > TimeSpan.FromSeconds(10)
                                    || !req.Command.Valid()) return;
                                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
                                timeout.CancelAfter(left);
                                var context = resolve(req.Account, req.Binding);
                                var reply = context is null ? new JarReply("Offline","请从本登录器进入角色并返回城镇。")
                                    : await ExecuteAsync(context,req.Account,req.Command,timeout.Token,catalog);
                                DanjinMailbox.Write(file+".reply",new JarResponse(req.Id,reply),key);
                            }
                            catch (OperationCanceledException) { }
                            catch (Exception e) { log.LogWarning("Danjin request incomplete {Error}", e.GetType().Name); }
                            finally { DanjinMailbox.Remove(file); }
                        });
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException)
                {
                    log.LogWarning("Danjin mailbox unavailable {Error}",e.GetType().Name);
                    await Task.Delay(3000,stop);
                }
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested) { }
    }

    internal static string Preview(LocalAssetsSnapshot assets, LocalItemAsset row, long selection) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(FormattableString.Invariant(
            $"{selection}/{assets.Owner:N}/{assets.Epoch}/{assets.CharacterId}/{assets.Revision}/{assets.AccountRevision}/{row.InstanceId:N}/{row.Slot}/{row.Template.TemplateId}/{row.Count}"))));

    internal static JarReward[] Summarize(LocalAncientHeroLuckyBoxOutcome result) =>
        result.Results.SelectMany(x => new[] { (Id:x.TemplateId, Qty:x.Count), (Id:x.LimitedTemplateId, Qty:x.LimitedCount) })
            .GroupBy(x => x.Id).Select(group => new JarReward(group.Key,
                result.RewardNames.GetValueOrDefault(group.Key) ?? $"道具 #{group.Key}",
                group.Sum(x => (long)x.Qty),LocalContractRegistry.TryGet(group.Key,out _)))
            .OrderByDescending(x => x.Count).ThenBy(x => x.Template).ToArray();

    internal static async Task<JarReply> ExecuteAsync(RouteContext context,string identity,JarAction action,CancellationToken token,
        SalvageCatalog? catalog=null)
    {
        var session=context.Session;
        var gate=LocalSessionProjectionGate.For(session);
        await gate.WaitAsync(token);
        try
        {
            var snapshot=session.Snapshot;
            if(!context.Client110Bridge || !action.Valid() || context.AuthenticatedAccount!=identity || !snapshot.Active ||
               snapshot.Get<LocalAccountSnapshot>() is not {} account || account.Account!=identity || !LocalEntryRules.Owns(account,session.Id))
                return new("Offline","请先登录游戏。");
            var receipt=Receipts.GetOrCreateValue(session);
            bool salvage=action.Action is "salvageList" or "salvage" or "salvageReceipt";
            if(action.Operation!=Guid.Empty && (salvage?receipt.Salvage:receipt.Last) is {} last && last.Operation==action.Operation)return last;
            if(action.Action is "receipt" or "salvageReceipt")return new("Unknown","未查到本次回执，请核对背包或联系管理员。");
            if(account is not {Phase:LocalEntryPhase.TownReady,Selected:{} character} ||
               snapshot.Get<LocalChannelState>() is not {Kind:LocalChannelKind.Town} town ||
               snapshot.Get<LocalDungeonState>() is {} run && run.Current(account) && run.Phase is not (LocalDungeonPhase.Idle or LocalDungeonPhase.Selecting))
                return new("Offline","请回到普通城镇再刷新。");
            var assets=snapshot.Get<LocalAssetsSnapshot>();
            if(assets?.Current(account)!=true || assets.AccountRevision!=account.AssetRevision)
            {
                var read=await session.SubmitAsync(new LocalAssetsReadCommand(),token);
                if(read.Outcome is not LocalAssetsOutcome {Result:LocalAssetsStatus.Projected,Assets:{} fresh}
                    || !fresh.Current(account) || fresh.AccountRevision!=account.AssetRevision)
                    return new("Stale","背包正在更新，请稍后刷新。");
                assets=fresh;
            }
            if(salvage)
                return await SalvageAsync(context,account,character,town,assets,action,receipt,catalog,token);
            var sources=LocalItemRules.All(assets).Where(x=>x.Location==0 && DanjinBatch.Supports(x.Template.TemplateId)
                && LocalItemQuickSlots.OpenInventory(x,assets) && !x.Attributes.Locked
                && !LocalFixedExpirationPolicy.IsExpired(x,DateTimeOffset.UtcNow.ToUnixTimeSeconds()))
                .OrderBy(x=>x.Slot).ToArray();
            if(action.Action=="list")
                return new("Ready",sources.Length==0?"没有找到可用的土罐，请检查锁定和有效期。":"选择一格土罐，按原奖池独立抽取。",
                    character.Name,sources.Select(x=>new JarStack(x.Slot,x.Template.TemplateId,x.Count,Preview(assets,x,town.SelectionGeneration))).ToArray());

            var source=sources.SingleOrDefault(row=>Preview(assets,row,town.SelectionGeneration)==action.Preview);
            if(source is null || source.Count<action.Count)
                return new("Stale","角色、背包或数量已变化，请刷新后重新选择。",character.Name);
            var request=new LocalAncientHeroLuckyBoxOpenCommand(0,0,source.Slot,source.Template.TemplateId,0)
            {
                Batch=new(action.Operation,action.Count,account.OwnerGuid,account.Epoch,character.Id,assets.Revision,
                    assets.AccountRevision,source.InstanceId,source.Count)
            };
            var effect=await session.SubmitAsync(request,token);
            if(effect.Outcome is not LocalAncientHeroLuckyBoxOutcome outcome)
                throw new InvalidDataException("Missing Danjin outcome");
            if(outcome.Result==LocalAncientHeroLuckyBoxStatus.Replay)
                return new("Unknown","重复请求，请核对背包。");
            if(outcome.Result!=LocalAncientHeroLuckyBoxStatus.Opened)
                return receipt.Last=new("Rejected",LocalAncientHeroLuckyBoxModule.Failure(outcome.Result,outcome.Reason,
                    true,outcome.DestinationCapacity,outcome.SourceRejection,0,action.Count),character.Name,Operation:action.Operation);

            var after=outcome.Assets!;
            uint remaining=LocalItemRules.All(after).SingleOrDefault(row=>row.Location==0 && row.Slot==source.Slot
                && row.Template.TemplateId==source.Template.TemplateId)?.Count??0;
            receipt.Last=new("Opened","奖励已结算",character.Name,Operation:action.Operation,Debited:outcome.Results.Length,
                Remaining:remaining,Rewards:Summarize(outcome));
            try
            {
                await context.RecordResultAsync("Client110DanjinCommitted",JsonSerializer.Serialize(new
                {
                    action.Operation,character.Id,source.Slot,source.Template.TemplateId,source.Count,
                    receipt.Last.Debited,remaining,after.Revision,Rewards=receipt.Last.Rewards!.Select(r=>new { r.Template,r.Count })
                }));
            }
            catch (Exception) { /* Diagnostics cannot change a committed result. */ }
            try
            {
                var frames=new List<byte[]>();
                LocalAncientHeroLuckyBoxModule.AddInventory(assets,outcome,after,(cls,op,body)=>
                    frames.Add(PacketCodec.EncodeGame(PacketDirection.ServerToClient,cls,op,0,body)));
                foreach(var frame in frames)await context.SendAsync(frame,token);
                if(assets.Premium!=after.Premium)
                    await Client110MallGiftModule.ProjectPremiumContractsAsync(context,0,after.Premium,
                        DateTimeOffset.UtcNow,includeZeroCharSlots:false,token);
            }
            catch (Exception)
            {
                receipt.Last=receipt.Last with {Message="奖励已结算，游戏内同步未确认，请重新登录核对。"};
            }
            return receipt.Last;
        }
        finally { gate.Release(); }
    }
}
