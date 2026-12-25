using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static class BattlePassMissionStorageTests
{
    private sealed class Items:ILocalItemTemplates {public LocalItemTemplate? Get(uint id)=>null;}
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("MySQL Battle Pass mission frozen refresh rollback no-op claim and reconnect",Transaction);
        yield return("MySQL Battle Pass repair mission shares original debit durability receipt rollback and reconnect",RepairProgress);
        yield return("MySQL Battle Pass native shop visit fixed mission increment atomic rollback no-op and reconnect",ShopVisit);
        yield return("MySQL Battle Pass enchant mission shares bead transaction including same-card reapplication",EnchantProgress);
        yield return("MySQL equipment craft owner validates Battle Pass progress with costs rollback replay and reconnect",CraftOwnerProgress);
    }
    private static async Task SetPhase(QuestCinematicTests.Fixture f,LocalEntryPhase phase)
    {
        using var write=await f.EntryStore.PrepareSaveAsync(f.Account,f.Account with {Phase=phase},false,default);
        write.Commit();f.Account=write.Proposed;f.Assets=await f.AssetsStore.ReadAssetsAsync(f.Account,default);
    }
    private static async Task<LocalBattlePassOutcome> Execute(QuestCinematicTests.Fixture f,LocalBattlePassDefinition definition,
        SessionCommand command,DateTimeOffset now)
    {
        var executor=new LocalBattlePassExecutor(f.AssetsStore,definition,new Items(),new FoundationExecutor(),()=>now);
        var effect=await executor.ExecuteAsync(command,f.Context(),default);using var prepared=effect.Prepared;
        var outcome=(LocalBattlePassOutcome)(prepared?.Commit()??prepared?.Success??effect).Outcome!;
        if(!outcome.StateChanges.IsEmpty){f.Account=outcome.Account;f.Assets=outcome.Assets!;}
        return outcome;
    }
    private static async Task Transaction()
    {
        await using var f=await QuestCinematicTests.Fixture.CreateMySql();
        var now=new DateTimeOffset(2026,10,19,6,0,0,TimeSpan.FromHours(8));
        var definition=BattlePassMissionTests.Definition();
        definition=definition with {Missions=definition.Missions.SetItem(23,new(23,1,4500,30,"login",-1))};
        await SetPhase(f,LocalEntryPhase.Selected);
        string before=await f.ReadFactsAsync();var empty=f.Account.Premium.BattlePass;
        await FailMissionWrite(f,"fail_mission_refresh","INSERT","refresh rollback");
        Check.Equal("PersistenceFailure",(await Execute(f,definition,new LocalBattlePassMissionRefreshCommand(true),now)).Status);
        Check.Equal(before,await f.ReadFactsAsync());Check.Equal(empty,(await f.EntryStore.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default)).Premium.BattlePass);
        await f.ExecuteMySqlAsync("DROP TRIGGER fail_mission_refresh");
        var frozen=LocalBattlePassMissionRules.PlanRefresh(f.Account,f.Assets,definition,now,true,new Random(7));
        using(var write=await f.AssetsStore.PrepareBattlePassMissionAsync(f.Account,f.Assets,frozen,default))
        {
            Check.Equal(frozen.Assets.Premium.BattlePass,write.ProposedAssets.Premium.BattlePass);
            write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;
        }
        var saved=f.Account.Premium.BattlePass;Check.Equal(1,saved.MissionState.Weekly.Single(r=>r.Id==23).Progress);
        var revision=f.Assets.Revision;Check.Equal("MissionsCurrent",(await Execute(f,definition,new LocalBattlePassMissionRefreshCommand(true),now)).Status);
        Check.Equal(revision,f.Assets.Revision);Check.Equal(saved,f.Account.Premium.BattlePass);
        await SetPhase(f,LocalEntryPhase.TownReady);
        // 110CN can finish projecting login after the town is ready. The same day must be a read-only replay.
        before=await f.ReadFactsAsync();revision=f.Assets.Revision;
        var sameDay=await Execute(f,definition,new LocalBattlePassMissionRefreshCommand(true),now);
        Check.Equal("MissionsCurrent",sameDay.Status);Check.True(sameDay.StateChanges.IsEmpty);
        Check.Equal(revision,f.Assets.Revision);Check.Equal(saved,f.Account.Premium.BattlePass);
        var ready=f.Account;
        try
        {
            f.Account=ready with {Phase=LocalEntryPhase.CharacterList,Selected=null};
            Check.Equal("Rejected",(await Execute(f,definition,new LocalBattlePassMissionRefreshCommand(true),now)).Status);
        }
        finally{f.Account=ready;}
        Check.Equal(before,await f.ReadFactsAsync());
        var plan=LocalBattlePassMissionRules.PlanClaim(f.Account,f.Assets,definition,LocalBattlePassMissionGroup.Weekly,23,now);
        var forged=plan with {Assets=plan.Assets with {Cera=plan.Assets.Cera+1}};
        try{using var ignored=await f.AssetsStore.PrepareBattlePassMissionAsync(f.Account,f.Assets,forged,default);throw new InvalidOperationException("Forged wallet accepted");}
        catch(InvalidDataException){ }
        await FailMissionWrite(f,"fail_mission_claim","UPDATE","claim rollback");
        before=await f.ReadFactsAsync();
        Check.Equal("PersistenceFailure",(await Execute(f,definition,new LocalBattlePassMissionClaimCommand(LocalBattlePassMissionGroup.Weekly,23),now)).Status);
        Check.Equal(before,await f.ReadFactsAsync());Check.Equal(saved,(await f.EntryStore.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default)).Premium.BattlePass);
        await f.ExecuteMySqlAsync("DROP TRIGGER fail_mission_claim");
        var claimed=await Execute(f,definition,new LocalBattlePassMissionClaimCommand(LocalBattlePassMissionGroup.Weekly,23),now);
        Check.Equal("MissionClaimed",claimed.Status);Check.Equal(5,f.Account.Premium.BattlePass.Level);Check.Equal(500,f.Account.Premium.BattlePass.Experience);
        Check.Equal(1,f.Account.Premium.BattlePass.MissionState.WeeklyClaims);
        var accepted=f.Account.Premium.BattlePass;var staleAccount=f.Account;var staleAssets=f.Assets;
        var stalePlan=LocalBattlePassMissionRules.PlanRefresh(staleAccount,staleAssets,definition,now.AddDays(1));
        await f.Reconnect(Guid.NewGuid());Check.Equal(accepted,f.Account.Premium.BattlePass);
        Check.Equal("Rejected",(await Execute(f,definition,new LocalBattlePassMissionClaimCommand(LocalBattlePassMissionGroup.Weekly,23),now)).Status);
        try{using var ignored=await f.AssetsStore.PrepareBattlePassMissionAsync(staleAccount,staleAssets,stalePlan,default);throw new InvalidOperationException("Old owner accepted");}
        catch(LocalEntryLeaseException){ }
        var refreshed=await Execute(f,definition,new LocalBattlePassMissionRefreshCommand(),now.AddDays(1));
        Check.Equal("MissionsRefreshed",refreshed.Status);Check.True(accepted.MissionState.Season.SequenceEqual(f.Account.Premium.BattlePass.MissionState.Season));
        Check.Equal(accepted.MissionState.WeeklyClaims,f.Account.Premium.BattlePass.MissionState.WeeklyClaims);
    }
    private static async Task EnchantProgress()
    {
        await using var f=await QuestCinematicTests.Fixture.CreateMySql();
        var now=new DateTimeOffset(2026,10,19,6,0,0,TimeSpan.FromHours(8));
        var definition=BattlePassMissionTests.Definition();
        definition=definition with {Missions=definition.Missions.SetItem(1,new(1,3,200,27,"enchant",-1))};
        var catalog=new EquipmentCraftTests.Catalog();var templates=new EquipmentCraftTests.Templates();
        await SeedAssets(f,10000,
            new(templates.Get(EquipmentCraftTests.Weapon)!,1,new(123456,45)),
            new(templates.Get(EquipmentCraftTests.Armor)!,1,new(987654,50)),
            new(templates.Get(EquipmentCraftTests.Material)!,20,new(0,0)),
            new(templates.Get(EquipmentCraftTests.Bead)!,3,new(0,0)));
        ((MySqlStateStore)f.AssetsStore).BindBattlePassDefinition(definition,()=>now);
        Check.Equal("MissionsRefreshed",(await Execute(f,definition,new LocalBattlePassMissionRefreshCommand(),now)).Status);
        LocalItemAsset Item(uint id)=>LocalItemRules.All(f.Assets).Single(i=>i.Template.TemplateId==id);
        LocalAssetsSnapshot Plan()
        {
            var weapon=Item(EquipmentCraftTests.Weapon);var bead=Item(EquipmentCraftTests.Bead);
            var command=new LocalEquipmentCraftCommand(1,LocalEquipmentCraftMethod.Enchant,weapon.Location,weapon.Slot,
                weapon.Template.TemplateId,MaterialSlot:-1,Npc:1,SourceSlot:bead.Slot);
            return LocalEquipmentCraftRules.Plan(f.Account,f.Assets,command,catalog,templates,0).Assets;
        }
        async Task Commit(LocalAssetsSnapshot next)
        {
            using var write=await f.AssetsStore.PrepareEquipmentCraftAsync(f.Account,f.Assets,next,catalog,templates,default);
            write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;
        }
        var before=f.Assets;var account=f.Account;var first=Plan();
        string durable=await f.ReadFactsAsync();
        await FailMissionWrite(f,"fail_enchant_mission","UPDATE","enchant progress rollback");
        await Check.ThrowsAsync<LocalEntryPersistenceException>(()=>Commit(first));
        Check.Equal(durable,await f.ReadFactsAsync());
        Check.True(LocalItemRules.SameAssets(before,await f.AssetsStore.ReadAssetsAsync(f.Account,default)));
        Check.Equal(account.Premium.BattlePass,(await f.EntryStore.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default)).Premium.BattlePass);
        await f.ExecuteMySqlAsync("DROP TRIGGER fail_enchant_mission");
        await Commit(first);
        Check.Equal(1,f.Account.Premium.BattlePass.MissionState.Daily.Single(r=>r.Id==1).Progress);
        Check.Equal(2U,Item(EquipmentCraftTests.Bead).Count);
        Check.Equal(EquipmentCraftTests.Card,Item(EquipmentCraftTests.Weapon).Attributes.Enchantment);
        await Check.ThrowsAsync<LocalEntryLeaseException>(async()=>
        {using var replay=await f.AssetsStore.PrepareEquipmentCraftAsync(account,before,first,catalog,templates,default);});
        await Commit(Plan()); // Applying the same card consumes another bead and is another real enchant.
        Check.Equal(2,f.Account.Premium.BattlePass.MissionState.Daily.Single(r=>r.Id==1).Progress);
        Check.Equal(1U,Item(EquipmentCraftTests.Bead).Count);
        var saved=f.Account.Premium.BattlePass;await f.Reconnect(Guid.NewGuid());
        Check.Equal(saved,f.Account.Premium.BattlePass);Check.Equal(1U,Item(EquipmentCraftTests.Bead).Count);
    }
    private static async Task CraftOwnerProgress()
    {
        foreach(var (method,eventType) in new[]{(LocalEquipmentCraftMethod.Reinforce,16),(LocalEquipmentCraftMethod.Amplify,38),(LocalEquipmentCraftMethod.Enchant,27)})
        {
            await using var f=await QuestCinematicTests.Fixture.CreateMySql();
            var now=new DateTimeOffset(2026,10,19,6,0,0,TimeSpan.FromHours(8));
            var definition=BattlePassMissionTests.Definition();
            definition=definition with {Missions=definition.Missions.SetItem(1,new(1,3,200,eventType,"craft",-1))};
            var catalog=new EquipmentCraftTests.Catalog();catalog.Cost=catalog.Cost with {FailureWeight=0};
            var templates=new EquipmentCraftTests.Templates();
            await SeedAssets(f,10000,new(templates.Get(EquipmentCraftTests.Weapon)!,1,new(123456,45)),
                new(templates.Get(EquipmentCraftTests.Material)!,20,new(0,0)),new(templates.Get(EquipmentCraftTests.Bead)!,3,new(0,0)));
            if(method==LocalEquipmentCraftMethod.Amplify)
            {
                // Independently seed an existing infected weapon in this isolated
                // database; ordinary grants intentionally reject special attributes.
                var original=LocalItemRules.All(f.Assets).Single(row=>row.Template.TemplateId==EquipmentCraftTests.Weapon);
                var infected=LocalEquipmentCraftRules.WithAttributes(original,original.Attributes with {AmplificationType=1,AmplificationValue=12});
                await f.EntryStore.ReleaseOwnerAsync(f.Account.OwnerGuid,default);
                await using(var db=await f.OpenMySqlAsync())
                {
                    using var sql=db.CreateCommand();
                    sql.CommandText="UPDATE local_weapon_assets SET attributes_json=@attributes,raw119=@raw WHERE instance_id=@instance; UPDATE local_entry_characters SET revision=revision+1 WHERE id=@id";
                    sql.Parameters.AddWithValue("@attributes",JsonSerializer.SerializeToUtf8Bytes(infected.Attributes));
                    sql.Parameters.AddWithValue("@raw",infected.Raw119.ToArray());sql.Parameters.AddWithValue("@instance",original.InstanceId.ToString("N"));
                    sql.Parameters.AddWithValue("@id",f.Account.Selected!.Id);Check.Equal(2,await sql.ExecuteNonQueryAsync());
                }
                await f.Reconnect(Guid.NewGuid());
            }
            ((MySqlStateStore)f.AssetsStore).BindBattlePassDefinition(definition,()=>now);
            Check.Equal("MissionsRefreshed",(await Execute(f,definition,new LocalBattlePassMissionRefreshCommand(),now)).Status);
            LocalItemAsset Item(uint id)=>LocalItemRules.All(f.Assets).Single(row=>row.Template.TemplateId==id);
            var target=Item(EquipmentCraftTests.Weapon);var before=f.Assets;
            var command=new LocalEquipmentCraftCommand(1,method,target.Location,target.Slot,target.Template.TemplateId,
                MaterialSlot:method==LocalEquipmentCraftMethod.Enchant?(short)-1:checked((short)Item(EquipmentCraftTests.Material).Slot),
                Npc:1,SourceSlot:method==LocalEquipmentCraftMethod.Enchant?Item(EquipmentCraftTests.Bead).Slot:ushort.MaxValue);
            var executor=new LocalEquipmentCraftExecutor(f.AssetsStore,catalog,templates,new FoundationExecutor(),()=>99999);
            string facts=await f.ReadFactsAsync();
            var abandoned=await executor.ExecuteAsync(command,f.Context(),default);
            using(var write=abandoned.Prepared??throw new InvalidOperationException("Craft did not prepare: "+((LocalEquipmentCraftOutcome)abandoned.Outcome!).Reason))
            {
                var proposed=(LocalEquipmentCraftOutcome)write.Success.Outcome!;
                Check.Equal(1,proposed.Account.Premium.BattlePass.MissionState.Daily.Single(row=>row.Id==1).Progress);
                Check.Equal(0,f.Account.Premium.BattlePass.MissionState.Daily.Single(row=>row.Id==1).Progress);
            }
            Check.Equal(facts,await f.ReadFactsAsync());
            await FailMissionWrite(f,"fail_craft_owner_mission","UPDATE","craft mission rollback");
            try
            {
                var failed=await executor.ExecuteAsync(command,f.Context(),default);
                Check.True(failed.Prepared is null);Check.Equal("Rejected",((LocalEquipmentCraftOutcome)failed.Outcome!).Status);
                Check.Equal(facts,await f.ReadFactsAsync());
                Check.True(LocalItemRules.SameAssets(before,await f.AssetsStore.ReadAssetsAsync(f.Account,default)));
            }
            finally{await f.ExecuteMySqlAsync("DROP TRIGGER fail_craft_owner_mission");}
            var effect=await executor.ExecuteAsync(command,f.Context(),default);LocalEquipmentCraftOutcome result;
            using(var write=effect.Prepared??throw new InvalidOperationException("Craft did not prepare after rollback"))
            {Check.True(write.Commit() is null);result=(LocalEquipmentCraftOutcome)write.Success.Outcome!;}
            Check.Equal("Crafted",result.Status);f.Account=result.Account;f.Assets=result.Assets!;
            Check.Equal(1,f.Account.Premium.BattlePass.MissionState.Daily.Single(row=>row.Id==1).Progress);
            Check.Equal(method==LocalEquipmentCraftMethod.Enchant?10000L:9900L,f.Assets.Gold);
            Check.Equal(method==LocalEquipmentCraftMethod.Enchant?2U:3U,Item(EquipmentCraftTests.Bead).Count);
            Check.Equal(method==LocalEquipmentCraftMethod.Enchant?20U:18U,Item(EquipmentCraftTests.Material).Count);
            Check.Equal(target.InstanceId,Item(EquipmentCraftTests.Weapon).InstanceId);
            Check.Equal(1,f.Assets.Receipts.Count(row=>row.Key.StartsWith("equipment-craft:",StringComparison.Ordinal)));
            facts=await f.ReadFactsAsync();
            var context=f.Context();context=context with {Snapshot=context.Snapshot with
                {Modules=context.Snapshot.Modules!.Add(typeof(LocalEquipmentCraftReplay),result.Replay!)}};
            var replay=await executor.ExecuteAsync(command,context,default);
            Check.True(replay.Prepared is null);Check.Equal(result.Result,((LocalEquipmentCraftOutcome)replay.Outcome!).Result);
            Check.Equal(facts,await f.ReadFactsAsync());
            var saved=f.Account.Premium.BattlePass;await f.Reconnect(Guid.NewGuid());
            Check.Equal(saved,f.Account.Premium.BattlePass);Check.Equal(target.InstanceId,Item(EquipmentCraftTests.Weapon).InstanceId);
            Check.Equal(method==LocalEquipmentCraftMethod.Enchant?2U:3U,Item(EquipmentCraftTests.Bead).Count);
            Check.Equal(method==LocalEquipmentCraftMethod.Enchant?20U:18U,Item(EquipmentCraftTests.Material).Count);
        }
    }
    private static async Task ShopVisit()
    {
        await using var f=await QuestCinematicTests.Fixture.CreateMySql();
        var now=new DateTimeOffset(2026,10,19,6,0,0,TimeSpan.FromHours(8));
        var definition=BattlePassMissionTests.Definition();
        Check.Equal("MissionsRefreshed",(await Execute(f,definition,new LocalBattlePassMissionRefreshCommand(),now)).Status);
        var before=await f.ReadFactsAsync();var pass=f.Account.Premium.BattlePass;
        var plan=LocalBattlePassMissionRules.PlanShopVisit(f.Account,f.Assets,definition,now);
        Check.Equal(1,plan.Assets.Premium.BattlePass.MissionState.Daily.Single(row=>row.Id==2).Progress);
        Check.True(plan.Assets.Premium.BattlePass.MissionState.Daily.Where(row=>row.Id!=2).All(row=>row.Progress==0));
        Check.True(plan.Assets.Premium.BattlePass.MissionState.Weekly.All(row=>row.Progress==0));
        Check.True(plan.Assets.Premium.BattlePass.MissionState.Season.All(row=>row.Progress==0));
        Check.Equal(0,plan.Assets.Premium.BattlePass.Experience);
        var forged=plan with {Assets=plan.Assets with {Cera=plan.Assets.Cera+1}};
        try{using var invalid=await f.AssetsStore.PrepareBattlePassMissionAsync(f.Account,f.Assets,forged,default);throw new InvalidOperationException("Unrelated wallet accepted");}
        catch(InvalidDataException){ }
        Check.Throws<InvalidDataException>(()=>LocalBattlePassMissionRules.ValidatePlan(f.Account,f.Assets,plan with {CountLogin=true}));
        var progress=plan.Assets.Premium.BattlePass.MissionState;
        var extra=progress with {Daily=progress.Daily.Select(row=>row.Id==2?row with {Progress=2}:row).ToImmutableArray()};
        var forgedCount=plan with {Assets=plan.Assets with {Premium=plan.Assets.Premium with
            {BattlePass=plan.Assets.Premium.BattlePass with {MissionState=extra}}}};
        Check.Throws<InvalidDataException>(()=>LocalBattlePassMissionRules.ValidatePlan(f.Account,f.Assets,forgedCount));
        Check.Throws<InvalidDataException>(()=>LocalBattlePassMissionRules.PlanShopVisit(f.Account,f.Assets,
            definition with {Missions=definition.Missions.SetItem(2,definition.Missions[2] with {EventType=3})},now));
        Check.Throws<InvalidDataException>(()=>LocalBattlePassMissionRules.PlanShopVisit(f.Account,f.Assets,definition,now.AddDays(1)));
        await FailMissionWrite(f,"fail_shop_visit","UPDATE","visit rollback");
        Check.Equal("PersistenceFailure",(await Execute(f,definition,new LocalBattlePassShopVisitCommand(),now)).Status);
        Check.Equal(before,await f.ReadFactsAsync());Check.Equal(pass,f.Account.Premium.BattlePass);
        Check.Equal(pass,(await f.EntryStore.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default)).Premium.BattlePass);
        await f.ExecuteMySqlAsync("DROP TRIGGER fail_shop_visit");
        Check.Equal("ShopVisited",(await Execute(f,definition,new LocalBattlePassShopVisitCommand(),now)).Status);
        Check.Equal(1,f.Account.Premium.BattlePass.MissionState.Daily.Single(row=>row.Id==2).Progress);
        Check.Equal("ShopVisited",(await Execute(f,definition,new LocalBattlePassShopVisitCommand(),now)).Status);
        Check.Equal(2,f.Account.Premium.BattlePass.MissionState.Daily.Single(row=>row.Id==2).Progress);
        long revision=f.Assets.Revision;pass=f.Account.Premium.BattlePass;
        Check.Equal("ShopVisitCurrent",(await Execute(f,definition,new LocalBattlePassShopVisitCommand(),now)).Status);
        Check.Equal(revision,f.Assets.Revision);Check.Equal(pass,f.Account.Premium.BattlePass);
        var staleAccount=f.Account;var staleAssets=f.Assets;
        var stalePlan=LocalBattlePassMissionRules.PlanShopVisit(staleAccount,staleAssets,definition,now);
        await f.Reconnect(Guid.NewGuid());Check.Equal(pass,f.Account.Premium.BattlePass);
        try{using var old=await f.AssetsStore.PrepareBattlePassMissionAsync(staleAccount,staleAssets,stalePlan,default);throw new InvalidOperationException("Old shop owner accepted");}
        catch(LocalEntryLeaseException){ }
        await SetPhase(f,LocalEntryPhase.Selected);
        Check.Equal("Rejected",(await Execute(f,definition,new LocalBattlePassShopVisitCommand(),now)).Status);
        await SetPhase(f,LocalEntryPhase.TownReady);
        Check.Equal("Rejected",(await Execute(f,definition with {Schedule=LocalBattlePassSchedule.Disabled},new LocalBattlePassShopVisitCommand(),now)).Status);
        // A valid PVF period without mission 2 must never turn the report into
        // progress for some other type11 mission or a season-only mission.
        var absent=definition with {DailyMissionRows=[System.Collections.Immutable.ImmutableArray.Create(1,3,4,5,6,7)]};
        var empty=f.Assets with {Premium=f.Assets.Premium with {BattlePass=LocalBattlePassState.Empty}};
        var emptyAccount=f.Account with {Premium=empty.Premium};
        var selection=LocalBattlePassMissionRules.PlanRefresh(emptyAccount,empty,absent,now);
        Check.Throws<InvalidDataException>(()=>LocalBattlePassMissionRules.PlanShopVisit(emptyAccount with {Premium=selection.Assets.Premium},selection.Assets,absent,now));
    }
    private static async Task RepairProgress()
    {
        await using var f=await QuestCinematicTests.Fixture.CreateMySql();
        var now=new DateTimeOffset(2026,10,19,6,0,0,TimeSpan.FromHours(8));
        var definition=BattlePassMissionTests.Definition();
        definition=definition with {Missions=definition.Missions.SetItem(1,new(1,3,200,18,"repair",-1))};
        ((MySqlStateStore)f.AssetsStore).BindBattlePassDefinition(definition,()=>now);
        await SeedAssets(f,1000,new LocalAssetGrant(EquipmentRepairTests.Template(20),1,new(123,10)));
        Check.Equal("MissionsRefreshed",(await Execute(f,definition,new LocalBattlePassMissionRefreshCommand(),now)).Status);
        var before=f.Assets;var account=f.Account;var command=new LocalEquipmentRepairCommand(20,0,65535,65535,0,0);
        var catalog=new EquipmentRepairTests.Catalog();
        var executor=new LocalCommerceExecutor(f.AssetsStore,catalog,new Items(),new FoundationExecutor());
        async Task<LocalCommerceOutcome> Repair()
        {
            var effect=await executor.ExecuteAsync(command,f.Context(),default);using var prepared=effect.Prepared;
            var result=(LocalCommerceOutcome)(prepared?.Commit()??prepared?.Success??effect).Outcome!;
            if(result.Apply){f.Account=result.Account;f.Assets=result.Assets!;}return result;
        }
        // Failure occurs after the original equipment and wallet mutations, during
        // the same transaction's account mission save. All three must roll back.
        string durable=await f.ReadFactsAsync();
        await FailMissionWrite(f,"fail_repair_mission","UPDATE","progress rollback");
        Check.Equal(LocalCommerceStatus.PersistenceFailure,(await Repair()).Result);
        Check.Equal(durable,await f.ReadFactsAsync());
        Check.True(LocalItemRules.SameAssets(before,await f.AssetsStore.ReadAssetsAsync(f.Account,default)));
        Check.Equal(account.Premium.BattlePass,(await f.EntryStore.ReadLocalEntryAsync(f.Account.OwnerGuid,f.Account.Epoch,default)).Premium.BattlePass);
        await f.ExecuteMySqlAsync("DROP TRIGGER fail_repair_mission");
        Check.Equal(LocalCommerceStatus.EquipmentRepaired,(await Repair()).Result);
        Check.Equal(912L,f.Assets.Gold);Check.Equal((ushort)45,LocalItemRules.All(f.Assets).Single().Attributes.Durability);
        Check.Equal(1,f.Account.Premium.BattlePass.MissionState.Daily.Single(r=>r.Id==1).Progress);
        Check.Equal(1,f.Assets.Receipts.Count(r=>r.Key.StartsWith("equipment-repair:",StringComparison.Ordinal)));
        var saved=f.Account.Premium.BattlePass;var oldRevision=f.Assets.Revision;
        await f.Reconnect(Guid.NewGuid());Check.Equal(saved,f.Account.Premium.BattlePass);
        Check.Equal(LocalCommerceStatus.EquipmentRepaired,(await Repair()).Result);
        Check.Equal(saved,f.Account.Premium.BattlePass);Check.Equal(oldRevision,f.Assets.Revision);
        Check.Equal(912L,f.Assets.Gold);Check.Equal(1,f.Assets.Receipts.Count(r=>r.Key.StartsWith("equipment-repair:",StringComparison.Ordinal)));
    }

    private static async Task SeedAssets(QuestCinematicTests.Fixture f, long gold, params LocalAssetGrant[] grants)
    {
        var planned = LocalAssetMutations.PlanChange(f.Account, f.Assets, [], [.. grants], new(Gold: gold));
        using var seed = await f.AssetsStore.PrepareGameplayChangeAsync(f.Account, f.Assets, f.Account.Selected!, planned, default);
        seed.Commit();
        f.Account = seed.ProposedAccount;
        f.Assets = seed.ProposedAssets;
    }

    private static Task FailMissionWrite(QuestCinematicTests.Fixture f, string name, string operation, string reason) =>
        f.ExecuteMySqlAsync($"""
            CREATE TRIGGER {name} BEFORE {operation} ON local_account_battle_pass FOR EACH ROW
            SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='{reason}'
            """);
}
