namespace Serve100.Game;

public sealed record LocalAccountCargoGoldCommand(ushort Seq,bool Deposit,uint Amount) : LocalCommerceCommand(Seq);

public static class LocalAccountCargoGoldRules
{
    public static LocalAssetsSnapshot Plan(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalAccountCargoGoldCommand command,LocalAccountCargoDefinition definition)
    {
        LocalAssetsRules.Validate(before,account);
        if(before.AccountCargoCapacity==0)throw new InvalidDataException("Account cargo is not open");
        // 110CN 客户端/账号存档可把栏位扩到 256，而 etc/accountcargo.etc 的升级表最高只到 240：
        // 精确匹配找不到阶段时回退到不高于当前栏位的最高阶段；超过表内最高栏位的账号
        // （如 256）按账号金库可承载的最大值 int.MaxValue 处理，避免合法存取被误判为不可用。
        var stage=definition.Stages.LastOrDefault(s=>s.Capacity<=before.AccountCargoCapacity)
            ??throw new InvalidDataException("Account cargo gold limit is unavailable");
        long limit=before.AccountCargoCapacity>definition.Stages[^1].Capacity
            ?int.MaxValue:Math.Min((long)stage.GoldLimit,int.MaxValue);
        if(command.Amount==0 || command.Amount>int.MaxValue)throw new InvalidDataException("Account cargo transfer amount is invalid");
        long amount=command.Amount;
        if(command.Deposit)
        {
            if(before.Gold<amount)throw new InvalidDataException("Account cargo deposit gold is insufficient");
            if(before.AccountCargoGold+amount>limit)
                throw new InvalidDataException("Account cargo gold limit exceeded");
        }
        else if(before.AccountCargoGold<amount)throw new InvalidDataException("Account cargo withdrawal gold is insufficient");
        var next=before with {Gold=before.Gold+(command.Deposit?-amount:amount),
            AccountCargoGold=before.AccountCargoGold+(command.Deposit?amount:-amount)};
        if(next.Gold>uint.MaxValue)throw new InvalidDataException("Carried gold would exceed the prepared level limit");
        LocalAssetCarryingRules.ValidateTransition(account,before,next);
        LocalAssetsRules.Validate(next,account with {AccountCargoGold=next.AccountCargoGold});
        return next;
    }
    public static void Validate(LocalAccountSnapshot account,LocalAssetsSnapshot before,LocalAssetsSnapshot next,
        LocalAccountCargoGoldCommand command,ILocalCommerceCatalog catalog)
    {
        var planned=Plan(account,before,command,catalog.AccountCargo??throw new InvalidDataException("Account cargo resource is unavailable"));
        if(!LocalItemRules.SameAssets(planned,next))
            throw new InvalidDataException("Account cargo transfer must conserve gold and preserve all other asset facts");
    }
}
