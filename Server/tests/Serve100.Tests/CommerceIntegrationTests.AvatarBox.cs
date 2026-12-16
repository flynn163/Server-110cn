using MySqlConnector;
using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Storage;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class CommerceIntegrationTests
{
    private static IEnumerable<(string,Func<Task>)> AvatarBoxCases()
    {
        yield return("Avatar box synthetic160 vectors and exact PVF categories models abilities",AvatarBoxVectors);
    }
    private sealed class BoxCatalog(LocalItemTemplate source) : ILocalCashAvatarCatalog
    {
        public LocalAvatarBoxDefinition Definition {get;}=BoxDefinition() with {Source=source};
        public LocalAvatarBoxDefinition? FindBox(uint template)=>template==490709620?Definition:null;
        public LocalCashAvatarOffer Resolve(LocalCharacter c,uint id,byte flag,byte ability,byte model)=>throw new InvalidDataException();
    }
    private static string BoxText()=>CommerceTests.SaintPackageRewardDefinition(490709620)
        +"[booster category num]\n2 16 2\n[booster selection num]\n0\n"
        +string.Concat(Enumerable.Range(0,32).Select(n=>$"[booster select category]\n{n/2} {n%2}\n[avatar]\n"
            +string.Concat(Enumerable.Range(0,9).Select(i=>$"{60100+i} 1 {(i==8?4:3)} 0\n"))+"[/avatar]\n[/booster select category]\n"));
    private static (string Definition,string Hash) BoxEquipment(uint id)
    {
        string[] parts=["hat","hair","face","coat","pants","shoes","breast","waist","skin"];
        return ($"[equipment type]\n`[{parts[id-60100]} avatar]` 0\n[attach type]\n`[trade]`\n[usable job]\n`[all]`\n"
            +"[avatar type select]\n7 0 0 1000 0 0 0 30 0 0 2000 0 0 0 0 0 0 4000 0 0 0 0 0 0 4400 0 0 2 `[M socket]` `[M socket]`\n[/avatar type select]\n"
            +"[avatar select ability]\n0 `[HP MAX]` `+` 280 1 `[MP MAX]` `+` 280\n[/avatar select ability]\n",Hash);
    }
    private static LocalAvatarBoxDefinition BoxDefinition(string? text=null)=>LocalCashAvatarCatalog.ParseAvatarBox(text??BoxText(),Hash,BoxEquipment,
        ImmutableDictionary<uint,ImmutableDictionary<byte,ushort>>.Empty);
    // Synthetic vector built independently; no raw player capture is checked in.
    private static byte[] BoxBody(ushort slot=3)
    {
        var body=new byte[91];BinaryPrimitives.WriteUInt16LittleEndian(body,slot);body[2]=1;body[6]=1;body[7]=1;body[44]=9;
        for(int i=0;i<9;i++)
        {
            BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(8+4*i),(uint)(60100+i));
            BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(45+5*i),(uint)(60100+i));body[49+5*i]=(byte)(i%2);
        }
        return body;
    }
    private static LocalAvatarBoxCommand BoxCommand(ushort sequence=900)
        =>new(sequence,3,1,1,Enumerable.Range(0,9).Select(i=>new LocalAvatarBoxChoice((uint)(60100+i),(byte)(i%2))).ToImmutableArray());
    private static byte[] BoxAck()
    {
        var body=new byte[108];body[0]=1;BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(2),490709620);
        body[6]=3;body[8]=1;body[16]=9;
        for(int i=0;i<9;i++){BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(18+10*i),(uint)(60100+i));body[22+10*i]=1;body[27+10*i]=1;}
        return body;
    }
    private static Task AvatarBoxVectors()
    {
        var body=BoxBody();var request=LocalAvatarBoxPackets.Read(body);Check.Equal((ushort)3,request.Slot);
        Check.Equal((byte)1,request.Category);Check.Equal((byte)1,request.Color);Check.Equal(60108u,request.Choices[8].TemplateId);
        Check.Bytes(BoxAck(),LocalCommercePackets.SelectionBoxOpened(490709620,3,request.Choices.Select(c=>new LocalSelectionBoxReward(c.TemplateId,1,1)).ToArray()));
        foreach(int offset in new[]{2,6,7,44,45,49,90})
        {
            byte[] malformed=(byte[])body.Clone();malformed[offset]=255;
            Check.Throws<ProtocolException>(()=>LocalAvatarBoxPackets.Read(malformed));
        }
        Check.Throws<ProtocolException>(()=>LocalAvatarBoxPackets.Read(body[..90]));
        Check.Throws<ProtocolException>(()=>LocalAvatarBoxPackets.Read([..body,0]));
        var definition=BoxDefinition();Check.Equal(32,definition.Categories.Length);
        var skin=definition.Categories[0].Products[8];Check.Equal((byte)2,skin.Template.InitialAvatarSocketCount);
        var expected=new byte[30];Convert.FromHexString("EFFFFFFFFFFFEFFFFFFFFFFF").CopyTo(expected,0);
        Check.Bytes(expected,LocalSpecialAssetsRules.InitialAvatarSockets(skin.Template).ToArray());
        foreach(string invalid in new[]{BoxText().Replace("60108 1 4 0","60108 2 4 0"),BoxText().Replace("60108 1 4 0","60108 1 4 1"),
            BoxText().Replace("60108 1 4 0","60107 1 3 0"),BoxText().Replace("[avatar]","[etc]"),BoxText().Replace("2 16 2","2 16 3")})
            Check.Throws<InvalidDataException>(()=>BoxDefinition(invalid));
        return Task.CompletedTask;
    }
    private static async Task AvatarBoxTcp()
    {
        string folder=Path.Combine(Program.Work,"avatar-box-tcp");Directory.CreateDirectory(folder);await using var path=await CommerceTestDatabase.CreateAsync();
        await Seed(path);Sql(path,"UPDATE local_entry_accounts SET cera=40000,asset_revision=asset_revision+1");
        var catalog=CommerceTests.FixtureCatalog(cashServices:true,saintPackage:true);var boxes=new BoxCatalog(catalog.ResolvePackage(490709585).Contents.Single(c=>c.Template.TemplateId==490709620).Template);LocalSpecialAssetsState committed;
        await using(var fixture=await Fixture.Create(folder,path,commerce:catalog,avatars:boxes,acquisitionProjection:true))
        {
            using(var socket=await fixture.Open())
            {
                await Enter(socket);await Send(socket,64,CommerceTests.CashCartBody(106034),880);
                await Expected(socket,1,64,880);await Expected(socket,0,53,880);AssertMileageSnapshot((await Expected(socket,0,413,880)).Body);await Expected(socket,0,14,880);
                await Send(socket,510,[65,0,0],881);await Expected(socket,1,510,881);await Expected(socket,0,14,881);await Expected(socket,0,14,881);
                await CashCartBarrier(socket,882);
                var before=await fixture.Store.ReadAssetsAsync(fixture.Account,default);string facts=CashCartFacts(path);
                var account=fixture.Account;var source=before.Items.Single(r=>r.Template.TemplateId==490709620);
                var request=BoxCommand();var now=DateTimeOffset.UtcNow;
                foreach(var bad in new[]{request with {Category=16},request with {Color=2},request with {Choices=default},
                    request with {Choices=request.Choices.SetItem(0,new(60100,2))},request with {Choices=request.Choices.RemoveAt(8)},
                    request with {Choices=request.Choices.SetItem(1,request.Choices[0])}})
                    Check.Throws<InvalidDataException>(()=>LocalAvatarBoxRules.Plan(account,before,bad,boxes.Definition,now,out _));
                Check.Throws<InvalidDataException>(()=>LocalAvatarBoxRules.Plan(account,before,request,boxes.Definition,DateTimeOffset.FromUnixTimeSeconds(source.Attributes.ExpiresAt!.Value),out _));
                Check.Throws<InvalidDataException>(()=>LocalAvatarBoxRules.Plan(account,before with {Items=before.Items.Replace(source,source with {Attributes=source.Attributes with {Locked=true}})},request,boxes.Definition,now,out _));
                var planned=LocalAvatarBoxRules.Plan(account,before,request,boxes.Definition,now,out _);
                var sample=planned.Gameplay.SpecialAssets.Items[0];
                var full=account with {Selected=account.Selected! with {Gameplay=account.Selected.Gameplay with {SpecialAssets=new(Enumerable.Range(0,202).Select(i=>
                    sample with {Slot=(ushort)i,InstanceId=Guid.NewGuid(),Avatar=sample.Avatar! with {DetailId=Guid.NewGuid()}}).ToImmutableArray())}}};
                Check.Throws<InvalidDataException>(()=>LocalAvatarBoxRules.Plan(full,before,request,boxes.Definition,now,out _));
                byte[] wrong=BoxBody();wrong[49]=2;await Send(socket,160,wrong,890);
                await GiftRefused(socket,160,890);await CashCartBarrier(socket,891);Check.Equal(facts,CashCartFacts(path));
                Sql(path,"CREATE TRIGGER reject_avatar_box BEFORE UPDATE ON local_entry_characters FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='avatar box rollback'");
                await Send(socket,160,BoxBody(),900);await GiftRefused(socket,160,900);
                await CashCartBarrier(socket,901);Check.Equal(facts,CashCartFacts(path));Check.Equal(0,fixture.Account.Selected!.Gameplay.SpecialAssets.Items.Length);
                Check.True(LocalItemRules.SameAssets(before,await fixture.Store.ReadAssetsAsync(fixture.Account,default)));
                Sql(path,"DROP TRIGGER reject_avatar_box");
                for(int replay=0;replay<2;replay++)
                {
                    await Send(socket,160,BoxBody(),900);Check.Bytes(BoxAck(),(await Expected(socket,1,160,900)).Body);
                    if(replay==0)Check.Bytes(LocalAssetsPackets.OrdinaryBagDelta(null,[],[source.Slot]),(await Expected(socket,0,14,900)).Body);
                    else await Expected(socket,0,13,900);
                    byte[] bag=(await Expected(socket,0,13,900)).Body;
                    Check.Equal(5+9*165+30,bag.Length);Check.Equal((byte)1,bag[0]);Check.Equal((ushort)9,BinaryPrimitives.ReadUInt16LittleEndian(bag.AsSpan(3)));
                    await CashCartBarrier(socket,(ushort)(902+replay));
                    var saved=await fixture.Store.ReadAssetsAsync(fixture.Account,default);
                    Check.Equal(before.Revision+1,saved.Revision);Check.Equal(before.Cera,saved.Cera);Check.Equal(before.Gold,saved.Gold);
                    Check.True(saved.Items.All(r=>r.Template.TemplateId!=490709620));Check.Equal(9,saved.Items.Length);
                    committed=fixture.Account.Selected!.Gameplay.SpecialAssets;Check.Equal(9,committed.Items.Length);
                    Check.Equal(18,committed.Items.SelectMany(r=>new[]{r.InstanceId,r.Avatar!.DetailId}).Distinct().Count());
                    for(int i=0;i<9;i++){var row=committed.Items[i];Check.Equal((uint)(60100+i),row.Template.TemplateId);Check.Equal((ushort)(i%2),row.Attributes.Durability);Check.Equal((byte)(i%2),row.Core153[11]);}
                    Check.Bytes(LocalSpecialAssetsRules.InitialAvatarSockets(boxes.Definition.Categories[0].Products[8].Template).ToArray(),committed.Items[8].Avatar!.Sockets.ToArray());
                }
                committed=fixture.Account.Selected!.Gameplay.SpecialAssets;
            }
            using var reconnect=await fixture.Open();await Enter(reconnect);
            var cold=await (await path.OpenStoreAsync()).ReadLocalEntryAsync(fixture.Account.OwnerGuid,fixture.Account.Epoch,default);
            Check.True(LocalSpecialAssetsRules.SameState(committed,cold.Selected!.Gameplay.SpecialAssets));
            await Send(reconnect,160,BoxBody(),900);await GiftRefused(reconnect,160,900);await CashCartBarrier(reconnect,904);
            Check.True(LocalSpecialAssetsRules.SameState(committed,fixture.Account.Selected!.Gameplay.SpecialAssets));
        }
    }
}
