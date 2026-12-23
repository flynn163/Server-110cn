using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DNF110.Danjin;
using Serve100.Game;

namespace Serve100.Host;

internal sealed record SalvageCatalog(Func<uint,(string Name,int Rarity)?> Equipment, Func<uint,string?> Material,
    Func<LocalBattlePassDefinition?> BattlePass, Func<uint,bool>? SupportsUnidentified=null);

internal static partial class DanjinAssistant
{
    private static async Task<JarReply> SalvageAsync(RouteContext context,LocalAccountSnapshot account,LocalCharacter character,
        LocalChannelState town,LocalAssetsSnapshot assets,JarAction action,Receipt receipt,SalvageCatalog? catalog,CancellationToken token)
    {
        if(catalog==null)return new("Offline","本服尚未启用分解助手。");
        var items=new List<SalvageItem>();
        // Older launchers only understand Equipment and must not select newly eligible items silently.
        var additional=new List<SalvageItem>();
        var blocked=new List<ProtectedGear>();
        var bySlot=new Dictionary<ushort,Guid>();
        var fingerprints=new StringBuilder();
        foreach(var row in LocalItemRules.All(assets).OrderBy(x=>x.Slot))
        {
            if(row.Location!=0 || row.Slot is <9 or >64 ||
                row.Template.Kind is not (LocalItemKind.Weapon or LocalItemKind.Equipment)) continue;
            uint id=row.Template.TemplateId;
            var reason=LocalSalvageSelection.ProtectionReason(character,row,assets);
            if(reason!=null && action.Action!="salvageList")continue;
            var info=catalog.Equipment(id);
            if(info==null) reason??="缺少可用的分解配方";
            bool hidden=row.Attributes.HasUnidentifiedAmplification;
            bool exchange=row.Attributes.EpicExchangeInstance;
            if(exchange && info?.Rarity!=4)reason??="特殊兑换装备";
            if(hidden && reason==null)
            {
                try
                {
                    if(catalog.SupportsUnidentified?.Invoke(id)!=true)reason="分解机不支持此异界气息装备";
                }
                catch(Exception e) when(e is InvalidDataException or IOException or OverflowException or FormatException)
                { reason="分解机配方不可用"; }
            }
            if(reason!=null || info is not {} label)
            {
                if(action.Action=="salvageList")
                    blocked.Add(new(row.Slot,info?.Name??$"装备 #{id}",reason??"无法识别装备"));
                continue;
            }
            bySlot.Add(row.Slot,row.InstanceId);
            string? note=hidden ? (exchange?"兑换史诗 · 未净化":"未净化") : exchange?"兑换史诗":null;
            (note==null?items:additional).Add(new(row.Slot,id,label.Name,label.Rarity,row.Template.MinimumLevel,note));
            fingerprints.Append(Preview(assets,row,town.SelectionGeneration));
        }
        string digest=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(fingerprints.ToString())));
        if(action.Action=="salvageList")
            return new("Ready",bySlot.Count==0?"没有符合条件的背包装备。":"勾选品质后可逐件取消。",character.Name,
                Equipment:items.ToArray(),Preview:digest,AdditionalEquipment:additional.ToArray(),Protected:blocked.ToArray());
        if(action.Action!="salvage" || action.Slots is not {} slots || digest!=action.Preview || !slots.All(bySlot.ContainsKey))
            return new("Stale","角色或背包已变动，请刷新后重新选择。",character.Name);

        var selection=new LocalSalvageSelection(action.Operation,
            new(account.Account,account.OwnerGuid,account.Epoch,character.Id,town.SelectionGeneration),
            assets.Revision,assets.AccountRevision,slots.Select(s=>bySlot[s]).ToImmutableArray());
        var cmd=new LocalDisassembleCommand(0,0,ushort.MaxValue,30,slots.ToImmutableArray()){Assistant=selection};
        var effect=await context.Session.SubmitAsync(cmd,token);
        if(effect.Outcome is not LocalCommerceOutcome result || result.Result is LocalCommerceStatus.Replayed or LocalCommerceStatus.LeaseLost)
            return new("Unknown","请查询回执并核对背包。");
        if(result.Result is not LocalCommerceStatus.Disassembled || result.Assets is not {} after)
            return receipt.Salvage=new("Rejected","未分解。请检查背包空间、装备状态及分解条件，刷新后再试。",character.Name,Operation:action.Operation);
        var rewards=result.Grants.GroupBy(g=>g.TemplateId).Select(g=>new JarReward(g.Key,$"材料 #{g.Key}",g.Sum(r=>(long)r.Granted),false)).ToArray();
        receipt.Salvage=new("Salvaged","分解成功，材料已入账。",character.Name,Operation:action.Operation,Debited:slots.Length,Rewards:rewards);
        try
        {
            for(int i=0;i<rewards.Length;i++)
                if(catalog.Material(rewards[i].Template) is {} name)rewards[i]=rewards[i] with {Name=name};
            await context.RecordResultAsync("Client110SalvageCommitted",JsonSerializer.Serialize(new
            {action.Operation,character.Id,slots,after.Revision,Rewards=rewards.Select(r=>new{r.Template,r.Count})}));
        }
        catch(Exception){ /* Receipt and inventory projection survive a missing label or diagnostic. */ }
        try
        {
            await Client110FestivalItemsModule.ProjectDisassemblyAsync(context,0,0,assets,character.Gameplay,after,result,catalog.BattlePass,token);
        }
        catch(Exception)
        {
            receipt.Salvage=receipt.Salvage with {Message="分解已完成，游戏内刷新未确认，请重新登录核对。"};
        }
        return receipt.Salvage;
    }
}
