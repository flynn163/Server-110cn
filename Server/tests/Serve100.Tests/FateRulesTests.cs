using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

// Isolated MySQL fixtures use synthetic definitions unless the restored 110CN
// archive is explicitly supplied for the integration cases.
internal static partial class FateRulesTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Fate five-phase route freezes complete bodies and retries without points or phase rewards",Routes);
        yield return("Fate ranks enforce blessing budgets sin unlock caps and three distinct owned effects",RanksAndEquipment);
        yield return("Fate daily and weekly reset boundaries preserve settled reward receipts",RewardCalendar);
        yield return("Fate generic gameplay collection guard rejects forged sources and accepts only frozen pickup",CollectionSourceGuard);
    }
    public static IEnumerable<(string,Func<Task>)> MySqlCases()
    {
        if(!string.IsNullOrWhiteSpace(Environment.GetEnvironmentVariable("DNF110_FATE_PVF_PATH")))
        {
            yield return ("110CN Fate MySQL follows both introductions, five stages, reward replay, card choice and 4B death exit",Client110RewardReplay);
            yield return ("110CN Fate MySQL normal to challenge to extreme pays each daily bonus once across rollback and reconnect",Client110TierRewardReplay);
            yield return ("110CN Fate MySQL verifies both NPCs, seals, quotas, legacy sources and opening on the restored PVF",Client110ExchangeReplay);
            yield return ("110CN Fate Host MySQL verifies authorization, layered loading, node selection and return",Client110HostReplay);
        }
        yield return("Fate actual owner entry collection pickup retries shared UID and scene high-water survive return",CollectionTransaction);
        yield return("Fate completed phase and system mail share rollback and known COMMIT failure",SettlementRollback);
        yield return("Fate unknown MySQL COMMIT retires owner and reconnect forfeits only durable completed phases",UnknownCommitRecovery);
        yield return("Fate lost result acknowledgement reloads exact mail UIDs and never repeats daily phase rewards",LostResultAcknowledgement);
        yield return("Fate death return and ordinary reward reports preserve fatigue gold EXP and recovery barrier",DeathAndIsolation);
        yield return("Fate death reconnect forfeits pending rewards and restores a living native camp owner",DeadReconnect);
        yield return("Fate actual camp rank retry and three equipment choices retain the shared collection instances",CampMutations);
        yield return("Fate blessing reset rolls back exact ranks and recovers only committed state under a replacement owner",BlessingResetPersistence);
        yield return("Fate actual native shop validates the product kind job and price without minting assets or currency",ShopNoAssetMint);
        yield return("Fate actual empty consumption requires a living loaded run and preserves all durable assets",EmptyConsumptionIsolation);
        yield return("Fate native faction selection requires current living loaded run and grants no persistent assets",FactionIsolation);
        yield return("Fate native ability reports retain readonly prepared ownership and grant no durable facts",AbilityReportIsolation);
        yield return("Fate native19 node bodies preserve opaque bytes and reject altered retries without extra points",NativeNodeBodies);
        yield return("Fate native8 result preserves exact retries rollback and recovered phase reward identities",NativeResultBodies);
        yield return("Fate native result exit previews without change and commits only exact current result retries",NativeResultExit);
        yield return("Fate settled death reconnect restores camp health atomically without resettling rewards",SettledDeathReconnect);
        yield return("Fate actual result unknown COMMIT recovers exact committed mail UIDs or atomically settles the rolled-back run",UnknownResultCommit);
    }

    private static readonly string Hash=new('A',64);
    private static readonly DateTimeOffset FirstDay=new(2026,10,13,5,0,0,TimeSpan.Zero);
    private static LocalItemTemplate CollectionTemplate(int index)=>new((uint)(490023189+index),LocalItemKind.Stackable,
        121,176,ushort.MaxValue,1,0,1,ushort.MaxValue,Hash){FateCollection=true};
    private static LocalItemTemplate RewardTemplate(int index)=>new((uint)(490099001+index),LocalItemKind.Stackable,
        121,176,ushort.MaxValue,999,0,1,ushort.MaxValue,Hash);
    internal static LocalFateDefinition Definition(Func<int,Func<int,int>,int>? drop=null)
    {
        var layouts=ImmutableDictionary.CreateBuilder<(int,int),LocalFateLayout>();
        for(int grid=0;grid<5;grid++)for(int preset=0;preset<2;preset++)
        {
            var nodes=ImmutableDictionary<int,LocalFateNode>.Empty
                .Add(0,new(0,0,[1])).Add(1,new(1,1,[2,3])).Add(2,new(2,3,[])).Add(3,new(3,5,[2]));
            layouts.Add((grid,preset),new(grid,preset,nodes));
        }
        var loading=new LocalDungeonDefinition(400001963,100,0,0,0,new(0,0,400005147,
            [new(407003951,100,0,false),new(500000186,100,0,false)]))
            {ResourceHash=Hash,ExperienceMultiplier=0};
        return new(4171,loading.Id,100,loading,Hash)
        {
            Town=new(new(135,0,454,207,5),new(38,1,450,234,5),400001285,400001286,261),
            PointLimit=1000,SinPointLimit=40,StoryCapacity=6,DefaultGrid=0,
            Blessings=Enumerable.Range(0,7).Select(_=>new LocalFateRankRule(3,10)).ToImmutableArray(),
            Sins=Enumerable.Range(0,7).Select(_=>new LocalFateRankRule(3,20)).ToImmutableArray(),
            Collection=Enumerable.Range(0,24).Select(i=>new LocalFateCollectionItem(101+i,(ushort)i,CollectionTemplate(i))).ToImmutableArray(),
            Rewards=Enumerable.Range(0,5).Select(i=>new LocalFatePhaseReward(RewardTemplate(i),(uint)(i+1))).ToImmutableArray(),
            Layouts=layouts.ToImmutable(),
            Points=ImmutableDictionary<int,ImmutableArray<int>>.Empty.Add(0,[0,0,0,0,0])
                .Add(1,[10,10,10,10,10]).Add(3,[20,20,20,20,20]).Add(5,[0,0,0,0,0]),
            BossPositions=Enumerable.Range(0,5).Select(i=>new LocalFateBossPosition((ushort)(100+i),200)).ToImmutableArray(),
            ShopNodeTypes=ImmutableHashSet.Create(5),ShopMapId=400005357,ShopNpc=400001293,
            ShopProducts=Enumerable.Range(0,24).Select(i=>checked((int)CollectionTemplate(i).TemplateId)).ToImmutableHashSet(),
            ShopPrices=ImmutableDictionary<(byte,int,int),int>.Empty.Add((0,1,91),100).Add((0,2,400310637),300).Add((11,1,113),100),
            InstanceBuff=1149,BuffMinimumLevel=1,BuffMaximumLevel=100,ArchivedEventReactivated=true,
            SelectCollectionEffect=drop
        };
    }
    private static LocalFateProfile NewRun(LocalFateDefinition definition)=>LocalFateProfile.Empty with
    {
        Run=new(Guid.NewGuid(),definition.ResourceHash,[0,0,0,0,0,0,0,0,0,0])
            {EventId=definition.EventId,DungeonId=definition.DungeonId,PhaseRewards=definition.Rewards,Collection=definition.Collection,
                ShopNodes=Enumerable.Range(0,5).Select(phase=>$"{phase}:3").ToImmutableHashSet(),ShopProducts=definition.ShopProducts}
    };
    internal static LocalFateNodeCommand Node(int phase,int node,uint shopPoints=0)
    {
        var body=new byte[24];body[0]=7;body[12]=0x41;body[13]=(byte)phase;body[14]=(byte)node;
        BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(15),shopPoints);
        return new(phase,node,shopPoints,body.ToImmutableArray());
    }
    private static LocalFatePickupCommand Pickup(uint scene)
    {
        var body=new byte[24];BinaryPrimitives.WriteUInt32LittleEndian(body,scene);
        return new(scene,body.ToImmutableArray());
    }
    internal static LocalFatePickupCommand Pickup(LocalFateGroundDrop ground)
    {
        var body=Pickup(ground.ObjectKey).CompleteBody.ToArray();
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(12),ground.X);
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(14),ground.Y);
        return new(ground.ObjectKey,body.ToImmutableArray());
    }
    private static LocalFateResultCommand Result()=>new(new byte[16].ToImmutableArray());
    private static LocalFateRankCommand Rank(int action,int rank,string identity)
    {
        var body=new byte[16];BinaryPrimitives.WriteInt32LittleEndian(body,4171);
        BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(4),action);BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(8),rank);
        return new(action,rank,identity,body.ToImmutableArray());
    }
    private static LocalFateEquipCommand Equip(int effect,int slot)
    {
        var body=new byte[8];BinaryPrimitives.WriteInt32LittleEndian(body,effect);BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(4),slot);
        return new(effect,slot,$"equip:{effect}:{slot}",body.ToImmutableArray());
    }
    private static LocalFateDeathCommand Death(ushort character)
    {
        var body=new byte[6];BinaryPrimitives.WriteUInt16LittleEndian(body,100);
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(2),200);BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(4),character);
        return new(100,200,character,body.ToImmutableArray());
    }
    private static LocalFateProfile Finish(LocalFateProfile profile,LocalFateDefinition definition,DateTimeOffset now)
    {
        for(int phase=0;phase<5;phase++)foreach(int node in new[]{0,1,2})
            profile=LocalFateRules.Node(profile,definition,Node(phase,node),now).Profile;
        return profile;
    }

    private static Task Routes()
    {
        var definition=Definition();LocalFateRules.ValidateDefinition(definition);
        var chosen=LocalFateRules.ChoosePresets(definition,maximum=>maximum-1);
        Check.True(chosen.SequenceEqual(new[]{0,1,0,1,0,1,0,1,0,1}));
        Check.Throws<InvalidDataException>(()=>LocalFateRules.ChoosePresets(definition,maximum=>maximum));
        Check.Throws<InvalidDataException>(()=>LocalFateRules.ValidatePresets([0,0],definition));
        var profile=NewRun(definition);
        foreach(var bad in new[]{Node(0,1),Node(1,0),Node(0,99),Node(5,0),Node(0,0) with {Phase=1},
            Node(0,0) with {CompleteBody=[]},Node(0,0) with {ReportedShopPoints=7}})
            Check.Throws<InvalidDataException>(()=>LocalFateRules.Node(profile,definition,bad,FirstDay));
        for(int phase=0;phase<5;phase++)foreach(int node in new[]{0,1,2})
        {
            var command=Node(phase,node,777);var next=LocalFateRules.Node(profile,definition,command,FirstDay);
            Check.True(!next.Replay);profile=next.Profile;
            int points=profile.ArchangelPoints,pending=profile.Run!.PendingRewards.Length;
            var replay=LocalFateRules.Node(profile,definition,command,FirstDay.AddDays(7));
            Check.True(replay.Replay);Check.Equal(points,replay.Profile.ArchangelPoints);Check.Equal(pending,replay.Profile.Run!.PendingRewards.Length);
            byte[] changed=command.CompleteBody.ToArray();changed[0]^=1;
            Check.Throws<InvalidDataException>(()=>LocalFateRules.Node(profile,definition,command with {CompleteBody=changed.ToImmutableArray()},FirstDay));
            if(node==0)Check.Throws<InvalidDataException>(()=>LocalFateRules.Node(profile,definition,Node(phase,2),FirstDay));
        }
        Check.Equal(150,profile.ArchangelPoints);Check.Equal(150,profile.Run!.EarnedPoints);
        Check.True(profile.Run.CompletedPhases.SetEquals(new[]{0,1,2,3,4}));Check.Equal(5,profile.Run.PendingRewards.Length);
        Check.Equal(1,profile.StoryCount);Check.Equal(15,profile.Run.CompletedNodes.Count);
        Check.Throws<InvalidDataException>(()=>LocalFateRules.Node(profile,definition,Node(4,3),FirstDay));
        // A new phase may report the first source edge directly, as the native client does.
        var direct=NewRun(definition);
        foreach(int node in new[]{0,1,2})direct=LocalFateRules.Node(direct,definition,Node(0,node),FirstDay).Profile;
        direct=LocalFateRules.Node(direct,definition,Node(1,1),FirstDay).Profile;Check.Equal(1,direct.Run!.LastNode!.Value);
        Check.Throws<InvalidDataException>(()=>LocalFateRules.Node(direct,definition,Node(3,0),FirstDay));
        var capped=NewRun(definition) with {ArchangelPoints=995};
        capped=LocalFateRules.Node(capped,definition,Node(0,0),FirstDay).Profile;
        capped=LocalFateRules.Node(capped,definition,Node(0,1,uint.MaxValue),FirstDay).Profile;
        Check.Equal(1000,capped.ArchangelPoints);Check.Equal(5,capped.Run!.EarnedPoints);
        return Task.CompletedTask;
    }

    private static Task RanksAndEquipment()
    {
        var definition=Definition();var profile=LocalFateProfile.Empty with {ArchangelPoints=25};
        profile=LocalFateRules.Rank(profile,definition,1,1);profile=LocalFateRules.Rank(profile,definition,1,1);
        Check.Equal(2,profile.Blessings[0]);Check.Equal(25,profile.ArchangelPoints);
        Check.Throws<InvalidDataException>(()=>LocalFateRules.Rank(profile,definition,1,1));
        profile=LocalFateRules.Rank(profile,definition,2,1);Check.Equal(1,profile.Blessings[0]);
        profile=LocalFateRules.Rank(profile,definition,1,2);Check.Equal(1,profile.Blessings[1]);
        var blessingReset=LocalFateRules.Rank(profile,definition,3,0);
        Check.True(blessingReset.Blessings.All(value=>value==0));Check.Equal(profile.ArchangelPoints,blessingReset.ArchangelPoints);
        Check.True(blessingReset.Sins.SequenceEqual(profile.Sins));Check.Equal(profile.StoryCount,blessingReset.StoryCount);
        Check.Equal(profile.StoryWeek,blessingReset.StoryWeek);Check.Equal(profile.FullClears,blessingReset.FullClears);
        Check.True(blessingReset.DailyClaims.SetEquals(profile.DailyClaims));
        Check.Throws<InvalidDataException>(()=>LocalFateRules.Rank(profile,definition,4,1));
        Check.Throws<InvalidDataException>(()=>LocalFateRules.Rank(profile,definition,2,7));
        Check.Throws<InvalidDataException>(()=>LocalFateRules.Rank(profile,definition,1,0));
        Check.Throws<InvalidDataException>(()=>LocalFateRules.Rank(profile,definition,3,1));
        profile=profile with {FullClears=1};profile=LocalFateRules.Rank(profile,definition,4,1);
        profile=LocalFateRules.Rank(profile,definition,4,2);Check.Equal(40,LocalFateRules.SinSpent(profile,definition));
        var mixedReset=LocalFateRules.Rank(profile,definition,3,0);Check.True(mixedReset.Blessings.All(value=>value==0));
        Check.True(mixedReset.Sins.SequenceEqual(profile.Sins));Check.Equal(40,LocalFateRules.SinSpent(mixedReset,definition));
        Check.Throws<InvalidDataException>(()=>LocalFateRules.Rank(profile,definition,4,3));
        profile=LocalFateRules.Rank(profile,definition,5,2);profile=LocalFateRules.Rank(profile,definition,6,0);
        Check.True(profile.Sins.All(rank=>rank==0));Check.Throws<InvalidDataException>(()=>LocalFateRules.Rank(profile,definition,6,1));
        var budget=profile with {ArchangelPoints=100};budget=LocalFateRules.Rank(budget,definition,1,1);
        budget=LocalFateRules.Rank(budget,definition,1,1);
        Check.Throws<InvalidDataException>(()=>LocalFateRules.Rank(budget,definition,1,1));
        var assets=new LocalAssetsSnapshot(Guid.NewGuid(),1,1,0,[])
            {Items=definition.Collection.Take(3).Select(item=>new LocalItemAsset(Guid.NewGuid(),item.Template,1,44,item.Slot,new(0,0),new byte[119].ToImmutableArray(),[])).ToImmutableArray()};
        profile=LocalFateRules.Equip(profile,definition,assets,101,0);
        profile=LocalFateRules.Equip(profile,definition,assets,102,1);
        profile=LocalFateRules.Equip(profile,definition,assets,103,2);
        Check.True(profile.EquippedEffects.SequenceEqual(new[]{101,102,103}));
        Check.Throws<InvalidDataException>(()=>LocalFateRules.Equip(profile,definition,assets,101,2));
        Check.Throws<InvalidDataException>(()=>LocalFateRules.Equip(profile,definition,assets,104,0));
        Check.Throws<InvalidDataException>(()=>LocalFateRules.Equip(profile,definition,assets,(int)CollectionTemplate(0).TemplateId,0));
        Check.Throws<InvalidDataException>(()=>LocalFateRules.Equip(profile,definition,assets,101,3));
        profile=LocalFateRules.Equip(profile,definition,assets,0,1);Check.Equal(0,profile.EquippedEffects[1]);
        return Task.CompletedTask;
    }

    private static Task RewardCalendar()
    {
        var definition=Definition();
        var beforeReset=new DateTimeOffset(2026,10,14,21,59,59,TimeSpan.Zero);
        var afterReset=beforeReset.AddSeconds(1);
        Check.Equal("20261014",LocalFateRules.DayKey(beforeReset));Check.Equal("20261015",LocalFateRules.DayKey(afterReset));
        Check.Equal("20261008",LocalFateRules.WeekKey(beforeReset));Check.Equal("20261015",LocalFateRules.WeekKey(afterReset));
        var active=NewRun(definition);var premature=LocalFateRules.Settle(active,definition,FirstDay);
        Check.True(!premature.Profile.Run!.Settled && premature.Rewards.IsEmpty);
        var full=Finish(active,definition,FirstDay);
        var settled=LocalFateRules.Settle(full,definition,FirstDay,body:"fixed-result");
        Check.Equal(1,settled.Profile.FullClears);Check.Equal(5,settled.Rewards.Length);Check.Equal(5,settled.Profile.DailyClaims.Count);
        var replay=LocalFateRules.Settle(settled.Profile,definition,FirstDay.AddDays(1),body:"fixed-result");
        Check.True(replay.Rewards.IsEmpty);Check.Equal(1,replay.Profile.FullClears);Check.Equal(5,replay.Profile.DailyClaims.Count);
        Check.Equal("fixed-result",replay.Profile.Run!.ResultBody);
        var another=settled.Profile with {Run=NewRun(definition).Run};another=Finish(another,definition,FirstDay);
        var sameDay=LocalFateRules.Settle(another,definition,FirstDay);Check.Equal(0,sameDay.Rewards.Length);Check.Equal(2,sameDay.Profile.FullClears);
        var nextDay=sameDay.Profile with {Run=NewRun(definition).Run};nextDay=Finish(nextDay,definition,FirstDay.AddDays(1));
        var renewed=LocalFateRules.Settle(nextDay,definition,FirstDay.AddDays(1));Check.Equal(5,renewed.Rewards.Length);Check.Equal(10,renewed.Profile.DailyClaims.Count);
        return Task.CompletedTask;
    }

    private static async Task CollectionTransaction()
    {
        int rolls=0;var definition=Definition((_,_)=>{rolls++;return 101;});
        await using var fixture=await Fixture.Create(definition);
        string selectorProfile=JsonSerializer.Serialize(fixture.Character.Gameplay),selectorAssets=JsonSerializer.Serialize(fixture.Assets);
        await fixture.Expect(Result(),LocalFateStatus.ResultQuery);
        Check.Equal(selectorProfile,JsonSerializer.Serialize(fixture.Character.Gameplay));Check.Equal(selectorAssets,JsonSerializer.Serialize(fixture.Assets));
        await fixture.Expect(new LocalFateAuthorizeCommand(),LocalFateStatus.Authorized);
        await fixture.Expect(new LocalDungeonSelectionReturnCommand(),LocalFateStatus.Returned);
        Check.Equal(LocalDungeonPhase.Idle,fixture.Run.Phase);
        Check.Equal(LocalFateState.Empty,fixture.Session.Snapshot.Get<LocalFateState>()!);
        Check.True(fixture.Session.Snapshot.Get<LocalTownRecovery>()!.Current(fixture.Account));
        Check.Equal(selectorProfile,JsonSerializer.Serialize(fixture.Character.Gameplay));Check.Equal(selectorAssets,JsonSerializer.Serialize(fixture.Assets));
        await fixture.Expect(new LocalFateAuthorizeCommand(),LocalFateStatus.Rejected);
        var restored=await fixture.Session.SubmitAsync(new LocalTownRecoveryConfirmedCommand());
        Check.True(restored.Outcome is LocalTownRecoveryOutcome {Restored:true});
        Check.True(!fixture.Session.Snapshot.Get<LocalTownRecovery>()!.Current(fixture.Account));
        await fixture.Enter();
        var baseline=fixture.Character.Gameplay.Progression;long shared=fixture.Account.AssetRevision;
        Check.Equal((ushort)0,baseline.Fatigue);Check.Equal((byte)100,fixture.Character.Level);
        var entryRun=fixture.Run.RunId;
        await fixture.Node(0,0);await fixture.Node(0,1);var boss=await fixture.Node(0,2);
        var ground=boss.Ground!;Check.Equal(1,rolls);Check.True(fixture.Assets.Items.IsEmpty);
        var repeated=await fixture.Expect(Node(0,2),LocalFateStatus.NodeReplay);Check.Equal(ground,repeated.Ground!);Check.Equal(1,rolls);
        long revision=fixture.Character.Revision;var pickup=Pickup(ground);
        await fixture.Expect(pickup,LocalFateStatus.PickedUp);
        var collected=fixture.Assets.Items.Single(row=>row.Location==44);Guid uid=collected.InstanceId;
        Check.True(uid!=Guid.Empty);Check.Equal((ushort)0,collected.Slot);Check.Equal(1U,collected.Count);
        Check.Equal(shared+1,fixture.Account.AssetRevision);Check.True(fixture.Character.Revision>revision);
        revision=fixture.Character.Revision;await fixture.Expect(pickup,LocalFateStatus.PickupReplay);
        Check.Equal(uid,fixture.Assets.Items.Single().InstanceId);Check.Equal(revision,fixture.Character.Revision);
        byte[] changed=pickup.CompleteBody.ToArray();changed[5]=1;
        await fixture.Expect(pickup with {CompleteBody=changed.ToImmutableArray()},LocalFateStatus.Rejected);
        await fixture.Expect(pickup with {CompleteBody=pickup.CompleteBody[..20]},LocalFateStatus.Rejected);
        Check.Equal(uid,fixture.Assets.Items.Single().InstanceId);Check.Equal(revision,fixture.Character.Revision);
        await fixture.Expect(new LocalFateAuthorizeCommand(),LocalFateStatus.Rejected);
        await fixture.Expect(new LocalDungeonReturnCommand(),LocalFateStatus.Returned);
        Check.True(fixture.Session.Snapshot.Get<LocalTownRecovery>()!.Current(fixture.Account));
        await fixture.Expect(new LocalFateAuthorizeCommand(),LocalFateStatus.Rejected);
        await fixture.Session.SubmitAsync(new LocalTownRecoveryConfirmedCommand());
        await fixture.Enter();await fixture.Node(0,0);await fixture.Node(0,1);var nextBoss=await fixture.Node(0,2);
        Check.True(nextBoss.Ground!.ObjectKey>ground.ObjectKey);Check.True(fixture.Run.ActorFirst>402);Check.True(fixture.Run.RunId!=entryRun);
        await fixture.Expect(Pickup(ground.ObjectKey),LocalFateStatus.Rejected);
        var nativePickup=Pickup(nextBoss.Ground);nativePickup=nativePickup with {CompleteBody=nativePickup.CompleteBody[..20]};
        shared=fixture.Account.AssetRevision;await fixture.Expect(nativePickup,LocalFateStatus.PickedUp);
        Check.Equal(uid,fixture.Assets.Items.Single().InstanceId);Check.Equal(1,fixture.Assets.Items.Length);
        Check.Equal(shared,fixture.Account.AssetRevision);Check.Equal(baseline,fixture.Character.Gameplay.Progression);
        revision=fixture.Character.Revision;string nativeAssets=JsonSerializer.Serialize(fixture.Assets);
        await fixture.Expect(nativePickup,LocalFateStatus.PickupReplay);
        await fixture.Expect(Pickup(nextBoss.Ground),LocalFateStatus.Rejected);
        Check.Equal(revision,fixture.Character.Revision);Check.Equal(nativeAssets,JsonSerializer.Serialize(fixture.Assets));
        Check.Equal(Convert.ToBase64String(nativePickup.CompleteBody.AsSpan()),fixture.Character.Gameplay.Fate.Run!.Drops.Single().PickupBody);
        await fixture.Node(1,0);
        revision=fixture.Character.Revision;string advancedProfile=JsonSerializer.Serialize(fixture.Character.Gameplay);
        var historical=await fixture.Expect(Node(0,2),LocalFateStatus.NodeReplay);
        Check.True(historical.Ground is null,"An old phase must not project its obsolete ground object");
        Check.Equal(advancedProfile,JsonSerializer.Serialize(fixture.Character.Gameplay));Check.Equal(revision,fixture.Character.Revision);
        await fixture.Expect(new LocalDungeonReturnCommand(),LocalFateStatus.Returned);
        await fixture.Session.SubmitAsync(new LocalTownRecoveryConfirmedCommand());
        Check.True(!fixture.Session.Snapshot.Get<LocalTownRecovery>()!.Current(fixture.Account));
        await using var other=await Fixture.Create(definition,fixture.Database,1);
        Check.Equal(uid,other.Assets.Items.Single().InstanceId);Check.Equal(0,other.Character.Gameplay.Fate.EquippedEffects[0]);
        await other.Expect(Equip(101,0),LocalFateStatus.Equipped);Check.Equal(101,other.Character.Gameplay.Fate.EquippedEffects[0]);
        Check.Equal(uid,other.Assets.Items.Single().InstanceId);Check.Equal(1,other.Assets.Items.Length);
        // A replaced owner cannot mint or pick up objects, even with its retained snapshot.
        await fixture.Expect(new LocalFateAuthorizeCommand(),LocalFateStatus.LeaseLost);
        await fixture.Expect(new LocalFateAuxiliaryReportCommand(449,[0xA5]),LocalFateStatus.LeaseLost);
    }

    private static async Task SettlementRollback()
    {
        await using var fixture=await Fixture.Create(Definition());await fixture.Enter();await fixture.Clear(2);
        long revision=fixture.Character.Revision;var before=JsonSerializer.Serialize(fixture.Character.Gameplay);
        await SqlAsync(fixture.Database,"""
            CREATE TRIGGER fate_mail_failure BEFORE INSERT ON local_character_receipt_appends FOR EACH ROW
            BEGIN
                IF LOCATE(_binary'fate-result:', NEW.receipts_json)>0 THEN
                    SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='synthetic fate mail failure';
                END IF;
            END
            """);
        await fixture.Expect(new LocalDungeonReturnCommand(),LocalFateStatus.PersistenceFailure);
        var durable=await fixture.Store.ReadLocalEntryAsync(fixture.Account.OwnerGuid,fixture.Account.Epoch,default);
        Check.Equal(before,JsonSerializer.Serialize(durable.Selected!.Gameplay));Check.Equal(revision,fixture.Character.Revision);
        Check.True(!fixture.Character.Gameplay.Fate.Run!.Settled);Check.True(fixture.Character.Gameplay.Mailbox.Mails.IsEmpty);
        Check.Equal(LocalDungeonPhase.Ready,fixture.Run.Phase);
        await SqlAsync(fixture.Database,"DROP TRIGGER fate_mail_failure");
        fixture.Faults.Next=Fault.KnownRollback;
        await fixture.Expect(new LocalDungeonReturnCommand(),LocalFateStatus.PersistenceFailure);
        durable=await fixture.Store.ReadLocalEntryAsync(fixture.Account.OwnerGuid,fixture.Account.Epoch,default);
        Check.Equal(before,JsonSerializer.Serialize(durable.Selected!.Gameplay));Check.Equal(revision,fixture.Character.Revision);
        await fixture.Expect(new LocalDungeonReturnCommand(),LocalFateStatus.Returned);
        Check.True(fixture.Character.Gameplay.Fate.Run!.Settled);Check.Equal(2,fixture.Character.Gameplay.Fate.DailyClaims.Count);
        Check.Equal(2,fixture.Character.Gameplay.Mailbox.Mails.Length);Check.Equal(0,fixture.Character.Gameplay.Fate.FullClears);
        Check.True(fixture.Character.Gameplay.Mailbox.Mails.SelectMany(mail=>mail.Attachments).All(row=>row.Asset.InstanceId!=Guid.Empty));
        Check.Equal(0L,fixture.Assets.Gold);Check.Equal(0U,fixture.Character.Gameplay.Progression.Experience);
    }

    private static async Task UnknownCommitRecovery()
    {
        foreach(var fault in new[]{Fault.UnknownBefore,Fault.UnknownAfter})
        {
            var definition=Definition();await using var fixture=await Fixture.Create(definition);await fixture.Enter();
            await fixture.Node(0,0);await fixture.Node(0,1);var before=fixture.Character.Gameplay.Fate;
            fixture.Faults.Next=fault;Exception? observed=null;
            try{await fixture.Session.SubmitAsync(Node(0,2));}catch(Exception error){observed=error;}
            Check.True(ReferenceEquals(fixture.Faults.Error,observed),"Uncertain COMMIT must preserve its original exception");
            await fixture.Session.Completion.WaitAsync(TimeSpan.FromSeconds(10));Check.True(!fixture.Session.Snapshot.Active);
            Check.True(ReferenceEquals(observed,fixture.Session.UncertainCommit!.Cause));
            Check.Equal(before.ArchangelPoints,fixture.Character.Gameplay.Fate.ArchangelPoints);
            Check.True(!fixture.Character.Gameplay.Fate.Run!.CompletedPhases.Contains(0));
            Check.Equal(1,fixture.Faults.Disposals);
            await using var replacement=await Fixture.Create(definition,fixture.Database);
            bool committed=fault==Fault.UnknownAfter;
            Check.Equal(committed?30:10,replacement.Character.Gameplay.Fate.ArchangelPoints);
            Check.Equal(committed?1:0,replacement.Character.Gameplay.Fate.Run!.CompletedPhases.Count);
            await replacement.Expect(new LocalFateAuthorizeCommand(),LocalFateStatus.Authorized);
            Check.True(replacement.Character.Gameplay.Fate.Run!.Settled);
            Check.Equal(committed?1:0,replacement.Character.Gameplay.Mailbox.Mails.Length);
            Check.Equal(committed?1:0,replacement.Character.Gameplay.Fate.DailyClaims.Count);
            long revision=replacement.Character.Revision;
            await replacement.Expect(new LocalFateAuthorizeCommand(),LocalFateStatus.AuthorizationReplay);
            Check.Equal(revision,replacement.Character.Revision);
            await replacement.Expect(new LocalDungeonEnterCommand(definition.DungeonId,true,0),LocalFateStatus.Entered);
            Check.True(!replacement.Character.Gameplay.Fate.Run!.Settled);
        }
    }

    private static async Task LostResultAcknowledgement()
    {
        var definition=Definition();await using var fixture=await Fixture.Create(definition);await fixture.Enter();await fixture.Clear(5);
        var result=await fixture.Expect(Result(),LocalFateStatus.Result);
        // The caller loses this already committed result before sending any acknowledgement.
        Check.True(result.Account.Selected!.Gameplay.Fate.Run!.Settled);
        var mails=fixture.Character.Gameplay.Mailbox.Mails;var uids=mails.SelectMany(mail=>mail.Attachments).Select(row=>row.Asset.InstanceId).ToArray();
        Check.Equal(5,mails.Length);Check.Equal(5,uids.Distinct().Count());Check.Equal(1,fixture.Character.Gameplay.Fate.FullClears);
        long revision=fixture.Character.Revision;await fixture.Expect(Result(),LocalFateStatus.ResultReplay);
        Check.Equal(revision,fixture.Character.Revision);Check.Equal(5,fixture.Character.Gameplay.Mailbox.Mails.Length);
        await using var replacement=await Fixture.Create(definition,fixture.Database);
        Check.True(uids.SequenceEqual(replacement.Character.Gameplay.Mailbox.Mails.SelectMany(mail=>mail.Attachments).Select(row=>row.Asset.InstanceId)));
        Check.Equal(1,replacement.Character.Gameplay.Fate.FullClears);await replacement.Enter();await replacement.Clear(5);
        await replacement.Expect(Result(),LocalFateStatus.Result);Check.Equal(5,replacement.Character.Gameplay.Mailbox.Mails.Length);
        Check.Equal(2,replacement.Character.Gameplay.Fate.FullClears);Check.Equal(5,replacement.Character.Gameplay.Fate.DailyClaims.Count);
        await replacement.Expect(new LocalDungeonReturnCommand(),LocalFateStatus.Returned);
        Check.True(uids.SequenceEqual(replacement.Character.Gameplay.Mailbox.Mails.SelectMany(mail=>mail.Attachments).Select(row=>row.Asset.InstanceId)));
    }

    private static async Task UnknownResultCommit()
    {
        foreach(var fault in new[]{Fault.UnknownBefore,Fault.UnknownAfter})
        {
            var definition=Definition();await using var fixture=await Fixture.Create(definition);await fixture.Enter();await fixture.Clear(5);
            var runId=fixture.Run.RunId;string before=JsonSerializer.Serialize(fixture.Character.Gameplay);
            fixture.Faults.Next=fault;Exception? observed=null;
            try{await fixture.Session.SubmitAsync(Result());}catch(Exception error){observed=error;}
            Check.True(ReferenceEquals(fixture.Faults.Error,observed));
            await fixture.Session.Completion.WaitAsync(TimeSpan.FromSeconds(10));Check.True(!fixture.Session.Snapshot.Active);
            Check.True(ReferenceEquals(observed,fixture.Session.UncertainCommit!.Cause));Check.Equal(1,fixture.Faults.Disposals);
            Check.Equal(before,JsonSerializer.Serialize(fixture.Character.Gameplay));
            var planned=fixture.Faults.PreparedMailUids;Check.Equal(5,planned.Length);
            Check.True(planned.All(uid=>uid!=Guid.Empty));Check.Equal(5,planned.Distinct().Count());
            await using var replacement=await Fixture.Create(definition,fixture.Database);
            bool committed=fault==Fault.UnknownAfter;
            Check.Equal(committed?5:0,replacement.Character.Gameplay.Mailbox.Mails.Length);
            Check.Equal(committed?5:0,replacement.Character.Gameplay.Fate.DailyClaims.Count);
            Check.Equal(committed?1:0,replacement.Character.Gameplay.Fate.FullClears);
            Check.Equal(runId,replacement.Character.Gameplay.Fate.Run!.RunId);
            await replacement.Expect(new LocalFateAuthorizeCommand(),LocalFateStatus.Authorized);
            Check.Equal(5,replacement.Character.Gameplay.Mailbox.Mails.Length);Check.Equal(5,replacement.Character.Gameplay.Fate.DailyClaims.Count);
            Check.Equal(1,replacement.Character.Gameplay.Fate.FullClears);Check.True(replacement.Character.Gameplay.Fate.Run!.Settled);
            var recovered=replacement.Character.Gameplay.Mailbox.Mails.SelectMany(mail=>mail.Attachments).Select(row=>row.Asset.InstanceId).ToImmutableArray();
            Check.True(recovered.All(uid=>uid!=Guid.Empty));Check.Equal(5,recovered.Distinct().Count());
            if(committed)Check.True(planned.SequenceEqual(recovered));
            else Check.True(recovered.All(uid=>!planned.Contains(uid)),"Rolled-back mail instance reservations cannot be published");
            long revision=replacement.Character.Revision;
            await replacement.Expect(new LocalFateAuthorizeCommand(),LocalFateStatus.AuthorizationReplay);Check.Equal(revision,replacement.Character.Revision);
            Check.True(recovered.SequenceEqual(replacement.Character.Gameplay.Mailbox.Mails.SelectMany(mail=>mail.Attachments).Select(row=>row.Asset.InstanceId)));
        }
    }

    private static async Task DeathAndIsolation()
    {
        await using var fixture=await Fixture.Create(Definition((_,_)=>101));await fixture.Enter();await fixture.Clear(1);
        Check.True((await fixture.Expect(Node(0,2),LocalFateStatus.NodeReplay)).Ground is {Claimed:false});
        var ordinary=fixture.Character.Gameplay.Progression;long gold=fixture.Assets.Gold,coins=fixture.Assets.Coin;
        var report=new LocalDungeonDeathCommand(fixture.Run.ActorFirst,fixture.Character.Id,new byte[74].ToImmutableArray());
        await fixture.Expect(report,LocalFateStatus.Ignored);Check.True(!fixture.Run.DungeonCleared && fixture.Run.ClearedRooms.IsEmpty);
        string auxiliaryProfile=JsonSerializer.Serialize(fixture.Character.Gameplay),auxiliaryAssets=JsonSerializer.Serialize(fixture.Assets);
        long auxiliaryRevision=fixture.Character.Revision,auxiliaryShared=fixture.Account.AssetRevision;
        foreach(ushort opcode in new ushort[]{46,69,70,71,117,449,1929,1930})
            await fixture.Expect(new LocalFateAuxiliaryReportCommand(opcode,[0xA5,0x5A,0xFF]),LocalFateStatus.Ignored);
        await fixture.Expect(new LocalFateAuxiliaryReportCommand(72,[0]),LocalFateStatus.Rejected);
        await fixture.Expect(new LocalFateAuxiliaryReportCommand(39,[0]),LocalFateStatus.Rejected);
        await fixture.Expect(new LocalFateAuxiliaryReportCommand(46,default),LocalFateStatus.Rejected);
        await fixture.Expect(new LocalFateAuxiliaryReportCommand(46,new byte[1_048_577].ToImmutableArray()),LocalFateStatus.Rejected);
        Check.Equal(auxiliaryProfile,JsonSerializer.Serialize(fixture.Character.Gameplay));Check.Equal(auxiliaryAssets,JsonSerializer.Serialize(fixture.Assets));
        Check.Equal(auxiliaryRevision,fixture.Character.Revision);Check.Equal(auxiliaryShared,fixture.Account.AssetRevision);
        await fixture.Expect(new LocalDungeonMoveCommand(1,0),LocalFateStatus.Rejected);
        await fixture.Expect(new LocalDungeonBossConfirmationCommand(fixture.Run.ActorFirst,fixture.Character.Id,[]),LocalFateStatus.Rejected);
        await fixture.Expect(new LocalDungeonPlayResultCommand(0,[]),LocalFateStatus.Rejected);
        await fixture.Expect(new LocalDungeonCardScrollCommand(),LocalFateStatus.Rejected);
        await fixture.Expect(new LocalDungeonCardLayoutCommand(),LocalFateStatus.Rejected);
        await fixture.Expect(new LocalDungeonFreeCardCommand(),LocalFateStatus.Rejected);
        await fixture.Expect(new LocalDungeonPaidCardCommand(0,[]),LocalFateStatus.Rejected);
        await fixture.Expect(new LocalDungeonSettlementExitCommand(0,0,[]),LocalFateStatus.Rejected);
        await fixture.Expect(new LocalCoinRevivalCommand(fixture.Character.Id),LocalFateStatus.Rejected);
        await fixture.Expect(Death(fixture.Character.Id) with {X=101},LocalFateStatus.Rejected);
        await fixture.Expect(Death(fixture.Character.Id),LocalFateStatus.Dead);Check.Equal(0U,fixture.Character.Gameplay.Progression.Hp);
        long revision=fixture.Character.Revision;await fixture.Expect(Death(fixture.Character.Id),LocalFateStatus.DeathReplay);Check.Equal(revision,fixture.Character.Revision);
        Check.True((await fixture.Expect(Node(0,2),LocalFateStatus.NodeReplay)).Ground is null);
        Check.Equal(revision,fixture.Character.Revision);
        await fixture.Expect(Node(1,0),LocalFateStatus.Rejected);
        await fixture.Expect(new LocalDeathExpiryCommand(fixture.Run.RunId,fixture.Run.DeathCycle),LocalFateStatus.Ignored);
        Check.Equal(LocalDungeonPhase.Ready,fixture.Run.Phase);Check.True(!fixture.Character.Gameplay.Fate.Run!.Settled);
        await fixture.Expect(Result(),LocalFateStatus.Result);Check.Equal(1,fixture.Character.Gameplay.Mailbox.Mails.Length);
        revision=fixture.Character.Revision;
        Check.True((await fixture.Expect(Node(0,2),LocalFateStatus.NodeReplay)).Ground is null);
        Check.Equal(revision,fixture.Character.Revision);
        await fixture.Expect(new LocalDungeonReturnCommand(),LocalFateStatus.Returned);
        Check.Equal(gold,fixture.Assets.Gold);Check.Equal(coins,fixture.Assets.Coin);
        Check.Equal(ordinary,fixture.Character.Gameplay.Progression);Check.Equal(0,fixture.Character.Gameplay.Fate.FullClears);
        await fixture.Expect(Node(0,2),LocalFateStatus.Rejected);
        await fixture.Session.SubmitAsync(new LocalTownRecoveryConfirmedCommand());
        Check.True(!fixture.Session.Snapshot.Get<LocalTownRecovery>()!.Current(fixture.Account));
        string gameplay=JsonSerializer.Serialize(fixture.Character.Gameplay),assets=JsonSerializer.Serialize(fixture.Assets);
        await fixture.Expect(Result(),LocalFateStatus.ResultQuery);
        Check.Equal(gameplay,JsonSerializer.Serialize(fixture.Character.Gameplay));Check.Equal(assets,JsonSerializer.Serialize(fixture.Assets));
        // With the activity binding cleared, the actual ordinary revival
        // executor handles this command and rejects its missing dungeon.
        var ordinaryDeath=await fixture.Session.SubmitAsync(new LocalPlayerDeathCommand(100,200,fixture.Character.Id));
        Check.True(ordinaryDeath.Outcome is LocalRevivalOutcome {Result:LocalRevivalStatus.Rejected,Apply:false});
        await fixture.Expect(new LocalFateAuxiliaryReportCommand(46,[0xA5]),LocalFateStatus.Rejected);
        await fixture.Expect(new LocalFateAuxiliaryReportCommand(449,[0xA5]),LocalFateStatus.Rejected);
        Check.Equal(gameplay,JsonSerializer.Serialize(fixture.Character.Gameplay));Check.Equal(assets,JsonSerializer.Serialize(fixture.Assets));
    }

    private static async Task DeadReconnect()
    {
        var definition=Definition();await using var fixture=await Fixture.Create(definition);await fixture.Enter();await fixture.Clear(1);
        await fixture.Expect(Death(fixture.Character.Id),LocalFateStatus.Dead);
        var abandoned=fixture.Run.RunId;
        await using var replacement=await Fixture.Create(definition,fixture.Database);
        Check.Equal(0U,replacement.Character.Gameplay.Progression.Hp);
        await replacement.Expect(new LocalFateAuthorizeCommand(),LocalFateStatus.Authorized);
        Check.True(replacement.Character.Gameplay.Fate.Run!.Settled);Check.Equal(abandoned,replacement.Character.Gameplay.Fate.Run.RunId);
        Check.Equal(1,replacement.Character.Gameplay.Mailbox.Mails.Length);Check.Equal(1,replacement.Character.Gameplay.Fate.DailyClaims.Count);
        Check.Equal(100U,replacement.Character.Gameplay.Progression.Hp);Check.Equal(80U,replacement.Character.Gameplay.Progression.Mp);
        await replacement.Expect(new LocalDungeonEnterCommand(definition.DungeonId,true,0),LocalFateStatus.Entered);
        Check.True(replacement.Run.RunId!=abandoned);
        await fixture.Expect(Result(),LocalFateStatus.LeaseLost);
    }

    private static async Task CampMutations()
    {
        int effect=101;var definition=Definition((_,_)=>effect++);
        await using var fixture=await Fixture.Create(definition);await fixture.Enter();
        for(int phase=0;phase<5;phase++)
        {
            await fixture.Node(phase,0);await fixture.Node(phase,1);var boss=await fixture.Node(phase,2);
            await fixture.Expect(Pickup(boss.Ground!),LocalFateStatus.PickedUp);
        }
        await fixture.Expect(Result(),LocalFateStatus.Result);await fixture.Expect(new LocalDungeonReturnCommand(),LocalFateStatus.Returned);
        await fixture.Session.SubmitAsync(new LocalTownRecoveryConfirmedCommand());
        var collected=fixture.Assets.Items.Where(row=>row.Location==44).OrderBy(row=>row.Slot).ToArray();
        Check.Equal(5,collected.Length);Check.Equal(5,collected.Select(row=>row.InstanceId).Distinct().Count());
        for(int slot=0;slot<3;slot++)await fixture.Expect(Equip(101+slot,slot),LocalFateStatus.Equipped);
        Check.True(fixture.Character.Gameplay.Fate.EquippedEffects.SequenceEqual(new[]{101,102,103}));
        long revision=fixture.Character.Revision;await fixture.Expect(Equip(103,2),LocalFateStatus.EquipReplay);Check.Equal(revision,fixture.Character.Revision);
        await fixture.Expect(Equip(101,1),LocalFateStatus.Rejected);await fixture.Expect(Equip(124,0),LocalFateStatus.Rejected);
        var rank=Rank(1,1,"camp-rank-accepted-1");await fixture.Expect(rank,LocalFateStatus.Rank);
        revision=fixture.Character.Revision;await fixture.Expect(rank,LocalFateStatus.RankReplay);
        Check.Equal(revision,fixture.Character.Revision);Check.Equal(1,fixture.Character.Gameplay.Fate.Blessings[0]);
        await fixture.Expect(Rank(4,1,"camp-sin-accepted-1"),LocalFateStatus.Rank);
        Check.Equal(20,LocalFateRules.SinSpent(fixture.Character.Gameplay.Fate,definition));
        var wallet=(fixture.Assets.Gold,fixture.Assets.Cera,fixture.Assets.Coin,fixture.Account.AssetRevision);
        LocalFateRankCommand NativeRank(int action,int id)
        {var value=Rank(action,id,$"camp-native12:{action}:{id}");return value with {CompleteBody=value.CompleteBody[..12]};}
        foreach(var (action,id,expected) in new[]{(1,1,2),(2,1,1),(4,2,1),(5,2,0)})
        {
            var native=NativeRank(action,id);await fixture.Expect(native,LocalFateStatus.Rank);
            var ranks=action<4?fixture.Character.Gameplay.Fate.Blessings:fixture.Character.Gameplay.Fate.Sins;
            Check.Equal(expected,ranks[id-1]);
            if(action==1)
            {revision=fixture.Character.Revision;await fixture.Expect(native,LocalFateStatus.RankReplay);Check.Equal(revision,fixture.Character.Revision);}
        }
        var resetBless=Rank(3,0,"camp-native8-blessing-reset");resetBless=resetBless with {CompleteBody=resetBless.CompleteBody[..8]};
        var beforeReset=fixture.Character.Gameplay.Fate;
        await fixture.Expect(resetBless,LocalFateStatus.Rank);Check.True(fixture.Character.Gameplay.Fate.Blessings.All(value=>value==0));
        Check.True(fixture.Character.Gameplay.Fate.Sins.SequenceEqual(beforeReset.Sins));Check.Equal(beforeReset.ArchangelPoints,fixture.Character.Gameplay.Fate.ArchangelPoints);
        revision=fixture.Character.Revision;await fixture.Expect(resetBless,LocalFateStatus.RankReplay);Check.Equal(revision,fixture.Character.Revision);
        var reset=Rank(6,0,"camp-native8-reset");reset=reset with {CompleteBody=reset.CompleteBody[..8]};
        await fixture.Expect(reset,LocalFateStatus.Rank);Check.True(fixture.Character.Gameplay.Fate.Sins.All(value=>value==0));
        string gameplay=JsonSerializer.Serialize(fixture.Character.Gameplay),assets=JsonSerializer.Serialize(fixture.Assets);
        var operand=NativeRank(1,1);var wrongEvent=operand.CompleteBody.ToArray();wrongEvent[0]=0;
        var legacy=Rank(1,1,"camp-legacy16-tail");var wrongTail=legacy.CompleteBody.ToArray();wrongTail[15]=1;
        foreach(var bad in new[]{operand with {Action=2},operand with {Rank=2},
            operand with {CompleteBody=wrongEvent.ToImmutableArray()},operand with {CompleteBody=operand.CompleteBody[..8]},
            operand with {CompleteBody=[..operand.CompleteBody,0]},operand with {CompleteBody=default},
            reset with {Rank=1},reset with {CompleteBody=[..reset.CompleteBody,0,0,0,0]},
            legacy with {CompleteBody=wrongTail.ToImmutableArray()}})
            await fixture.Expect(bad,LocalFateStatus.Rejected);
        Check.Equal(gameplay,JsonSerializer.Serialize(fixture.Character.Gameplay));Check.Equal(assets,JsonSerializer.Serialize(fixture.Assets));
        Check.Equal(wallet,(fixture.Assets.Gold,fixture.Assets.Cera,fixture.Assets.Coin,fixture.Account.AssetRevision));
        Check.True(collected.Zip(fixture.Assets.Items.Where(row=>row.Location==44).OrderBy(row=>row.Slot)).All(pair=>LocalItemRules.Same(pair.First,pair.Second)));
    }

    private static async Task BlessingResetPersistence()
    {
        var definition=Definition();
        var reset=new LocalFateRankCommand(3,0,"native-blessing-reset",Convert.FromHexString("4B10000003000000").ToImmutableArray());
        async Task Seed(Fixture fixture)
        {
            await fixture.Enter();await fixture.Clear(1);
            await fixture.Expect(new LocalDungeonReturnCommand(),LocalFateStatus.Returned);
            await fixture.Session.SubmitAsync(new LocalTownRecoveryConfirmedCommand());
            await fixture.Expect(Rank(1,1,"reset-seed-1"),LocalFateStatus.Rank);
            await fixture.Expect(Rank(1,2,"reset-seed-2"),LocalFateStatus.Rank);
        }
        await using(var fixture=await Fixture.Create(definition))
        {
            await Seed(fixture);string before=JsonSerializer.Serialize(fixture.Character.Gameplay);
            long revision=fixture.Character.Revision;var assets=fixture.Assets;
            await SqlAsync(fixture.Database,"""
                CREATE TRIGGER fate_reset_failure BEFORE UPDATE ON local_entry_characters FOR EACH ROW
                SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='synthetic blessing reset rollback'
                """);
            await fixture.Expect(reset,LocalFateStatus.PersistenceFailure);
            await SqlAsync(fixture.Database,"DROP TRIGGER fate_reset_failure");
            fixture.Faults.Next=Fault.KnownRollback;
            await fixture.Expect(reset,LocalFateStatus.PersistenceFailure);
            var durable=await fixture.Store.ReadLocalEntryAsync(fixture.Account.OwnerGuid,fixture.Account.Epoch,default);
            Check.Equal(before,JsonSerializer.Serialize(durable.Selected!.Gameplay));
            Check.Equal(before,JsonSerializer.Serialize(fixture.Character.Gameplay));Check.Equal(revision,fixture.Character.Revision);
            Check.True(LocalItemRules.SameAssets(assets,fixture.Assets));
            await fixture.Expect(reset,LocalFateStatus.Rank);
            Check.Equal(revision+1,fixture.Character.Revision);Check.True(fixture.Character.Gameplay.Fate.Blessings.All(value=>value==0));
            string accepted=JsonSerializer.Serialize(fixture.Character.Gameplay);
            await fixture.Expect(reset,LocalFateStatus.RankReplay);Check.Equal(revision+1,fixture.Character.Revision);
            await using var replacement=await Fixture.Create(definition,fixture.Database);
            Check.Equal(accepted,JsonSerializer.Serialize(replacement.Character.Gameplay));
            await fixture.Expect(reset,LocalFateStatus.LeaseLost);
            await replacement.Expect(reset,LocalFateStatus.Rank);Check.Equal(revision+1,replacement.Character.Revision);
            Check.Equal(accepted,JsonSerializer.Serialize(replacement.Character.Gameplay));
        }
        foreach(var fault in new[]{Fault.UnknownBefore,Fault.UnknownAfter})
        {
            await using var fixture=await Fixture.Create(definition);await Seed(fixture);
            var before=fixture.Character.Gameplay;long revision=fixture.Character.Revision;
            fixture.Faults.Next=fault;Exception? observed=null;
            try{await fixture.Session.SubmitAsync(reset);}catch(Exception error){observed=error;}
            Check.True(ReferenceEquals(fixture.Faults.Error,observed));
            await fixture.Session.Completion.WaitAsync(TimeSpan.FromSeconds(10));Check.True(!fixture.Session.Snapshot.Active);
            Check.True(ReferenceEquals(observed,fixture.Session.UncertainCommit!.Cause));
            Check.Equal(JsonSerializer.Serialize(before),JsonSerializer.Serialize(fixture.Character.Gameplay));
            Check.Equal(revision,fixture.Character.Revision);Check.Equal(1,fixture.Faults.Disposals);
            await using var replacement=await Fixture.Create(definition,fixture.Database);
            bool committed=fault==Fault.UnknownAfter;
            var expected=committed?before with {Fate=before.Fate with {Blessings=[0,0,0,0,0,0,0]}}:before;
            Check.Equal(JsonSerializer.Serialize(expected),JsonSerializer.Serialize(replacement.Character.Gameplay));
            Check.Equal(revision+(committed?1:0),replacement.Character.Revision);
            await replacement.Expect(reset,LocalFateStatus.Rank);
            Check.Equal(revision+1,replacement.Character.Revision);
            Check.Equal(JsonSerializer.Serialize(before with {Fate=before.Fate with {Blessings=[0,0,0,0,0,0,0]}}),JsonSerializer.Serialize(replacement.Character.Gameplay));
        }
    }

    private static async Task SqlAsync(TestDatabase database,string sql,CancellationToken token=default)
    {
        await using var db=await database.Factory.OpenAsync(token);
        using var command=db.CreateCommand();command.CommandText=sql;await command.ExecuteNonQueryAsync(token);
    }
    private static Task CollectionSourceGuard()
    {
        var definition=Definition();var profile=NewRun(definition);
        foreach(int node in new[]{0,1,2})profile=LocalFateRules.Node(profile,definition,Node(0,node),FirstDay).Profile;
        var ground=new LocalFateGroundDrop(1,1,0,101,definition.Collection[0].Template,100,200)
            {RuleHash=definition.ResourceHash,NodeKey="0:2"};
        profile=profile with {Run=profile.Run! with {Drops=[ground]}};
        var character=new LocalCharacter(1,0,"Synthetic",0,100,1,0,new(ImmutableDictionary<string,long>.Empty),135,0,454,207,5,0,Hash)
            {Gameplay=LocalGameplayProfile.Empty with {Fate=profile,Initialized=true}};
        var account=new LocalAccountSnapshot("local",Guid.NewGuid(),1,LocalEntryPhase.TownReady,[character],character);
        var before=new LocalAssetsSnapshot(account.OwnerGuid,account.Epoch,character.Id,character.Revision,[]);
        var pickup=Pickup(ground);string body=Convert.ToBase64String(pickup.CompleteBody.AsSpan());
        var next=LocalFateRules.Collect(account,before,definition,ground,body);
        var claimed=ground with {Claimed=true,PickupBody=body};
        var accepted=character with {Gameplay=character.Gameplay with {Fate=profile with {Run=profile.Run! with {Drops=[claimed]}}}};
        LocalAssetsRules.ValidateGameplayPlan(account,before,accepted,next);Check.Equal(1,next.Items.Length);
        string nativeBody=Convert.ToBase64String(pickup.CompleteBody.AsSpan()[..20]);
        var nativeNext=LocalFateRules.Collect(account,before,definition,ground,nativeBody);
        var nativeClaimed=ground with {Claimed=true,PickupBody=nativeBody};
        var nativeAccepted=character with {Gameplay=character.Gameplay with {Fate=profile with {Run=profile.Run! with {Drops=[nativeClaimed]}}}};
        LocalAssetsRules.ValidateGameplayPlan(account,before,nativeAccepted,nativeNext);Check.Equal(1,nativeNext.Items.Length);
        Check.Throws<InvalidDataException>(()=>LocalAssetsRules.ValidateGameplayPlan(account,before,nativeAccepted,next));
        Check.Throws<InvalidDataException>(()=>LocalAssetsRules.ValidateGameplayPlan(account,before,accepted,nativeNext));
        foreach(var forged in new[]
        {
            next with {Receipts=before.Receipts},
            next with {Items=[next.Items.Single() with {InstanceId=Guid.NewGuid()}]},
            next with {Items=[next.Items.Single() with {Template=definition.Collection[1].Template}]},
            next with {Items=[next.Items.Single() with {Slot=1}]}
        })Check.Throws<InvalidDataException>(()=>LocalAssetsRules.ValidateGameplayPlan(account,before,accepted,forged));
        Check.Throws<InvalidDataException>(()=>LocalAssetsRules.ValidateGameplayPlan(account,before,character,next));
        var rewritten=accepted with {Gameplay=accepted.Gameplay with {Fate=profile with {Run=profile.Run! with {Drops=[claimed with {X=101}]}}}};
        Check.Throws<InvalidDataException>(()=>LocalAssetsRules.ValidateGameplayPlan(account,before,rewritten,next));
        var noRun=accepted with {Gameplay=accepted.Gameplay with {Fate=profile with {Run=null}}};
        Check.Throws<InvalidDataException>(()=>LocalAssetsRules.ValidateGameplayPlan(account,before,noRun,next));
        return Task.CompletedTask;
    }
    private static async Task ShopNoAssetMint()
    {
        var definition=Definition();await using var fixture=await Fixture.Create(definition);await fixture.Enter();
        int product=checked((int)definition.Collection[0].Template.TemplateId);
        var command=Shop(product);
        Check.Equal("Current activity node is not a shop",(await fixture.Expect(command,LocalFateStatus.Rejected)).Reason!);
        await fixture.Node(0,0);await fixture.Node(0,1);await fixture.Node(0,3);
        string before=JsonSerializer.Serialize(fixture.Character.Gameplay),assets=JsonSerializer.Serialize(fixture.Assets);
        long revision=fixture.Character.Revision,shared=fixture.Account.AssetRevision;
        await fixture.Expect(command,LocalFateStatus.Shop);await fixture.Expect(command,LocalFateStatus.Shop);
        var native=command with {CompleteBody=command.CompleteBody[..24]};
        await fixture.Expect(native,LocalFateStatus.Shop);await fixture.Expect(native,LocalFateStatus.Shop);
        foreach(var purchase in new[]{Shop(91,1,100),Shop(400310637,2,300)})
        {
            var observed=purchase with {CompleteBody=purchase.CompleteBody[..24]};
            await fixture.Expect(observed,LocalFateStatus.Shop);
            await fixture.Expect(observed,LocalFateStatus.Shop);
            await fixture.Expect(purchase,LocalFateStatus.Shop);
        }
        foreach(var invalid in new[]{Shop(91,1,99),Shop(400310637,2,100)})
            Check.Equal("Activity shop price differs from the frozen offer",(await fixture.Expect(invalid,LocalFateStatus.Rejected)).Reason!);
        foreach(var invalid in new[]{Shop(91,2,300),Shop(400310637,1,100),Shop(113,1,100)})
            Check.Equal("Activity shop product is not offered for this kind and character job",(await fixture.Expect(invalid,LocalFateStatus.Rejected)).Reason!);
        Check.Equal("Unsupported activity shop product kind",(await fixture.Expect(Shop(91,3,100),LocalFateStatus.Rejected)).Reason!);
        var wrongTail=command.CompleteBody.ToArray();wrongTail[31]=1;
        foreach(var bad in new[]{native with {ProductId=product+1},native with {Price=11},native with {Remaining=89},
            native with {CompleteBody=[..native.CompleteBody,0]},native with {CompleteBody=default},
            command with {CompleteBody=wrongTail.ToImmutableArray()}})
            await fixture.Expect(bad,LocalFateStatus.Rejected);
        Check.Equal(before,JsonSerializer.Serialize(fixture.Character.Gameplay));Check.Equal(assets,JsonSerializer.Serialize(fixture.Assets));
        Check.Equal(revision,fixture.Character.Revision);
        Check.Equal(shared,fixture.Account.AssetRevision);Check.True(fixture.Assets.Items.IsEmpty && fixture.Assets.Receipts.Keys.All(key=>!key.StartsWith("fate-shop:",StringComparison.Ordinal)));
        Check.Equal(0L,fixture.Assets.Gold);Check.Equal(0L,fixture.Assets.Cera);
        await fixture.Expect(Shop(101),LocalFateStatus.Rejected);
        await fixture.Expect(Shop(product,1),LocalFateStatus.Rejected);
    }
    internal static LocalFateShopCommand Shop(int product,int kind=0,int price=10)
    {
        var body=new byte[32];BinaryPrimitives.WriteInt32LittleEndian(body,4171);BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(4),8);
        BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(8),kind);BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(12),product);
        BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(16),price);BinaryPrimitives.WriteInt32LittleEndian(body.AsSpan(20),90);
        return new(kind,product,price,90,body.ToImmutableArray());
    }
    private static async Task EmptyConsumptionIsolation()
    {
        var definition=Definition();Guid existingUid;
        await using var database=await TestDatabase.CreateAsync();
        await using(var seed=await Fixture.Create(definition,database))
        {
            var next=LocalAssetMutations.PlanChange(seed.Account,seed.Assets,[],[new(definition.Rewards[0].Template,7,new(0,0))],new(Gold:123,Coin:11));
            using var write=await seed.Store.PrepareGameplayChangeAsync(seed.Account,seed.Assets,seed.Character,next,default);
            write.Commit();existingUid=write.ProposedAssets.Items.Single().InstanceId;
        }
        await using var fixture=await Fixture.Create(definition,database);
        LocalFateEmptyConsumptionCommand Read(string hex)=>new(Convert.FromHexString(hex).ToImmutableArray());
        var empty=Read("00000000010000000000000000000000");
        var native=Read("040000001000200001");
        await fixture.Expect(empty,LocalFateStatus.Rejected);
        await fixture.Expect(native,LocalFateStatus.Rejected);
        await fixture.Expect(new LocalFateAuthorizeCommand(),LocalFateStatus.Authorized);
        await fixture.Expect(new LocalDungeonEnterCommand(fixture.Definition.DungeonId,true,0),LocalFateStatus.Entered);
        await fixture.Expect(empty,LocalFateStatus.Rejected);
        await fixture.Expect(native,LocalFateStatus.Rejected);
        await fixture.Expect(new LocalDungeonLoadedCommand(),LocalFateStatus.Loaded);
        string gameplay=JsonSerializer.Serialize(fixture.Character.Gameplay),assets=JsonSerializer.Serialize(fixture.Assets);
        long revision=fixture.Character.Revision,shared=fixture.Account.AssetRevision;
        foreach(string hex in new[]{"00000000010000000000000000000000","00000000000000000000000000000000","04000000200010000000000000000000",
            "040000001000200000","040000001000200001"})
            await fixture.Expect(Read(hex),LocalFateStatus.Consumed);
        foreach(string hex in new[]{"02000000100100000000000000000000","00000000020000000000000000000000","04000000100010000000000000000000",
            "040000001001200000","040000001000200100","040000002000100000","0400000010001A0000","040000001000200002",
            "0000000001","02000000100001"})
            await fixture.Expect(Read(hex),LocalFateStatus.Rejected);
        await fixture.Expect(new LocalFateEmptyConsumptionCommand(new byte[15].ToImmutableArray()),LocalFateStatus.Rejected);
        await fixture.Expect(new LocalFateEmptyConsumptionCommand(default),LocalFateStatus.Rejected);
        Check.Equal(gameplay,JsonSerializer.Serialize(fixture.Character.Gameplay));Check.Equal(assets,JsonSerializer.Serialize(fixture.Assets));
        Check.Equal(revision,fixture.Character.Revision);Check.Equal(shared,fixture.Account.AssetRevision);
        await fixture.Expect(Death(fixture.Character.Id),LocalFateStatus.Dead);
        await fixture.Expect(empty,LocalFateStatus.Rejected);
        await fixture.Expect(native,LocalFateStatus.Rejected);
        await fixture.Expect(Result(),LocalFateStatus.Result);await fixture.Expect(empty,LocalFateStatus.Rejected);
        await fixture.Expect(native,LocalFateStatus.Rejected);
        var existing=fixture.Assets.Items.Single();Check.Equal(existingUid,existing.InstanceId);Check.Equal(7U,existing.Count);
        Check.Equal(123L,fixture.Assets.Gold);Check.Equal(11L,fixture.Assets.Coin);Check.Equal(0L,fixture.Assets.Cera);
    }
    private sealed class Catalog(LocalFateDefinition definition) : ILocalFateCatalog
    {public LocalFateDefinition? Definition=>definition;}
    private static async Task FactionIsolation()
    {
        await using var fixture=await Fixture.Create(Definition());
        LocalFateFactionCommand Choice(int faction)
        {var bytes=Convert.FromHexString("4B1000000900000000000000");BinaryPrimitives.WriteInt32LittleEndian(bytes.AsSpan(8),faction);return new(faction,bytes.ToImmutableArray());}
        await fixture.Expect(Choice(0),LocalFateStatus.Rejected);
        await fixture.Expect(new LocalFateAuthorizeCommand(),LocalFateStatus.Authorized);
        await fixture.Expect(new LocalDungeonEnterCommand(fixture.Definition.DungeonId,true,0),LocalFateStatus.Entered);
        await fixture.Expect(Choice(0),LocalFateStatus.Rejected);
        await fixture.Expect(new LocalDungeonLoadedCommand(),LocalFateStatus.Loaded);
        string gameplay=JsonSerializer.Serialize(fixture.Character.Gameplay),assets=JsonSerializer.Serialize(fixture.Assets);
        long revision=fixture.Character.Revision,shared=fixture.Account.AssetRevision;
        foreach(int choice in new[]{0,0,1,1})await fixture.Expect(Choice(choice),LocalFateStatus.Faction);
        foreach(int choice in new[]{-1,2,int.MaxValue})await fixture.Expect(Choice(choice),LocalFateStatus.Rejected);
        var valid=Choice(0);
        await fixture.Expect(valid with {Faction=1},LocalFateStatus.Rejected);
        foreach(int offset in new[]{0,4})
        {var body=valid.CompleteBody.ToArray();body[offset]=0;await fixture.Expect(valid with {CompleteBody=body.ToImmutableArray()},LocalFateStatus.Rejected);}
        await fixture.Expect(valid with {CompleteBody=[..valid.CompleteBody,0,0,0,0]},LocalFateStatus.Rejected);
        await fixture.Expect(valid with {CompleteBody=default},LocalFateStatus.Rejected);
        await fixture.Expect(valid with {CompleteBody=valid.CompleteBody[..11]},LocalFateStatus.Rejected);
        Check.Equal(gameplay,JsonSerializer.Serialize(fixture.Character.Gameplay));Check.Equal(assets,JsonSerializer.Serialize(fixture.Assets));
        Check.Equal(revision,fixture.Character.Revision);Check.Equal(shared,fixture.Account.AssetRevision);
        // Activity death and return retain their existing outcome contracts.
        await fixture.Expect(new LocalFateDeathCommand(0,0,0,new byte[6].ToImmutableArray()),LocalFateStatus.Dead);
        await fixture.Expect(Choice(0),LocalFateStatus.Rejected);
        await fixture.Expect(new LocalDungeonReturnCommand(),LocalFateStatus.Returned);
        await fixture.Expect(Choice(1),LocalFateStatus.Rejected);
    }
    private static async Task AbilityReportIsolation()
    {
        var definition=Definition();await using var fixture=await Fixture.Create(definition);
        LocalFateAbilityReportCommand Report(uint kind,uint id)
        {
            var body=new byte[12];BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(4),kind);
            BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(8),id);return new(kind,id,body.ToImmutableArray());
        }
        var command=Report(2,0x31415926);
        await fixture.Expect(command,LocalFateStatus.Rejected);
        await fixture.Expect(new LocalFateAuthorizeCommand(),LocalFateStatus.Authorized);
        await fixture.Expect(new LocalDungeonEnterCommand(definition.DungeonId,true,0),LocalFateStatus.Entered);
        await fixture.Expect(command,LocalFateStatus.Rejected);
        await fixture.Expect(new LocalDungeonLoadedCommand(),LocalFateStatus.Loaded);
        string account=JsonSerializer.Serialize(fixture.Account),assets=JsonSerializer.Serialize(fixture.Assets);
        var run=fixture.Run;var fate=fixture.Session.Snapshot.Get<LocalFateState>();
        foreach(var report in new[]{Report(0,0),Report(1,0x31415926),command,Report(2,uint.MaxValue),command})
            await fixture.Expect(report,LocalFateStatus.AbilityReported);
        var nonzeroHeader=command.CompleteBody.ToArray();nonzeroHeader[0]=1;
        foreach(var bad in new[]{Report(3,0),command with {Kind=1},command with {ReportedId=0},
            command with {CompleteBody=nonzeroHeader.ToImmutableArray()},command with {CompleteBody=default},
            command with {CompleteBody=command.CompleteBody[..11]},command with {CompleteBody=[..command.CompleteBody,0]}})
            await fixture.Expect(bad,LocalFateStatus.Rejected);
        // A zero-change report still commits through the real prepared owner proof.
        int disposals=fixture.Faults.Disposals;fixture.Faults.Next=Fault.KnownRollback;
        var failed=await fixture.Expect(command,LocalFateStatus.PersistenceFailure);Check.True(!failed.Apply);
        Check.Equal(disposals+1,fixture.Faults.Disposals);
        await fixture.Expect(command,LocalFateStatus.AbilityReported);
        Check.Equal(account,JsonSerializer.Serialize(fixture.Account));Check.Equal(assets,JsonSerializer.Serialize(fixture.Assets));
        Check.Equal(run,fixture.Run);Check.Equal(fate!,fixture.Session.Snapshot.Get<LocalFateState>()!);
        var durable=await fixture.Store.ReadLocalEntryAsync(fixture.Account.OwnerGuid,fixture.Account.Epoch,default);
        var saved=durable.Selected!;
        Check.Equal(JsonSerializer.Serialize(fixture.Character.Gameplay),JsonSerializer.Serialize(saved.Gameplay));
        Check.Equal(fixture.Character.Revision,saved.Revision);
        Check.Equal(assets,JsonSerializer.Serialize(await fixture.Store.ReadAssetsAsync(fixture.Account,default)));
        await using var replacement=await Fixture.Create(definition,fixture.Database);
        string replacementAccount=JsonSerializer.Serialize(replacement.Account),replacementAssets=JsonSerializer.Serialize(replacement.Assets);
        await fixture.Expect(command,LocalFateStatus.LeaseLost);
        Check.Equal(account,JsonSerializer.Serialize(fixture.Account));Check.Equal(assets,JsonSerializer.Serialize(fixture.Assets));
        Check.Equal(replacementAccount,JsonSerializer.Serialize(replacement.Account));Check.Equal(replacementAssets,JsonSerializer.Serialize(replacement.Assets));
        await replacement.Enter();await replacement.Expect(Death(replacement.Character.Id),LocalFateStatus.Dead);
        string dead=JsonSerializer.Serialize(replacement.Character.Gameplay),deadAssets=JsonSerializer.Serialize(replacement.Assets);
        await replacement.Expect(command,LocalFateStatus.Rejected);Check.Equal(dead,JsonSerializer.Serialize(replacement.Character.Gameplay));
        Check.Equal(deadAssets,JsonSerializer.Serialize(replacement.Assets));
        await replacement.Expect(new LocalDungeonReturnCommand(),LocalFateStatus.Returned);
        string returned=JsonSerializer.Serialize(replacement.Character.Gameplay),returnedAssets=JsonSerializer.Serialize(replacement.Assets);
        await replacement.Expect(command,LocalFateStatus.Rejected);Check.Equal(returned,JsonSerializer.Serialize(replacement.Character.Gameplay));
        Check.Equal(returnedAssets,JsonSerializer.Serialize(replacement.Assets));
    }
    private static async Task NativeNodeBodies()
    {
        await using var fixture=await Fixture.Create(Definition());await fixture.Enter();
        LocalFateNodeCommand Native(int node)
        {
            var body=new byte[19];for(int offset=0;offset<13;offset++)body[offset]=(byte)(0x80+offset);
            body[13]=0;body[14]=(byte)node;BinaryPrimitives.WriteUInt32LittleEndian(body.AsSpan(15),0x89ABCDEF);
            return new(0,node,0x89ABCDEF,body.ToImmutableArray());
        }
        var entry=Native(0);
        foreach(var bad in new[]{entry with {Phase=1},entry with {Node=1},entry with {ReportedShopPoints=0},
            entry with {CompleteBody=entry.CompleteBody[..18]},entry with {CompleteBody=[..entry.CompleteBody,0]},
            entry with {CompleteBody=[..entry.CompleteBody,0,0,0,0,0,0]},
            entry with {CompleteBody=[..entry.CompleteBody,0,0,0,0,1]}})
            await fixture.Expect(bad,LocalFateStatus.Rejected);
        await fixture.Expect(entry,LocalFateStatus.Node);
        var command=Native(1);await fixture.Expect(command,LocalFateStatus.Node);
        Check.Equal(10,fixture.Character.Gameplay.Fate.ArchangelPoints);
        Check.Equal(Convert.ToBase64String(command.CompleteBody.AsSpan()),fixture.Character.Gameplay.Fate.Run!.CompletedNodes["0:1"]);
        string account=JsonSerializer.Serialize(fixture.Account),assets=JsonSerializer.Serialize(fixture.Assets);
        await fixture.Expect(command,LocalFateStatus.NodeReplay);await fixture.Expect(entry,LocalFateStatus.NodeReplay);
        var opaque=command.CompleteBody.ToArray();opaque[12]^=1;
        var points=command.CompleteBody.ToArray();BinaryPrimitives.WriteUInt32LittleEndian(points.AsSpan(15),1);
        foreach(var bad in new[]{command with {CompleteBody=opaque.ToImmutableArray()},
            command with {ReportedShopPoints=1,CompleteBody=points.ToImmutableArray()},
            command with {CompleteBody=[..command.CompleteBody,0,0,0,0,0]}})
            await fixture.Expect(bad,LocalFateStatus.Rejected);
        Check.Equal(account,JsonSerializer.Serialize(fixture.Account));Check.Equal(assets,JsonSerializer.Serialize(fixture.Assets));
        await fixture.Expect(Native(2),LocalFateStatus.Node);Check.Equal(30,fixture.Character.Gameplay.Fate.ArchangelPoints);
        var completed=fixture.Character.Gameplay.Fate.Run!;Check.Equal(30,completed.EarnedPoints);Check.Equal(1,completed.PendingRewards.Length);
        var durable=await fixture.Store.ReadLocalEntryAsync(fixture.Account.OwnerGuid,fixture.Account.Epoch,default);
        var saved=durable.Selected!.Gameplay.Fate.Run!;
        Check.Equal(Convert.ToBase64String(entry.CompleteBody.AsSpan()),saved.CompletedNodes["0:0"]);
        Check.Equal(Convert.ToBase64String(command.CompleteBody.AsSpan()),saved.CompletedNodes["0:1"]);
    }
    private static async Task NativeResultBodies()
    {
        var definition=Definition();await using var fixture=await Fixture.Create(definition);
        var body=new byte[8];BinaryPrimitives.WriteUInt32LittleEndian(body,0x12345678);
        var command=new LocalFateResultCommand(body.ToImmutableArray());
        string account=JsonSerializer.Serialize(fixture.Account),assets=JsonSerializer.Serialize(fixture.Assets);
        var nonzeroTail=body.ToArray();nonzeroTail[4]=1;
        foreach(var bad in new[]{command with {CompleteBody=body[..7].ToImmutableArray()},
            command with {CompleteBody=[..body,0]},command with {CompleteBody=nonzeroTail.ToImmutableArray()},
            command with {CompleteBody=default}})
            await fixture.Expect(bad,LocalFateStatus.Rejected);
        await fixture.Expect(command,LocalFateStatus.ResultQuery);
        Check.Equal(account,JsonSerializer.Serialize(fixture.Account));Check.Equal(assets,JsonSerializer.Serialize(fixture.Assets));
        await fixture.Enter();account=JsonSerializer.Serialize(fixture.Account);assets=JsonSerializer.Serialize(fixture.Assets);
        await fixture.Expect(command,LocalFateStatus.Result);
        Check.True(!fixture.Character.Gameplay.Fate.Run!.Settled);
        Check.False(fixture.Session.Snapshot.Get<LocalFateState>()!.ResultSent);
        Check.True(fixture.Character.Gameplay.Mailbox.Mails.IsEmpty && fixture.Character.Gameplay.Fate.DailyClaims.IsEmpty);
        Check.Equal(account,JsonSerializer.Serialize(fixture.Account));Check.Equal(assets,JsonSerializer.Serialize(fixture.Assets));
        await fixture.Clear(1);await fixture.Expect(Death(fixture.Character.Id),LocalFateStatus.Dead);
        account=JsonSerializer.Serialize(fixture.Account);assets=JsonSerializer.Serialize(fixture.Assets);
        string gameplay=JsonSerializer.Serialize(fixture.Character.Gameplay);var run=fixture.Run;
        fixture.Faults.Next=Fault.KnownRollback;
        await fixture.Expect(command,LocalFateStatus.PersistenceFailure);
        Check.Equal(account,JsonSerializer.Serialize(fixture.Account));Check.Equal(assets,JsonSerializer.Serialize(fixture.Assets));Check.Equal(run,fixture.Run);
        var durable=await fixture.Store.ReadLocalEntryAsync(fixture.Account.OwnerGuid,fixture.Account.Epoch,default);
        Check.Equal(gameplay,JsonSerializer.Serialize(durable.Selected!.Gameplay));
        Check.Equal(assets,JsonSerializer.Serialize(await fixture.Store.ReadAssetsAsync(fixture.Account,default)));
        await fixture.Expect(command,LocalFateStatus.Result);
        var profile=fixture.Character.Gameplay.Fate;var settled=profile.Run!;
        Check.True(settled.Dead && settled.Settled);Check.Equal(30,profile.ArchangelPoints);Check.Equal(30,settled.EarnedPoints);
        Check.Equal(0,profile.FullClears);Check.True(profile.DailyClaims.SetEquals(new[]{LocalFateRules.DayKey(FirstDay)+":0"}));
        Check.Equal(1,settled.DeliveredRewards.Length);Check.Equal(Convert.ToBase64String(body),settled.ResultBody);
        var mail=fixture.Character.Gameplay.Mailbox.Mails.Single();Guid uid=mail.Attachments.Single().Asset.InstanceId;
        Check.True(uid!=Guid.Empty);Check.Equal(definition.Rewards[0].Template.TemplateId,mail.Attachments.Single().Asset.Template.TemplateId);
        Check.Equal(definition.Rewards[0].Count,mail.Attachments.Single().Asset.Count);
        account=JsonSerializer.Serialize(fixture.Account);assets=JsonSerializer.Serialize(fixture.Assets);
        await fixture.Expect(command,LocalFateStatus.ResultReplay);
        var changed=body.ToArray();changed[0]^=1;
        foreach(var bad in new[]{command with {CompleteBody=changed.ToImmutableArray()},
            command with {CompleteBody=[..body,0,0,0,0,0,0,0,0]}})
            await fixture.Expect(bad,LocalFateStatus.Rejected);
        Check.Equal(account,JsonSerializer.Serialize(fixture.Account));Check.Equal(assets,JsonSerializer.Serialize(fixture.Assets));
        // Reopening after a committed result cannot regenerate its attachment UID.
        // The existing lost-ACK and unknown-COMMIT cases retain their sixteen-byte coverage.
        await using var replacement=await Fixture.Create(definition,fixture.Database);
        Check.Equal(uid,replacement.Character.Gameplay.Mailbox.Mails.Single().Attachments.Single().Asset.InstanceId);
        Check.Equal(settled.ResultBody,replacement.Character.Gameplay.Fate.Run!.ResultBody);
        Check.True(profile.DailyClaims.SetEquals(replacement.Character.Gameplay.Fate.DailyClaims));
        account=JsonSerializer.Serialize(replacement.Account);assets=JsonSerializer.Serialize(replacement.Assets);
        await replacement.Expect(command,LocalFateStatus.ResultQuery);await fixture.Expect(command,LocalFateStatus.LeaseLost);
        Check.Equal(account,JsonSerializer.Serialize(replacement.Account));Check.Equal(assets,JsonSerializer.Serialize(replacement.Assets));
    }
    private static async Task NativeResultExit()
    {
        var definition=Definition();await using var fixture=await Fixture.Create(definition);
        var command=new LocalFateResultExitCommand(1,2,[1,2,1]);
        var preview=new LocalFateResultExitCommand(2,2,[2,2,1]);
        await fixture.Expect(command,LocalFateStatus.Rejected);
        await fixture.Expect(new LocalFateAuthorizeCommand(),LocalFateStatus.Authorized);
        await fixture.Expect(new LocalDungeonEnterCommand(definition.DungeonId,true,0),LocalFateStatus.Entered);
        await fixture.Expect(command,LocalFateStatus.Rejected);
        await fixture.Expect(new LocalDungeonLoadedCommand(),LocalFateStatus.Loaded);
        await fixture.Expect(command,LocalFateStatus.Rejected);await fixture.Expect(preview,LocalFateStatus.Rejected);
        await fixture.Clear(1);await fixture.Expect(Death(fixture.Character.Id),LocalFateStatus.Dead);
        await fixture.Expect(command,LocalFateStatus.Rejected);
        await fixture.Expect(Result(),LocalFateStatus.Result);
        string account=JsonSerializer.Serialize(fixture.Account),assets=JsonSerializer.Serialize(fixture.Assets);
        var dungeon=fixture.Run;var fate=fixture.Session.Snapshot.Get<LocalFateState>()!;
        var executor=new LocalFateExecutor(fixture.Faults,new Catalog(definition),new FoundationExecutor(),()=>FirstDay,_=>0);
        async Task RejectSnapshot(SessionSnapshot snapshot)
        {
            var effect=await executor.ExecuteAsync(command,new(fixture.Account.OwnerGuid,snapshot),default);
            Check.True(effect.Prepared is null);Check.True(effect.Outcome is LocalFateOutcome {Result:LocalFateStatus.Rejected,Apply:false});
        }
        // Isolate the projection/loading gates while the durable run is already settled.
        await RejectSnapshot(fixture.Session.Snapshot with {Modules=fixture.Session.Snapshot.Modules!
            .SetItem(typeof(LocalFateState),fate with {ResultSent=false})});
        await RejectSnapshot(fixture.Session.Snapshot with {Modules=fixture.Session.Snapshot.Modules!
            .SetItem(typeof(LocalDungeonState),dungeon with {Phase=LocalDungeonPhase.Loading})});
        foreach(var bad in new[]{command with {Option=1,CompleteBody=[1,1,1]},command with {Action=3,CompleteBody=[3,2,1]},command with {Action=2},
            command with {CompleteBody=[1,1,1]},command with {CompleteBody=[1,2,0]},
            command with {CompleteBody=[1,2,1,0]},command with {CompleteBody=default}})
            await fixture.Expect(bad,LocalFateStatus.Rejected);
        await fixture.Expect(preview,LocalFateStatus.ResultExitPreview);await fixture.Expect(preview,LocalFateStatus.ResultExitPreview);
        Check.Equal(account,JsonSerializer.Serialize(fixture.Account));Check.Equal(assets,JsonSerializer.Serialize(fixture.Assets));
        Check.Equal(dungeon,fixture.Run);Check.Equal(fate,fixture.Session.Snapshot.Get<LocalFateState>()!);
        fixture.Faults.Next=Fault.KnownRollback;
        await fixture.Expect(command,LocalFateStatus.PersistenceFailure);
        Check.Equal(account,JsonSerializer.Serialize(fixture.Account));Check.Equal(assets,JsonSerializer.Serialize(fixture.Assets));
        Check.Equal(dungeon,fixture.Run);Check.Equal(fate,fixture.Session.Snapshot.Get<LocalFateState>()!);
        var durable=await fixture.Store.ReadLocalEntryAsync(fixture.Account.OwnerGuid,fixture.Account.Epoch,default);
        Check.Equal(JsonSerializer.Serialize(fixture.Character.Gameplay),JsonSerializer.Serialize(durable.Selected!.Gameplay));
        var beforeAssets=fixture.Assets;string beforeFate=JsonSerializer.Serialize(fixture.Character.Gameplay.Fate);
        var uid=fixture.Character.Gameplay.Mailbox.Mails.Single().Attachments.Single().Asset.InstanceId;
        var returned=await fixture.Expect(command,LocalFateStatus.Returned);
        Check.True(returned.RemoveInstanceBuff);Check.Equal(LocalDungeonState.Empty,fixture.Run);
        Check.Equal((uint)fixture.Character.Stats.Get("hp_max"),fixture.Character.Gameplay.Progression.Hp);
        Check.Equal((uint)fixture.Character.Stats.Get("mp_max"),fixture.Character.Gameplay.Progression.Mp);
        Check.Equal(beforeFate,JsonSerializer.Serialize(fixture.Character.Gameplay.Fate));Check.True(LocalItemRules.SameAssets(beforeAssets,fixture.Assets));
        Check.Equal(uid,fixture.Character.Gameplay.Mailbox.Mails.Single().Attachments.Single().Asset.InstanceId);
        var memo=fixture.Session.Snapshot.Get<LocalFateState>()!;var recovery=fixture.Session.Snapshot.Get<LocalTownRecovery>()!;
        Check.True(!memo.Authorized && memo.HasResultExit(fixture.Account) && recovery.Current(fixture.Account));
        Check.Equal(Convert.ToBase64String(command.CompleteBody.AsSpan()),memo.ResultExitBody!);
        Check.Equal(fixture.Character.Revision,memo.ResultExitRevision);
        Check.True(!memo.HasResultExit(fixture.Account with {OwnerGuid=Guid.NewGuid()}));
        Check.True(!memo.HasResultExit(fixture.Account with {Epoch=fixture.Account.Epoch+1}));
        Check.True(!memo.HasResultExit(fixture.Account with {Selected=fixture.Character with {Id=checked((ushort)(fixture.Character.Id+1))}}));
        account=JsonSerializer.Serialize(fixture.Account);assets=JsonSerializer.Serialize(fixture.Assets);
        var replay=await fixture.Expect(command,LocalFateStatus.ReturnReplay);Check.True(!replay.RemoveInstanceBuff);
        await fixture.Expect(preview,LocalFateStatus.Rejected);
        await fixture.Expect(new LocalFateAuthorizeCommand(),LocalFateStatus.Rejected);
        await fixture.Expect(Rank(1,1,"exit-recovery-blocked-rank"),LocalFateStatus.Rejected);
        Check.Equal(account,JsonSerializer.Serialize(fixture.Account));Check.Equal(assets,JsonSerializer.Serialize(fixture.Assets));
        Check.Equal(memo,fixture.Session.Snapshot.Get<LocalFateState>()!);Check.Equal(recovery,fixture.Session.Snapshot.Get<LocalTownRecovery>()!);
        await fixture.Session.SubmitAsync(new LocalTownRecoveryConfirmedCommand());
        Check.True(!fixture.Session.Snapshot.Get<LocalTownRecovery>()!.Current(fixture.Account));
        await fixture.Expect(command,LocalFateStatus.ReturnReplay);Check.Equal(fixture.Character.Revision,memo.ResultExitRevision);
        // A subsequent real saved town revision leaves the old exit memo stale.
        var moved=fixture.Character with {X=checked((ushort)(fixture.Character.X+1)),Revision=checked(fixture.Character.Revision+1)};
        LocalAccountSnapshot later;
        using(var write=await fixture.Store.PrepareSaveAsync(fixture.Account,fixture.Account with
            {Selected=moved,Characters=fixture.Account.Characters.Select(row=>row.Id==moved.Id?moved:row).ToImmutableArray()},false,default))
        {write.Commit();later=write.Proposed;}
        var laterAssets=await fixture.Store.ReadAssetsAsync(later,default);Check.True(memo.HasResultExit(later));
        var stale=fixture.Session.Snapshot with {Modules=fixture.Session.Snapshot.Modules!
            .SetItem(typeof(LocalAccountSnapshot),later).SetItem(typeof(LocalAssetsSnapshot),laterAssets)};
        await RejectSnapshot(stale);
        durable=await fixture.Store.ReadLocalEntryAsync(later.OwnerGuid,later.Epoch,default);var saved=durable.Selected!;
        Check.Equal(moved.Revision,saved.Revision);Check.Equal(uid,saved.Gameplay.Mailbox.Mails.Single().Attachments.Single().Asset.InstanceId);
        await using var replacement=await Fixture.Create(definition,fixture.Database);
        await fixture.Expect(command,LocalFateStatus.LeaseLost);
        await replacement.Expect(command,LocalFateStatus.Rejected);
        Check.Equal(uid,replacement.Character.Gameplay.Mailbox.Mails.Single().Attachments.Single().Asset.InstanceId);
    }
    private static async Task SettledDeathReconnect()
    {
        var definition=Definition();await using var original=await Fixture.Create(definition);
        await original.Enter();await original.Clear(1);
        await original.Expect(Death(original.Character.Id),LocalFateStatus.Dead);
        await original.Expect(Result(),LocalFateStatus.Result);
        await using var recovered=await Fixture.Create(definition,original.Database);
        Check.Equal(0U,recovered.Character.Gameplay.Progression.Hp);
        string before=JsonSerializer.Serialize(recovered.Account),fate=JsonSerializer.Serialize(recovered.Character.Gameplay.Fate);
        var assets=recovered.Assets;var mail=recovered.Character.Gameplay.Mailbox.Mails.Single();
        long revision=recovered.Character.Revision;
        recovered.Faults.Next=Fault.KnownRollback;
        await recovered.Expect(new LocalFateAuthorizeCommand(),LocalFateStatus.PersistenceFailure);
        Check.Equal(before,JsonSerializer.Serialize(recovered.Account));Check.True(LocalItemRules.SameAssets(assets,recovered.Assets));
        var durable=await recovered.Store.ReadLocalEntryAsync(recovered.Account.OwnerGuid,recovered.Account.Epoch,default);
        Check.Equal(0U,durable.Selected!.Gameplay.Progression.Hp);
        await recovered.Expect(new LocalFateAuthorizeCommand(),LocalFateStatus.Authorized);
        Check.Equal(revision+1,recovered.Character.Revision);
        Check.Equal(100U,recovered.Character.Gameplay.Progression.Hp);Check.Equal(80U,recovered.Character.Gameplay.Progression.Mp);
        Check.Equal(fate,JsonSerializer.Serialize(recovered.Character.Gameplay.Fate));Check.True(LocalItemRules.SameAssets(assets,recovered.Assets));
        Check.Equal(JsonSerializer.Serialize(mail),JsonSerializer.Serialize(recovered.Character.Gameplay.Mailbox.Mails.Single()));
        long restoredRevision=recovered.Character.Revision;
        await recovered.Expect(new LocalFateAuthorizeCommand(),LocalFateStatus.AuthorizationReplay);
        Check.Equal(restoredRevision,recovered.Character.Revision);
        await original.Expect(new LocalFateAuthorizeCommand(),LocalFateStatus.LeaseLost);
        await recovered.Expect(new LocalDungeonEnterCommand(definition.DungeonId,true,0),LocalFateStatus.Entered);
        await recovered.Expect(new LocalDungeonLoadedCommand(),LocalFateStatus.Loaded);
        Check.Equal(JsonSerializer.Serialize(mail),JsonSerializer.Serialize(recovered.Character.Gameplay.Mailbox.Mails.Single()));
        // A dead character without a validated settled activity death receives no implicit revival.
        await using var ordinary=await Fixture.Create(definition);
        var dead=ordinary.Character with {Gameplay=ordinary.Character.Gameplay with
            {Progression=ordinary.Character.Gameplay.Progression with {Hp=0}}};
        using(var write=await ordinary.Store.PrepareGameplayChangeAsync(ordinary.Account,ordinary.Assets,dead,ordinary.Assets,default))write.Commit();
        await using var unrelated=await Fixture.Create(definition,ordinary.Database);
        string unrelatedBefore=JsonSerializer.Serialize(unrelated.Account);
        await unrelated.Expect(new LocalFateAuthorizeCommand(),LocalFateStatus.Rejected);
        Check.Equal(unrelatedBefore,JsonSerializer.Serialize(unrelated.Account));
    }
    private sealed record BootCommand(int CharacterIndex) : SessionCommand;
    private sealed record BootOutcome(ImmutableArray<IModuleState> StateChanges) : IModuleOutcome
    {public string Status=>"FateTestBoot";}
    private sealed class BootExecutor(MySqlStateStore store,TestDatabase database,ICommandExecutor? introductions=null) : ICommandExecutor
    {
        public async ValueTask<CommandEffect> ExecuteAsync(SessionCommand command,CommandContext context,CancellationToken token)
        {
            if(command is not BootCommand boot)return await (introductions??new FoundationExecutor()).ExecuteAsync(command,context,token);
            // Test-only initial data preparation precedes the gameplay owner exercise.
            LocalAccountSnapshot account;
            using(var login=await store.PrepareLoginAsync(context.SessionId,token)){login.Commit();account=login.Proposed;}
            using(var list=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.CharacterList},false,token)){list.Commit();account=list.Proposed;}
            if(account.Characters.IsEmpty)
            {
                var stats=new LocalEntryTests.SyntheticTemplates().Get(0)!.Stats;
                var template=new LocalCharacterTemplate(0,stats,Hash)
                    {Gameplay=new([],new(0,13,0,0,0,156,20261013,100,80),LocalQuestState.Empty,true)};
                foreach(string name in new[]{"FateOne","FateTwo"})
                    using(var create=await store.PrepareCreateAsync(account,name,template,1,token)){create.Commit();account=create.Proposed;}
                await SqlAsync(database,introductions is null
                    ?"UPDATE local_entry_characters SET level=100,town=135,area=0,x=454,y=207,direction=5,state=0,coin=0"
                    :"UPDATE local_entry_characters SET level=110,town=38,area=1,x=561,y=234,direction=5,state=0,coin=0",token);
                account=await store.ReadLocalEntryAsync(context.SessionId,account.Epoch,token);
            }
            var selected=account.Characters[boot.CharacterIndex];
            using(var select=await store.PrepareSaveAsync(account,account with {Phase=LocalEntryPhase.TownReady,Selected=selected},false,token)){select.Commit();account=select.Proposed;}
            var assets=await store.ReadAssetsAsync(account,token);
            return new("FateTestBoot",new BootOutcome([account,assets,LocalDungeonState.Empty,LocalFateState.Empty,LocalTownRecovery.Empty]));
        }
    }
    private enum Fault { None,KnownRollback,UnknownBefore,UnknownAfter }
    private sealed class FaultStore(ILocalAssetsStore actual) : ILocalAssetsStore
    {
        public Fault Next;public int Disposals;
        public ImmutableArray<Guid> PreparedMailUids {get;private set;}=[];
        public IOException Error {get;}=new("Synthetic uncertain activity MySQL COMMIT");
        public Task<LocalAssetsSnapshot> ReadAssetsAsync(LocalAccountSnapshot expected,CancellationToken token)=>actual.ReadAssetsAsync(expected,token);
        public ValueTask<IPreparedLocalAssetsWrite> PrepareAssetsAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalAssetsSnapshot next,CancellationToken token)
            =>actual.PrepareAssetsAsync(expected,before,next,token);
        public async ValueTask<IPreparedLocalAssetsWrite> PrepareGameplayChangeAsync(LocalAccountSnapshot expected,LocalAssetsSnapshot before,LocalCharacter character,LocalAssetsSnapshot next,CancellationToken token)
        {
            var write=await actual.PrepareGameplayChangeAsync(expected,before,character,next,token);var fault=Next;Next=Fault.None;
            PreparedMailUids=write.ProposedAccount.Selected!.Gameplay.Mailbox.Mails.SelectMany(mail=>mail.Attachments).Select(row=>row.Asset.InstanceId).ToImmutableArray();
            return fault==Fault.None?write:new FaultWrite(this,write,fault);
        }
        private sealed class FaultWrite(FaultStore owner,IPreparedLocalAssetsWrite actual,Fault fault) : IPreparedLocalAssetsWrite
        {
            private int _disposed;
            public LocalAccountSnapshot ProposedAccount=>actual.ProposedAccount;public LocalAssetsSnapshot ProposedAssets=>actual.ProposedAssets;
            public void Commit()
            {
                if(fault==Fault.KnownRollback)throw new LocalEntryPersistenceException("Commit",new IOException("Known synthetic rollback"));
                if(fault==Fault.UnknownBefore)throw owner.Error;
                actual.Commit();if(fault==Fault.UnknownAfter)throw owner.Error;
            }
            public void Dispose(){if(Interlocked.Exchange(ref _disposed,1)==0){owner.Disposals++;actual.Dispose();}}
        }
    }
    private sealed class TestDatabase(MySqlTestDatabase schema,MySqlWriteLease lease) : IAsyncDisposable
    {
        public MySqlConnectionFactory Factory=>schema.Factory;
        public MySqlStateStore OpenStore()=>new(lease);

        public static async Task<TestDatabase> CreateAsync()
        {
            var schema=await MySqlTestDatabase.CreateAsync();
            try{return new(schema,await MySqlLocalEntryTests.Activate(schema));}
            catch{await schema.DisposeAsync();throw;}
        }

        public async ValueTask DisposeAsync()
        {
            try{await lease.DisposeAsync();}
            finally{await schema.DisposeAsync();}
        }
    }
    private sealed class Fixture : IAsyncDisposable
    {
        public required MySqlStateStore Store;public required TestDatabase Database;public required GameSession Session;
        public required FaultStore Faults;public required LocalFateDefinition Definition;
        public required bool OwnsDatabase;
        public LocalAccountSnapshot Account=>Session.Snapshot.Get<LocalAccountSnapshot>()!;
        public LocalCharacter Character=>Account.Selected!;
        public LocalAssetsSnapshot Assets=>Session.Snapshot.Get<LocalAssetsSnapshot>()!;
        public LocalDungeonState Run=>Session.Snapshot.Get<LocalDungeonState>()??LocalDungeonState.Empty;
        public static async Task<Fixture> Create(LocalFateDefinition definition,TestDatabase? database=null,int characterIndex=0,
            ILocalQuestCatalog? introductions=null)
        {
            bool ownsDatabase=database is null;
            database??=await TestDatabase.CreateAsync();
            var store=database.OpenStore();var faults=new FaultStore(store);
            var questOwner=introductions is null?null:Client110IntroductionOwner(store,definition,introductions);
            ICommandExecutor inner=new LocalRevivalExecutor(store,new BootExecutor(store,database,questOwner));
            var session=new GameSession(8,new LocalFateExecutor(faults,new Catalog(definition),inner,()=>FirstDay,_=>0));
            var fixture=new Fixture{Store=store,Database=database,OwnsDatabase=ownsDatabase,Session=session,Faults=faults,Definition=definition};
            try{await session.SubmitAsync(new BootCommand(characterIndex));return fixture;}catch{await fixture.DisposeAsync();throw;}
        }
        public async Task<LocalFateOutcome> Expect(SessionCommand command,LocalFateStatus status)
        {
            var result=await Session.SubmitAsync(command);Check.True(result.Outcome is LocalFateOutcome,$"Expected Fate outcome for {command.GetType().Name}");
            var outcome=(LocalFateOutcome)result.Outcome!;Check.Equal(status,outcome.Result);return outcome;
        }
        public async Task Enter()
        {
            await Expect(new LocalFateAuthorizeCommand(),LocalFateStatus.Authorized);
            await Expect(new LocalDungeonSelectCommand(0),LocalFateStatus.SelectorReplay);
            await Expect(new LocalDungeonSelectCommand(Definition.DungeonId),LocalFateStatus.SelectorReplay);
            await Expect(new LocalDungeonEnterCommand(Definition.DungeonId,true,0),LocalFateStatus.Entered);
            var runId=Run.RunId;
            await Expect(new LocalDungeonEnterCommand(Definition.DungeonId,true,0),LocalFateStatus.EntryReplay);
            Check.Equal(runId,Run.RunId);
            await Expect(new LocalDungeonLoadedCommand(),LocalFateStatus.Loaded);
            await Expect(new LocalDungeonLoadedCommand(),LocalFateStatus.LoadReplay);
        }
        public Task<LocalFateOutcome> Node(int phase,int node)=>Expect(FateRulesTests.Node(phase,node),LocalFateStatus.Node);
        public async Task Clear(int phases)
        {for(int phase=0;phase<phases;phase++)foreach(int node in new[]{0,1,2})await Node(phase,node);}
        public async ValueTask DisposeAsync()
        {
            try{await Session.DisposeAsync();}
            finally{if(OwnsDatabase)await Database.DisposeAsync();}
        }
    }
}
