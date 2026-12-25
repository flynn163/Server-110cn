using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;
using static Serve100.Tests.LocalGmGameTests;

namespace Serve100.Tests;

internal static class LocalCardUpgradeTests
{
    private const uint Card = 10307423;
    private const string Hash = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa";

    public static async Task Packets()
    {
        byte[] captured = Convert.FromHexString("00EA000300EA0000EA0000EA00");
        var request = LocalCardUpgradePackets.Read(captured);
        Check.Equal((ushort)234,request.TargetSlot);
        Check.True(request.MaterialSlots.SequenceEqual(new ushort[]{234,234,234}));
        Check.Equal(3,LocalCardUpgradePackets.Read(captured.Concat(new byte[3]).ToArray()).MaterialSlots.Length);
        Check.Throws<ProtocolException>(() => LocalCardUpgradePackets.Read(captured[..12]));
        Check.Throws<ProtocolException>(() => LocalCardUpgradePackets.Read(captured.Concat(new byte[]{1,0,0}).ToArray()));
        captured[7] = 1;
        Check.Throws<ProtocolException>(() => LocalCardUpgradePackets.Read(captured));
        await ProjectionReplacesOnlyChangedObjects();
    }

    public static Task MaterialLevels()
    {
        const long at = 1_770_000_000;
        var template = new LocalItemTemplate(Card,LocalItemKind.Stackable,233,288,ushort.MaxValue,1000,0,1,ushort.MaxValue,Hash)
            {MonsterCard=true};
        LocalItemAsset Row(ushort slot,byte level,uint count = 1) =>
            new(Guid.NewGuid(),template,count,0,slot,new(0,0){EnchantUpgradeCount=level},
                new byte[119].ToImmutableArray().SetItem(18,level),[]);
        var catalog = new Catalog(twoStages:true);
        var (account,before) = Client110ItemsAndGrowthTests.BuildTownSessionState(Guid.NewGuid(),[Row(233,0),Row(234,1,2),Row(235,2)]);
        LocalAssetsRules.Validate(before,account);
        foreach (ushort slot in new ushort[]{234,235})
            Check.Throws<InvalidDataException>(() => LocalCardUpgradeRules.Plan(account,before,
                new(1,233,[slot]),catalog,at,() => throw new Exception("Rolled with an upgraded material")));
        Check.Throws<InvalidDataException>(() => LocalCardUpgradeRules.Plan(account,before,
            new(1,234,[234]),catalog,at,() => throw new Exception("Rolled with an upgraded stack")));

        foreach (int roll in new[]{0,99})
        {
            var plan = LocalCardUpgradeRules.Plan(account,before,new(1,234,[233]),catalog,at,() => roll);
            LocalCardUpgradeRules.ValidatePlan(account,before,plan);
            Check.Equal(roll == 0,plan.Upgraded);
            Check.Equal(roll == 0 ? (byte)2 : (byte)1,plan.Level);
            Check.True(plan.Assets.Items.All(item => item.InstanceId != before.Items[0].InstanceId));
            Check.Equal(3L,plan.Assets.Items.Sum(item => (long)item.Count));
        }
        return Task.CompletedTask;
    }

    private static async Task ProjectionReplacesOnlyChangedObjects()
    {
        var account = LocalAccountSnapshot.Empty(Guid.NewGuid());
        var template = new LocalItemTemplate(Card,LocalItemKind.Stackable,233,288,ushort.MaxValue,1000,0,1,ushort.MaxValue,Hash)
            {MonsterCard=true,TradePolicy=new(1,false,Hash)};
        var core = new byte[119];
        core[18] = 1;
        var spentCard = new LocalItemAsset(Guid.NewGuid(),template,1,0,233,new(0,0)
            {EnchantUpgradeCount=1,TradeState=new(1,1,false,Hash)},
            core.ToImmutableArray(),[]);
        var before = new LocalAssetsSnapshot(Guid.Empty,0,0,0,[]) {Items=[spentCard]};
        var request = new LocalCardUpgradeCommand(41,234,[233]);
        var frames = new List<WirePacket>();
        foreach (bool replaced in new[]{true,false})
        {
            var resultCard = replaced ? spentCard with {InstanceId=Guid.NewGuid(),
                Attributes=spentCard.Attributes with {TradeState=new(0,1,false,Hash)}} : spentCard with {Count=2};
            var next = before with {Items=[resultCard]};
            var plan = new LocalCardUpgradePlan(request,next,before,new Catalog(),0,0,true,Card,1,233);
            var outcome = new LocalCardUpgradeOutcome(account,next,before,plan);
            await using var session = new GameSession(8,new ProjectionOwner(outcome));
            var route = LocalCardUpgradeModule.Routes().Single().Value;
            var context = new RouteContext(session,(data,_) =>
            {
                frames.Add(PacketCodec.Decode(data,TransportKind.Game,PacketDirection.ServerToClient));
                return ValueTask.CompletedTask;
            },(_,_) => ValueTask.CompletedTask);
            var packet = PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,595,41,[0,234,0,1,0,233,0]),
                TransportKind.Game,PacketDirection.ClientToServer);
            await route.HandleAsync(packet,context with {NativeRequestIsNew=true},default);
            Check.Equal(replaced?3:2,frames.Count);
            Check.Equal((ushort)595,frames[0].Opcode);
            if (replaced)
                Check.Equal(uint.MaxValue,System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(frames[1].Body.AsSpan(5)));
            Check.Equal(Card,System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(frames[^1].Body.AsSpan(5)));
            Check.Equal(replaced?(byte)0:(byte)1,frames[^1].Body[3+120]);
            frames.Clear();
        }
    }

    private sealed class ProjectionOwner(LocalCardUpgradeOutcome outcome) : ICommandExecutor
    {
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token) =>
            ValueTask.FromResult(new CommandEffect("LocalCardUpgrade",outcome));
    }

    public static async Task MySql()
    {
        var owner = new SessionOwner();
        await using var session = new GameSession(8,owner);
        await using var fixture = await NewMySql(session.Id);
        var template = new LocalItemTemplate(Card,LocalItemKind.Stackable,233,288,ushort.MaxValue,1000,0,1,ushort.MaxValue,Hash)
        {MonsterCard=true};
        var seed = LocalAssetMutations.PlanChange(fixture.Account,fixture.Assets,[],[new(template,8,new(0,0))],new(Gold:8000));
        await fixture.Save(fixture.Account.Selected!,seed);
        var plain = fixture.Assets.Items.Single(row => row.Template.TemplateId == Card);
        var request = new LocalCardUpgradeCommand(41,plain.Slot,[plain.Slot,plain.Slot,plain.Slot]);
        var catalog = new Catalog();
        var before = fixture.Assets;
        var plan = LocalCardUpgradeRules.Plan(fixture.Account,before,request,catalog,2_000_000_000,() => throw new Exception("Guaranteed roll used RNG"));
        var forged = plan with {Assets=plan.Assets with {Gold=plan.Assets.Gold+1}};
        await Check.ThrowsAsync<InvalidDataException>(async () => await fixture.AssetsStore.PrepareCardUpgradeAsync(fixture.Account,before,forged,default));
        using(var abandoned = await fixture.AssetsStore.PrepareCardUpgradeAsync(fixture.Account,before,plan,default)) {}
        await fixture.ColdUnchanged(before);

        var exec = new LocalCardUpgradeExecutor(fixture.AssetsStore,catalog,new FoundationExecutor(),() => 99,() => 2_000_000_000);
        owner.Executor = exec;
        owner.Seed = new(fixture.Account,fixture.Assets);
        await session.SubmitAsync(new ObserveFrameCommand("CardUpgradeTestBoot"));
        var frames = new List<WirePacket>();
        var context = new RouteContext(session,(data,_) =>
        {
            frames.Add(PacketCodec.Decode(data,TransportKind.Game,PacketDirection.ServerToClient));
            return ValueTask.CompletedTask;
        },(_,_) => ValueTask.CompletedTask);
        var route = LocalCardUpgradeModule.Routes().Single().Value;
        byte low = unchecked((byte)plain.Slot), high = (byte)(plain.Slot >> 8);
        byte[] body = [0,low,high,3,0,low,high,0,low,high,0,low,high];
        var packet = PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,595,41,body),
            TransportKind.Game,PacketDirection.ClientToServer);
        var result = await route.HandleAsync(packet,context with {NativeRequestIsNew=true},default);
        Check.Equal("LocalCardUpgradeUpgraded",result.Outcome);
        Check.Equal(2,frames.Count);
        Check.Equal((ushort)595,frames[0].Opcode);
        Check.Bytes([1,1,0x5f,0x47,0x9d,0,1],frames[0].Body);
        Check.Equal((ushort)14,frames[1].Opcode);
        fixture.Account = session.Snapshot.Get<LocalAccountSnapshot>()!;
        fixture.Assets = session.Snapshot.Get<LocalAssetsSnapshot>()!;
        frames.Clear();
        await route.HandleAsync(packet,context with {NativeRequestIsNew=false},default);
        Check.Bytes([0,22,0],frames.Single().Body);
        Check.Equal(fixture.Assets.Revision,session.Snapshot.Get<LocalAssetsSnapshot>()!.Revision);

        Check.Equal(before.Gold,fixture.Assets.Gold);
        var cards = fixture.Assets.Items.Where(row => row.Template.TemplateId == Card).ToArray();
        var upgraded = cards.Single(row => row.Attributes.EnchantUpgradeCount == 1);
        Check.Equal(1u,upgraded.Count);
        Check.Equal((byte)1,upgraded.Raw119[18]);
        Check.Equal(4u,cards.Single(row => row.InstanceId == plain.InstanceId).Count);


        var failed = (LocalCardUpgradeOutcome)fixture.Apply(await exec.ExecuteAsync(
            new LocalCardUpgradeCommand(42,plain.Slot,[plain.Slot]),fixture.Context,default)).Outcome!;
        Check.True(failed.Plan is { Upgraded:false });
        Check.Equal(3u,fixture.Assets.Items.Single(row => row.InstanceId == plain.InstanceId).Count);
        Check.Equal(before.Gold,fixture.Assets.Gold);


        var invalid = (LocalCardUpgradeOutcome)fixture.Apply(await exec.ExecuteAsync(
            new LocalCardUpgradeCommand(43,upgraded.Slot,[upgraded.Slot]),fixture.Context,default)).Outcome!;
        Check.True(invalid.Plan is null);
        Check.Equal(failed.Assets!.Revision,fixture.Assets.Revision);
        var insufficient = (LocalCardUpgradeOutcome)fixture.Apply(await exec.ExecuteAsync(
            new LocalCardUpgradeCommand(44,plain.Slot,[plain.Slot,plain.Slot,plain.Slot]),fixture.Context,default)).Outcome!;
        Check.True(insufficient.Plan is null);

        var certain = new LocalCardUpgradeExecutor(fixture.AssetsStore,catalog,new FoundationExecutor(),() => 0,() => 2_000_000_000);
        var second = (LocalCardUpgradeOutcome)fixture.Apply(await certain.ExecuteAsync(
            new LocalCardUpgradeCommand(45,plain.Slot,[plain.Slot,plain.Slot]),fixture.Context,default)).Outcome!;
        Check.True(second.Plan is { Upgraded:true });
        Check.Equal(upgraded.Slot,second.Plan!.ResultSlot);
        Check.Equal(2u,fixture.Assets.Items.Single(row => row.InstanceId == upgraded.InstanceId).Count);
        Check.True(fixture.Assets.Items.All(row => row.InstanceId != plain.InstanceId));

        await fixture.Save(fixture.Account.Selected!,LocalAssetMutations.PlanChange(fixture.Account,fixture.Assets,
            [],[new(template,4,new(0,0))],new()));
        var thirdTarget = fixture.Assets.Items.Single(row => row.Attributes.EnchantUpgradeCount == 0);
        var third = (LocalCardUpgradeOutcome)fixture.Apply(await certain.ExecuteAsync(
            new LocalCardUpgradeCommand(46,thirdTarget.Slot,[thirdTarget.Slot,thirdTarget.Slot,thirdTarget.Slot]),fixture.Context,default)).Outcome!;
        Check.True(third.Plan is { Upgraded:true });
        Check.Equal(upgraded.Slot,third.Plan!.ResultSlot);
        var final = fixture.Assets.Items.Single(row => row.Template.TemplateId == Card);
        Check.Equal(3u,final.Count);
        Check.Equal(upgraded.Attributes,final.Attributes);
        Check.True(upgraded.Raw119.SequenceEqual(final.Raw119));
        Check.Equal(before.Gold,fixture.Assets.Gold);
        await fixture.ColdUnchanged(fixture.Assets);

        // Older inventories can contain the same upgraded card split across different slots.
        var duplicate = final with {InstanceId=Guid.NewGuid(), Slot=thirdTarget.Slot, Count=1};
        var split = fixture.Assets with {Items=[final with {Count=2},duplicate]};
        var move = new LocalAssetMove(47,0,duplicate.Slot,Card,1,0,final.Slot,Card,0,uint.MaxValue,0,0);
        var (consolidated, _) = LocalAssetsRules.PlanContainerMove(fixture.Account,split,move);
        Check.True(LocalItemRules.Same(final,consolidated.Items.Single()));

        var cappedTemplate = template with {StackLimit=2};
        var full = final with {Template=cappedTemplate,Count=2};
        var plainSingle = thirdTarget with {Template=cappedTemplate,Count=1};
        var material = plainSingle with {InstanceId=Guid.NewGuid(),Slot=235};
        var capped = fixture.Assets with {Items=[full,plainSingle,material]};
        var retained = LocalCardUpgradeRules.Plan(fixture.Account,capped,
            new(48,plainSingle.Slot,[material.Slot]),catalog,2_000_000_000,() => 0);
        Check.Equal(plainSingle.Slot,retained.ResultSlot);
        Check.True(LocalItemRules.Same(full,retained.Assets.Items.Single(row => row.InstanceId == full.InstanceId)));
        Check.Throws<InvalidDataException>(() => LocalAssetsRules.PlanContainerMove(fixture.Account,
            fixture.Assets with {Items=retained.Assets.Items},move));

        var different = final with {Raw119=final.Raw119.SetItem(11,1), Count=2};
        var incompatible = fixture.Assets with {Items=[different,duplicate]};
        var (swapped, _) = LocalAssetsRules.PlanContainerMove(fixture.Account,incompatible,move);
        Check.Equal(2,swapped.Items.Length);
        Check.True(LocalItemRules.Same(different with {Slot=duplicate.Slot},swapped.Items.Single(row => row.Slot == duplicate.Slot)));
        Check.True(LocalItemRules.Same(duplicate with {Slot=final.Slot},swapped.Items.Single(row => row.Slot == final.Slot)));
    }

    internal sealed record SessionSeed(LocalAccountSnapshot Account,LocalAssetsSnapshot Assets) : IModuleOutcome
    {
        public string Status => "CardUpgradeTestBoot";
        public ImmutableArray<IModuleState> StateChanges => [Account,Assets];
    }

    internal sealed class SessionOwner : ICommandExecutor
    {
        public SessionSeed Seed { get; set; } = null!;
        public ICommandExecutor Executor { get; set; } = null!;
        public ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token) =>
            command is ObserveFrameCommand ? ValueTask.FromResult(new CommandEffect("CardUpgradeTestBoot",Seed))
                : Executor.ExecuteAsync(command,context,token);
    }
    private sealed class Catalog(bool twoStages = false) : ILocalCardUpgradeCatalog
    {
        public LocalCardUpgradeDefinition? Find(uint templateId) => templateId == Card ? new(3,twoStages ? [0,1,2] : [0,1],Hash) : null;
        public byte Chance(byte rarity,int materials) => rarity == 3 && materials is >= 1 and <= 3 ? (byte)(materials == 3 ? 100 : materials * 40) : (byte)0;
    }
}
