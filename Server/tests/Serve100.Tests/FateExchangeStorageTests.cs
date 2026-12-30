using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static partial class FateExchangeStorageTests
{
    private static readonly string Hash=new('A',64);
    private static readonly string ProductHash=new('B',64),MaterialHash=new('C',64);
    private static LocalItemTemplate Material=>new(490023498,LocalItemKind.Stackable,121,176,ushort.MaxValue,int.MaxValue,0,1,ushort.MaxValue,MaterialHash)
        {AccountCommonInventory=true};
    private static LocalItemTemplate Product(uint id)=>new(id,LocalItemKind.Stackable,65,120,ushort.MaxValue,999,0,1,ushort.MaxValue,ProductHash);
    internal static LocalFateExchangeDefinition Definition()=>new([new(400001285,400000197,38,1),new(400001286,400000199,135,0)],
        LocalFateExchangeRules.Products.ToImmutableDictionary(p=>p.Key,p=>new LocalFateExchangeOffer(Product(p.Key),Material,p.Value.Cost,p.Value.Period,"2030-11-11 06:00:00")),Hash,true);
    private static LocalNpcBuyCommand Buy(uint product,uint npc=400001285,uint shop=400000197)=>new(1,product,1,npc,shop);
    internal abstract class TransactionFixture<TStore>(TStore store) where TStore : ILocalEntryStore, ILocalAssetsStore
    {
        public TStore Store { get; } = store;
        public LocalAccountSnapshot Account = null!;
        public LocalAssetsSnapshot Assets = null!;

        protected async Task Seed(LocalItemTemplate? material=null)
        {
            using(var login=await Store.PrepareLoginAsync(Guid.NewGuid(),default)){login.Commit();Account=login.Proposed;}
            using(var list=await Store.PrepareSaveAsync(Account,Account with {Phase=LocalEntryPhase.CharacterList},false,default)){list.Commit();Account=list.Proposed;}
            foreach(string name in new[]{"ExchangeOne","ExchangeTwo"})using(var create=await Store.PrepareCreateAsync(Account,name,new(0,new(ImmutableDictionary<string,long>.Empty),Hash),1,default))
                {create.Commit();Account=create.Proposed;}
            using(var select=await Store.PrepareSaveAsync(Account,Account with {Selected=Account.Characters[0],Phase=LocalEntryPhase.TownReady},false,default)){select.Commit();Account=select.Proposed;}
            Assets=await Store.ReadAssetsAsync(Account,default);
            await Save(Assets,Account.Selected! with {Level=100,State=0});
            await Save(LocalAssetsRules.PlanGrant(Account,Assets,new LocalAssetGrant(material??Material,1000,new(0,0))));
        }

        public async Task Save(LocalAssetsSnapshot planned,LocalCharacter? character=null)
        {
            using var write=await Store.PrepareGameplayChangeAsync(Account,Assets,character??Account.Selected!,planned,default);
            write.Commit();Account=write.ProposedAccount;Assets=write.ProposedAssets;
        }
        public async Task Select(int index)
        {
            using(var list=await Store.PrepareSaveAsync(Account,Account with {Selected=null,Phase=LocalEntryPhase.CharacterList},false,default)){list.Commit();Account=list.Proposed;}
            using(var select=await Store.PrepareSaveAsync(Account,Account with {Selected=Account.Characters[index],Phase=LocalEntryPhase.TownReady},false,default)){select.Commit();Account=select.Proposed;}
            Assets=await Store.ReadAssetsAsync(Account,default);if(Account.Selected!.Level<100)await Save(Assets,Account.Selected with {Level=100,State=0});
        }
        public async Task MoveShop(bool camp)
        {
            var character=Account.Selected! with {Town=camp?(ushort)135:(ushort)38,Area=camp?(ushort)0:(ushort)1,Revision=checked(Account.Selected!.Revision+1)};
            using var move=await Store.PrepareSaveAsync(Account,Account with {Selected=character,Characters=Account.Characters.Select(c=>c.Id==character.Id?character:c).ToImmutableArray()},false,default);
            move.Commit();Account=move.Proposed;Assets=await Store.ReadAssetsAsync(Account,default);
        }
        public LocalAssetsSnapshot Plan(uint product,DateTimeOffset now)=>LocalFateExchangeRules.Plan(Account,Assets,Definition(),
            Account.Selected!.Town==135?Buy(product,400001286,400000199):Buy(product),now);
    }
}
