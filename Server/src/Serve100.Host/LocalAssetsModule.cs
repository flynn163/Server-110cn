using Serve100.Game;
using Serve100.Protocol;

namespace Serve100.Host;

/// <summary>Extends existing entry routes; lifecycle and the account owner remain LocalEntryModule's.</summary>
public static class LocalAssetsModule
{
    private static volatile ILocalClient110GrowthCatalog? s_client110GrowthCatalog;
    internal static ILocalClient110GrowthCatalog? Client110GrowthCatalog => s_client110GrowthCatalog;

    public static void ConfigureClient110GrowthCatalog(ILocalClient110GrowthCatalog? catalog)
        => s_client110GrowthCatalog = catalog;

    public static IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> Routes(IEnumerable<KeyValuePair<RouteKey,IFrameHandler>> entryRoutes,Action<IEnumerable<LocalInventorySortSource>>? prepareSort=null)
    {
        foreach(var route in entryRoutes)
            yield return route.Key is {Transport:TransportKind.Game,Direction:PacketDirection.ClientToServer,Class:1,Opcode:143 or 120}
                ? new(route.Key,new ProjectionHandler(route.Value)) : route;
        yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,19),new MoveHandler());
        yield return new(new(TransportKind.Game,PacketDirection.ClientToServer,1,20),new SortHandler(prepareSort));
    }
    internal static bool IsInitialInventoryProjection(RouteResult result, LocalAccountSnapshot account, LocalChannelState? channel)
        =>result.Outcome=="LocalEntrySpecialLobbyLoading"
            ?LocalSpecialChannelRules.CanProjectAssets(account,channel)
            :LocalEntryModule.IsInitialTownProjection(result)&&account.Phase is LocalEntryPhase.TownLoading or LocalEntryPhase.TownReady;

    private sealed class SortHandler(Action<IEnumerable<LocalInventorySortSource>>? prepareSort) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var dto=LocalInventorySortPackets.Read(packet.Body);
            var request=new LocalInventorySortCommand(dto.Category,dto.Order){List=dto.List};
            var before=context.Session.Snapshot.Get<LocalAssetsSnapshot>();
            if(dto.List is 0 or 1 && (dto.Order is 1 or 5 or 6 or 9 or 10 || dto.Order==3&&dto.List==0&&dto.Category==2)
                &&context.Session.Snapshot.Get<LocalAccountSnapshot>() is {} account
                &&before is {} current)
                prepareSort?.Invoke(LocalInventorySortRules.MetadataSources(account,current,request));
            var result=await context.Session.SubmitAsync(request,token);
            var outcome=result.Outcome as LocalAssetsOutcome??throw new ProtocolException("Inventory sort omitted its result");
            await context.RecordResultAsync("LocalInventorySort"+outcome.Result,System.Text.Json.JsonSerializer.Serialize(new
                {dto.List,dto.Category,dto.Order,outcome.Reason,Revision=outcome.Account.Selected?.Revision,ClientUI="NOT_OBSERVED"}));
            if(outcome.Result==LocalAssetsStatus.LeaseLost)throw new ProtocolException("Inventory sort owner is retired");
            if(outcome.Result==LocalAssetsStatus.Sorted&&outcome.Assets is {} assets)
            {
                var character=outcome.Account.Selected!;
                var ack=LocalInventorySortPackets.Accepted(dto.List);
                var bag=dto.List switch
                {
                    1=>LocalSpecialAssetsPackets.AvatarBag(character.Gameplay.SpecialAssets.Items.Where(r=>r.Location==1)
                        .Select(LocalSpecialAssetsModule.ItemView).ToArray(),character.Gameplay.SpecialAssets.AvatarExpansion),
                    7=>LocalSpecialAssetsModule.PetBagPacket(character,assets),
                    46=>LocalSpecialAssetsModule.RuneBagPacket(character),
                    2 or 12=>CargoPacket(assets,checked((byte)dto.List)),
                    _=>BagPacket(assets)
                };
                var runeWorn=dto.List==46?LocalSpecialAssetsModule.RuneWornPacket(character):null;
                // Native ACK20 releases pending and refreshes the UI; make the committed bag visible first.
                await Notice(context,packet.Sequence,13,bag,token);
                if(runeWorn is not null)await Notice(context,packet.Sequence,14,runeWorn,token);
                if(dto.List==7)await Notice(context,packet.Sequence,105,LocalSpecialAssetsPackets.Creatures(
                    character.Gameplay.SpecialAssets.Items.Where(r=>r.Pet is not null)
                        .Select(r=>LocalSpecialAssetsModule.CreatureView(r,character.Gameplay.SpecialAssets.TownDisplay,context.PetNames)).ToArray()),token);
                await Reply(ack);
            }
            else if(outcome.Result is LocalAssetsStatus.Rejected or LocalAssetsStatus.PersistenceFailure)
            {
                await Reply(LocalInventorySortPackets.Rejected(dto.List));
                if(outcome.Reason?.StartsWith("Sort metadata is unavailable",StringComparison.Ordinal)==true)
                    await Notice(context,packet.Sequence,488,LocalServerNoticePackets.Announcement("该栏位中有暂不支持排序的物品，位置未改变。"),token);
            }
            else throw new ProtocolException("Unexpected inventory sort outcome");
            return new("LocalInventorySort"+outcome.Result,outcome.Reason);
            ValueTask Reply(byte[] body)=>context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,20,packet.Sequence,body),token);
        }
    }
    private sealed class ProjectionHandler(IFrameHandler entry) : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var before=context.Session.Snapshot.Get<LocalAccountSnapshot>();
            var result=await entry.HandleAsync(packet,context,token);
            var account=context.Session.Snapshot.Get<LocalAccountSnapshot>();
            // Complete bag replacement belongs to this selection's first town
            // projection, whether the client begins with120 or143. Sync retries
            // keep the existing ACK/confirmation contract and never reset a bag.
            if(before is not {Phase:LocalEntryPhase.Selected,Selected:{} prior}
                || account is not {Selected:{} selected}
                || before.OwnerGuid!=account.OwnerGuid || before.Epoch!=account.Epoch || prior.Id!=selected.Id)return result;
            if(!LocalAssetsModule.IsInitialInventoryProjection(result,account,context.Session.Snapshot.Get<LocalChannelState>()))return result;
            var run=context.Session.Snapshot.Get<LocalDungeonState>();
            // Current() also requires TownReady; here the proven transition is
            // TownLoading, so compare the run's owner identity explicitly.
            if(run is not null && run.Owner==account.OwnerGuid && run.Epoch==account.Epoch && run.CharacterId==selected.Id
                && run.Phase is LocalDungeonPhase.Loading or LocalDungeonPhase.Ready)return result;
            bool readOnly=result.Outcome=="LocalEntrySpecialLobbyLoading"||LocalEntryModule.IsInitialRaidProjection(result);
            if(!readOnly)
            {
                var import=await context.Session.SubmitAsync(new LocalSharedMaterialImportCommand(),token);
                if(import.Outcome is not LocalAssetsOutcome {Result:LocalAssetsStatus.Projected})
                {
                    var failed=import.Outcome as LocalAssetsOutcome;
                    if(failed?.Result==LocalAssetsStatus.LeaseLost)
                        throw new ProtocolException($"Asset import LeaseLost: {failed.Reason}");
                    throw new ProtocolException($"Asset import failed ({failed?.Result}): {failed?.Reason ?? "could not prove the current character lease"}");
                }
                var runeImport=await context.Session.SubmitAsync(new LocalLegacyRuneImportCommand(),token);
                if(runeImport.Outcome is not LocalAssetsOutcome {Result:LocalAssetsStatus.Projected})
                {
                    var failed=runeImport.Outcome as LocalAssetsOutcome;
                    if(failed?.Result==LocalAssetsStatus.LeaseLost)
                        throw new ProtocolException($"Legacy rune import LeaseLost: {failed.Reason}");
                    throw new ProtocolException($"Legacy rune import failed ({failed?.Result}): {failed?.Reason ?? "could not prove the current character lease"}");
                }
            }
            var projection=await context.Session.SubmitAsync(readOnly?(SessionCommand)new LocalAssetsReadCommand():new LocalInventoryExpiryCommand(),token);
            if(projection.Outcome is not LocalAssetsOutcome {Result:LocalAssetsStatus.Projected,Assets:{} assets} outcome)
            {
                var failed=projection.Outcome as LocalAssetsOutcome;
                if(failed?.Result==LocalAssetsStatus.LeaseLost)
                    throw new ProtocolException($"Asset projection LeaseLost: {failed.Reason}");
                throw new ProtocolException($"Asset projection failed ({failed?.Result}): {failed?.Reason ?? "could not prove the current character lease"}");
            }
            await ProjectGameplayAsync(context,packet.Sequence,outcome.Account,assets,token);
            return result;
        }
    }
    private sealed class MoveHandler : IFrameHandler
    {
        public async ValueTask<RouteResult> HandleAsync(WirePacket packet,RouteContext context,CancellationToken token)
        {
            var dto=LocalAssetsPackets.ReadMove(packet.Body);
            var command=new LocalAssetMove(packet.Sequence,dto.SourceList,dto.SourceSlot,dto.SourceInstance,dto.Count,
                dto.DestinationList,dto.DestinationSlot,dto.DestinationInstance,dto.DestinationStack,dto.ActorIndex,dto.State0,dto.State1);
            var before=context.Session.Snapshot.Get<LocalAssetsSnapshot>();
            var prior=context.Session.Snapshot.Get<LocalAccountSnapshot>()?.Selected;
            var result=await context.Session.SubmitAsync(new LocalAssetsMoveCommand(command),token);
            var outcome=result.Outcome as LocalAssetsOutcome ?? throw new ProtocolException("Asset owner returned an unexpected result");
            await context.RecordResultAsync("LocalAssets"+outcome.Result,System.Text.Json.JsonSerializer.Serialize(new
            {outcome.Reason,Character=outcome.Account.Selected?.Id,Revision=outcome.Account.Selected?.Revision,
                command.SourceList,command.SourceSlot,command.SourceTemplate,command.Count,command.DestinationList,command.DestinationSlot,
                command.DestinationTemplate,command.DestinationStack,command.ActorIndex,command.State0,command.State1,
                EntryPhase=outcome.Account.Phase.ToString(),DungeonPhase=context.Session.Snapshot.Get<LocalDungeonState>()?.Phase.ToString(),ClientUI="NOT_OBSERVED"}));
            if(outcome.Result==LocalAssetsStatus.LeaseLost)throw new ProtocolException("Asset account owner is retired");
            if(outcome.Result is LocalAssetsStatus.Rejected or LocalAssetsStatus.PersistenceFailure)
            {
                await Reply(LocalAssetsPackets.MoveRejected(dto.SourceList,dto.DestinationList));
                if(outcome.ReassertMoveSlots&&outcome.Assets is {} checkedAssets
                    &&context.Session.Snapshot.Get<LocalAccountSnapshot>() is {} owner&&checkedAssets.Current(owner)
                    &&checkedAssets.AccountRevision==owner.AssetRevision)
                {
                    (byte List,ushort Slot)[] endpoints=[(command.SourceList,command.SourceSlot),(command.DestinationList,command.DestinationSlot)];
                    var rows=LocalItemRules.All(checkedAssets);
                    var bagSlots=endpoints.Where(end=>end.List==0&&end.Slot is >=3 and <=360 or >=363 and <=374)
                        .Select(end=>end.Slot).Distinct().ToArray();
                    if(bagSlots.Length!=0)
                    {
                        var bag=rows.Where(row=>row.Location==0&&bagSlots.Contains(row.Slot)).Select(ItemView).ToArray();
                        await Notice(context,packet.Sequence,14,LocalAssetsPackets.OrdinaryBagDelta(null,bag,
                            bagSlots.Except(bag.Select(item=>item.Slot)).ToArray()),token);
                    }
                    foreach(var end in endpoints.Distinct().Where(end=>end.List==3
                        &&(LocalItemRules.OrdinaryWearSlots.Contains(end.Slot)||end.Slot==LocalOffhandWeaponRules.Slot)))
                    {
                        var worn=rows.SingleOrDefault(row=>row.Location==3&&row.Slot==end.Slot);
                        await Notice(context,packet.Sequence,14,LocalAssetsPackets.OrdinaryWornUpdate(end.Slot,worn is null?null:ItemView(worn)),token);
                    }
                }
                return new("LocalAssets"+outcome.Result,outcome.Reason);
            }
            if(outcome.Result is not (LocalAssetsStatus.Moved or LocalAssetsStatus.Replayed) || outcome.Assets is not {} assets || outcome.Move is not {} move)
                throw new ProtocolException("Asset result omitted its committed projection");
            await Reply(LocalAssetsPackets.MoveAccepted(move.SourceList,move.SourceSlot,move.Count,move.DestinationList,move.DestinationSlot));
            if(move.SourceList==0&&move.DestinationList==0)
            {
                if(outcome.Result==LocalAssetsStatus.Replayed)
                {
                    // Immediate replay runs ACK19 again on the client, which would reverse an
                    // already committed move/swap. Reassert only the two committed slots on replay;
                    // normal first-time moves rely on native ACK19 so N14 never triggers a false
                    // "item acquired" notice when swapping two occupied bag slots.
                    ushort[] slots=[move.SourceSlot,move.DestinationSlot];
                    var rows=LocalItemRules.All(assets).Where(row=>row.Location==0&&slots.Contains(row.Slot)).Select(ItemView).ToArray();
                    if(command.SourceTemplate!=0&&command.DestinationTemplate!=0&&rows.Length==2)
                        await Notice(context,packet.Sequence,14,LocalAssetsPackets.OrdinaryBagDelta(null,[],slots),token);
                    await Notice(context,packet.Sequence,14,LocalAssetsPackets.OrdinaryBagDelta(null,rows,slots.Except(rows.Select(row=>row.Slot)).ToArray()),token);
                }
                return new("LocalAssets"+outcome.Result);
            }
            if(move.SourceList==LocalWeiyangAssetRules.OddInventory&&move.DestinationList==LocalWeiyangAssetRules.OddInventory)
            {
                await Notice(context,packet.Sequence,13,LocalWeiyangProjection.OddInventory(assets),token);
                // N13 recreates inventory objects; rebind the actor to those
                // real objects, including count0 after removing its last jade.
                await Notice(context,packet.Sequence,2,LocalActorProjection.Mode1(context,LocalEntryModule.View(outcome.Account.Selected!),true,assets),token);
                foreach(var row in LocalSpecialAssetsModule.RuneRefresh(outcome.Account.Selected!))
                    await Notice(context,packet.Sequence,row.Opcode,row.Body,token);
                return new("LocalAssets"+outcome.Result);
            }
            if(move.SourceList==LocalWeiyangAssetRules.CompassInventory&&move.DestinationList==LocalWeiyangAssetRules.CompassInventory)
            {
                await Notice(context,packet.Sequence,13,LocalWeiyangProjection.CompassInventory(assets),token);
                return new("LocalAssets"+outcome.Result);
            }
            bool ordinaryCargo=move.SourceList==0&&move.DestinationList is 2 or 12||move.DestinationList==0&&move.SourceList is 2 or 12;
            bool enchantWear=(move.SourceList==0&&move.DestinationList==3||move.SourceList==3&&move.DestinationList==0)
                &&context.Session.Snapshot.Get<LocalExpertJobShopState>() is {Job:1} stall&&LocalExpertJobShopModule.Live(context,stall);
            bool canProjectBagDelta=before is not null&&before.BelongsTo(outcome.Account)&&before.BagExpansion==assets.BagExpansion;
            if((ordinaryCargo||enchantWear)&&canProjectBagDelta)
            {
                // ACK19 describes the first destination. Reassert its bag endpoint on replay and
                // preserve unrelated inventory objects during ordinary cargo and stall moves.
                ushort bagSlot=move.SourceList==0?move.SourceSlot:move.DestinationSlot;
                foreach(var delta in LocalInventoryAcquisitionModule.Delta(before!,assets,refreshWallets:false,reassertSlot:bagSlot))
                    await Notice(context,packet.Sequence,14,delta,token);
            }
            else await Notice(context,packet.Sequence,13,BagPacket(assets),token);
            if(move.SourceList==7||move.DestinationList==7)
                await Notice(context,packet.Sequence,13,LocalSpecialAssetsModule.PetBagPacket(outcome.Account.Selected!,assets),token);
            if(move.SourceList==LocalMedalInventory.Location||move.DestinationList==LocalMedalInventory.Location)
                await Notice(context,packet.Sequence,13,MedalPacket(assets),token);
            foreach(byte list in new[]{move.SourceList,move.DestinationList}.Distinct().Where(list=>list is 2 or 12))
                await Notice(context,packet.Sequence,13,CargoPacket(assets,list),token);
            if(move.SourceList!=3 && move.DestinationList!=3)return new("LocalAssets"+outcome.Result);
            if(enchantWear&&canProjectBagDelta)
            {
                ushort wornSlot=move.SourceList==3?move.SourceSlot:move.DestinationSlot;
                var worn=assets.Worn.SingleOrDefault(row=>row.Slot==wornSlot);
                await Notice(context,packet.Sequence,14,LocalAssetsPackets.OrdinaryWornUpdate(wornSlot,worn is null?null:ItemView(worn)),token);
            }
            else await Notice(context,packet.Sequence,14,WornPacket(assets,move.SourceList==LocalMedalInventory.Location||move.DestinationList==LocalMedalInventory.Location),token);
            // ACK19 and N14 update the existing dungeon equipment. Full N2
            // creates another actor; Mode0 belongs to the town appearance path.
            var run=context.Session.Snapshot.Get<LocalDungeonState>();
            if(run is not null && run.Current(outcome.Account)
                && run.Phase is LocalDungeonPhase.Loading or LocalDungeonPhase.Ready)
                return new("LocalAssets"+outcome.Result);
            var view=LocalEntryModule.View(outcome.Account.Selected!);
            await Notice(context,packet.Sequence,2,LocalActorProjection.Mode1(context,view,true),token);
            foreach(var row in LocalSpecialAssetsModule.RuneRefresh(outcome.Account.Selected!))
                await Notice(context,packet.Sequence,row.Opcode,row.Body,token);
            // Full equipment updates do not refresh the town actor's appearance.
            // Use the same appearance projection as avatar moves, including the
            // empty weapon sentinel on unequip and the committed view on replay.
            if(move.SourceList==3 && move.SourceSlot is 12 or 13 || move.DestinationList==3 && move.DestinationSlot is 12 or 13)
                await LocalTownAppearance.SendMoveAsync(context,command,prior,view,outcome.Result==LocalAssetsStatus.Replayed,token);
            return new("LocalAssets"+outcome.Result);
            ValueTask Reply(byte[] body)=>context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,1,19,packet.Sequence,body),token);
        }
    }
    // Keep legacy saved synthetic durability intact, but expose the native no-durability value.
    private static ushort VisibleDurability(LocalItemAsset row)=>LocalItemRules.DurabilityFreeEquipment(row.Template)?(ushort)0:row.Attributes.Durability;
    private static Client110ItemExtensionView? ResolveClient110Extension(LocalItemAsset row)
    {
        var epic110 = s_client110GrowthCatalog is { } growthCatalog
            ? LocalClient110GrowthRules.ResolveEffectiveOptions(row, growthCatalog)
            : row.Attributes.Epic110Options;
        byte weaponEffect = row.Attributes.BakalWeaponEffectRegistered && LocalClient110GrowthRules.HasBakalWeaponEffectOptions(row)
            ? Client110GrowthPackets.BakalWeaponEffectFlag : (byte)0;
        if (epic110 is not { } opt)
            return weaponEffect == 0 ? null : new Client110ItemExtensionView(0, 0, 0, 0, 0, 0, false, weaponEffect);
        return new Client110ItemExtensionView(opt.OptionExp, opt.Option0, opt.Option1, opt.Option2, opt.Option3, opt.TransferredMask,
            opt.IsMistGear, (byte)(opt.ExtraFlags | weaponEffect))
        {
            Option4 = opt.Option4,
            Option5 = opt.Option5,
            UsedCount = opt.UsedCount,
            SpecialEquipMode = opt.SpecialEquipMode,
            TransformationFlag = opt.TransformationFlag
        };
    }
    private static ushort VisibleAmplificationValueForWire(LocalItemAsset row)
    {
        ushort value = row.Attributes.VisibleAmplificationValue;
        if (value != 0)
            return value;
        // 兼容历史增幅书遗留的 AmplificationType in 1..4 但 AmplificationValue == 0 的存量装备，
        // 防止 110CN 客户端在 CreateData+0x24 == 0 时按非增幅装备处理或显示异常。
        if (row.Attributes.VisibleAmplificationType is >= 1 and <= 4)
            return (ushort)Math.Clamp((int)Math.Round(Math.Max(1, (int)row.Template.MinimumLevel) * 0.05, MidpointRounding.AwayFromZero), 1, ushort.MaxValue);
        return 0;
    }

    public static LocalBagItemView ItemView(LocalItemAsset row)
    {
        return new(row.Slot,row.Template.TemplateId,
            row.Template.Kind is LocalItemKind.Stackable or LocalItemKind.WeiyangCompass?row.Count:row.Attributes.QualitySeed,VisibleDurability(row),ProjectedCore(row),
            row.Template.Kind is not (LocalItemKind.Stackable or LocalItemKind.WeiyangCompass),row.Attributes.Reinforcement,row.Attributes.Forge,row.Attributes.VisibleAmplificationType,
            VisibleAmplificationValueForWire(row),row.Attributes.Binding)
            {Emblem=LocalEmblemRules.IsEmblem(row.Template),SelectionAbilities=SelectionAbilities(row),FusionSource=row.Attributes.Amalgamation?.SourceTemplateId??0,
                Inherited=row.Attributes.Inherited,EpicExchangeInstance=row.Attributes.EpicExchangeInstance,
                DisjointRestricted=row.Attributes.DisjointRestricted,BanTransportStone=row.Attributes.BanTransportStone,
                CompletedTrades=row.Attributes.TradeState?.Completed??0,
                BoundByWear=row.Attributes.TradeState?.BoundByWear==true,
                Client110Extension=ResolveClient110Extension(row)};
    }
    // Use for actions whose only ordinary bag change is the requested stack.
    internal static byte[] ConsumableSlotPacket(LocalAssetsSnapshot assets,ushort slot)
    {
        var row=assets.Items.SingleOrDefault(item=>item.Location==0&&item.Slot==slot);
        return row is null?LocalAssetsPackets.OrdinaryBagDelta(null,[],[slot])
            :LocalAssetsPackets.OrdinaryBagDelta(null,[ItemView(row)],[]);
    }
    public static byte[] BagPacket(LocalAssetsSnapshot assets)=>LocalAssetsPackets.OrdinaryBag(checked((uint)assets.Gold),checked((uint)assets.Coin),
        LocalItemRules.All(assets).Where(row=>row.Location==0).Select(ItemView).ToArray(),assets.BagExpansion);
    public static byte[] CargoPacket(LocalAssetsSnapshot assets,byte list)=>LocalAssetsPackets.Cargo(list,
        list==2?assets.PersonalCargoCapacity:assets.AccountCargoCapacity,LocalItemRules.All(assets).Where(row=>row.Location==list).Select(ItemView).ToArray(),list==12?checked((uint)assets.AccountCargoGold):0);
    public static byte[] WornPacket(LocalAssetsSnapshot assets,bool compactMedal=false)
        =>LocalAssetsPackets.OrdinaryWornSet(assets.Worn.Select(ItemView).ToArray(),
            compactMedal&&assets.Worn.All(row=>row.Slot!=LocalOffhandWeaponRules.Slot));
    public static byte[] MedalPacket(LocalAssetsSnapshot assets)=>LocalMedalPackets.Inventory(
        assets.Items.Where(row=>row.Location==LocalMedalInventory.Location).Select(ItemView).ToArray());
    public static byte[] CommonInventoryPacket(LocalAssetsSnapshot assets)=>LocalCommonInventoryPackets.Full45(
        LocalItemRules.All(assets).Where(row=>row.Location==LocalItemRules.CommonInventoryLocation).Select(ItemView).ToArray());
    public static LocalEquipmentView EquipmentView(LocalItemAsset row)=>new(checked((byte)row.Slot),row.Template.TemplateId,
        row.Attributes.QualitySeed,VisibleDurability(row),ProjectedCore(row))
    {Reinforcement=row.Attributes.Reinforcement,Forge=row.Attributes.Forge,AmplificationType=row.Attributes.VisibleAmplificationType,
        AmplificationValue=VisibleAmplificationValueForWire(row),SelectionAbilities=SelectionAbilities(row),FusionSource=row.Attributes.Amalgamation?.SourceTemplateId??0,Inherited=row.Attributes.Inherited,
        Client110Extension=ResolveClient110Extension(row)};
    private static byte[]? SelectionAbilities(LocalItemAsset row)
    {
        LocalEquipmentSelectionCore.Validate(row);
        return row.Attributes.Selection is {} state?[state.First,state.Second,state.Third,state.Fourth]:null;
    }
    private static byte[] ProjectedCore(LocalItemAsset row)
    {
        var raw=row.Attributes.MagicSeal is {} state
            ?LocalMagicSealPackets.UnsealedCore(row.Raw119.AsSpan(),state.Options.Select(o=>new LocalMagicSealOptionView(o.Id,o.FirstRatio,o.SecondRatio)).ToArray(),state.Seed)
            :row.Raw119.ToArray();
        bool suppressed=LocalFixedExpirationPolicy.IsLegacyFixedExpiry(row);
        if(suppressed&&raw.Length>=60)Array.Clear(raw,56,4);
        if(raw.Length>=60)
        {
            uint current=System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(raw.AsSpan(56,4));
            uint resolved=LocalFixedExpirationPolicy.ResolveWireExpiry(row.Template.TemplateId,current,suppressed);
            if(resolved!=current)
                System.Buffers.Binary.BinaryPrimitives.WriteUInt32LittleEndian(raw.AsSpan(56,4),resolved);
        }
        if(raw.Length==119&&row.Template.Kind==LocalItemKind.Weapon&&raw[0x72]==0&&raw[0x73]==0&&s_client110GrowthCatalog is {} gc)
        {
            uint bakalId=row.Attributes.Amalgamation is {Group:7} f?f.SourceTemplateId:row.Template.TemplateId;
            if(gc.GetBakalWeaponDefaultOptions(bakalId) is {} defs)
            {
                raw[0x72]=defs.Option0;
                raw[0x73]=defs.Option1;
            }
        }
        return raw;
    }
    // Construct every body before the first send; recovery callers may encode these into one prepared batch.
    public static (ushort Opcode,byte[] Body)[] GameplayPackets(LocalAssetsSnapshot assets,IReadOnlyDictionary<uint,uint>? cashLimits=null,
        LocalCharacter? character=null,IReadOnlyDictionary<uint,uint>? characterLimits=null,IReadOnlyDictionary<uint,LocalCashPurchasePolicy>? cashPolicies=null,
        IReadOnlyDictionary<uint,LocalCashPurchasePolicy>? characterPolicies=null,RouteContext? context=null)
    {
        var packets=new List<(ushort,byte[])>{(13,BagPacket(assets)),(14,WornPacket(assets)),(53,LocalEntryPackets.AccountWallet(assets.Cera))};
        packets.Add((413,LocalMileagePackets.Snapshot(assets.Mileage.Balance,assets.Mileage.ByCashshop,assets.Mileage.Today)));
        if(!assets.EpicPieces.IsEmpty)packets.Add((LocalEpicBookPackets.Opcode,LocalEpicBookPackets.Snapshot(assets.EpicPieces)));
        if(character is not null&&assets.Items.Any(row=>row.Location==7))
            packets.Add((13,LocalSpecialAssetsModule.PetBagPacket(character,assets)));
        if(character is not null&&LocalSpecialAssetsModule.HasRuneRows(character))
        {
            packets.Add((13,LocalSpecialAssetsModule.RuneBagPacket(character)));
            packets.Add((14,LocalSpecialAssetsModule.RuneWornPacket(character)));
        }
        if(assets.CashPurchases.Keys.Any(id=>!LocalNpcPurchaseRules.IsCounter(id)) || characterLimits?.Count>0 || cashPolicies?.Count>0)
            packets.Add((851,LocalCommerceModule.CashLimitsPacket(assets,cashLimits,character:character,characterLimits:characterLimits,policies:cashPolicies,characterPolicies:characterPolicies)));
        if(assets.PersonalCargoCapacity>0)packets.Add((13,CargoPacket(assets,2)));
        if(assets.AccountCargoCapacity>0)packets.Add((13,CargoPacket(assets,12)));
        // Ordinary modules do not acquire an empty event container projection.
        // Fate bootstrap explicitly clears45 even when empty; actual shared
        // rows remain part of every complete gameplay asset synchronization.
        if(assets.Items.Any(row=>row.Location==LocalItemRules.CommonInventoryLocation))packets.Add((13,CommonInventoryPacket(assets)));
        // Preserve the native asset-sync order for ordinary characters. An
        // empty medal container is not a required projection and changes the
        // confirmation barrier seen by clients; medal changes are projected
        // explicitly by move, reward, and commerce handlers below.
        if(assets.Items.Any(row=>row.Location==LocalMedalInventory.Location))
            packets.Add((13,MedalPacket(assets)));
        // Native N13 clears the selected container before iterating its rows, including count0.
        // Empty replacements are required when switching from a character with jade.
        packets.Add((13,LocalWeiyangProjection.OddInventory(assets)));
        packets.Add((13,LocalWeiyangProjection.CompassInventory(assets)));
        if(context is not null&&character is not null&&LocalWeiyangProjection.HasWorn(assets))
        {
            packets.Add((2,LocalActorProjection.Mode1(context,LocalEntryModule.View(character),true,assets)));
            packets.AddRange(LocalSpecialAssetsModule.RuneRefresh(character));
        }
        return packets.ToArray();
    }
    public static async ValueTask ProjectGameplayAsync(RouteContext context,ushort sequence,LocalAccountSnapshot account,
        LocalAssetsSnapshot assets,CancellationToken token)
    {
        if(account.Selected is {} selected&&LocalRuneAssetsRules.NeedsBagRepair(selected.Gameplay))
        {
            var repair=await context.Session.SubmitAsync(new LocalSpecialAssetsReadCommand(),token);
            if(repair.Outcome is not LocalSpecialAssetsOutcome {Result:LocalSpecialAssetsStatus.Projected,Assets:{} repaired} projected)
                throw new ProtocolException("Rune inventory page repair did not commit before projection");
            account=projected.Account;assets=repaired;
        }
        LocalAssetsRules.Validate(assets,account);
        var packets=GameplayPackets(assets,context.CashPurchaseLimits,account.Selected,context.CharacterCashPurchaseLimits,context.CashPurchasePolicies,context.CharacterCashPurchasePolicies,context);
        foreach(var packet in packets)await Notice(context,sequence,packet.Opcode,packet.Body,token);
    }
    private static ValueTask Notice(RouteContext context,ushort sequence,ushort opcode,byte[] body,CancellationToken token)
        =>context.SendAsync(PacketCodec.EncodeGame(PacketDirection.ServerToClient,0,opcode,sequence,body),token);
}
