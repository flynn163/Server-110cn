namespace Serve100.Game;

public enum LocalCommercePlacement { None, Town, Dungeon }

public static class LocalDungeonCommerceRules
{
    // Town commerce must not inherit the generic asset-move gate: a Ready run that
    // has no loaded room is still a town-side state after a return or selection,
    // while a Ready run with an initialized room belongs to the dungeon merchant.
    public static LocalCommercePlacement Placement(LocalAccountSnapshot account,LocalDungeonState? run,
        LocalTownRecovery? recovery,LocalChannelTownScene? townScene,LocalChannelState? channel)
    {
        if(account.Selected is null||recovery?.Current(account)==true)return LocalCommercePlacement.None;
        if(townScene is not null)return LocalCommercePlacement.Town;
        if(run is not null&&run.Current(account))
        {
            // The countdown coin is qualified separately by the commerce
            // executor. A dead dungeon character cannot use the town shop.
            if(run.Phase==LocalDungeonPhase.Loading||run.Phase==LocalDungeonPhase.Ready&&run.Death is not null)
                return LocalCommercePlacement.None;
            if(run.Phase==LocalDungeonPhase.Ready&&LoadedRoom(account,run,recovery) is not null)
                return LocalCommercePlacement.Dungeon;
            if(run.Phase is not (LocalDungeonPhase.Ready or LocalDungeonPhase.Selecting or LocalDungeonPhase.Idle))
                return LocalCommercePlacement.None;
        }
        if(account.Phase!=LocalEntryPhase.TownReady)return LocalCommercePlacement.None;
        if(channel is null||channel is {Kind:LocalChannelKind.Town,Ready:true,PendingPlacement:false})
            return LocalCommercePlacement.Town;
        return LocalCommercePlacement.None;
    }
    internal static LocalDungeonRoom? LoadedRoom(LocalAccountSnapshot account,LocalDungeonState? run,LocalTownRecovery? recovery)
    {
        if(account.Selected is not {Gameplay.Initialized:true} character || character.Gameplay.Progression.Hp==0
            || recovery?.Current(account)==true || run is null || !run.Current(account) || run.Phase!=LocalDungeonPhase.Ready
            || run.RunId==Guid.Empty || run.Death is not null || run.Definition is not {} definition
            || string.IsNullOrWhiteSpace(definition.ResourceHash) || run.Room is not {} room || !run.InitializedRooms.Contains((room.X,room.Y)))return null;
        if(run.InCinematicLayer)
            return ClearedBossCinematicLayer(run,definition,room)?room:null;
        return DeclaredOrBossCombatLayer(definition,room)?room:null;
    }
    // Delilah's resource says visible on dungeon clear. Town return coordinates
    // are deliberately retained during a run and cannot prove shop permission.
    public static LocalDungeonRoom? CurrentRoom(LocalAccountSnapshot account,LocalDungeonState? run,LocalTownRecovery? recovery=null)
    {
        if(account.Selected is not {} character || !LocalEntryRules.Owns(account,account.OwnerGuid)
            || recovery?.Current(account)==true || run is null || !run.Current(account)
            || run.Phase!=LocalDungeonPhase.Ready || run.RunId==Guid.Empty || !run.DungeonCleared
            || run.Death is not null || !character.Gameplay.Initialized || character.Gameplay.Progression.Hp==0
            || run.Definition is not {} definition || LocalOculusCommerceRules.IsDungeon(run) || string.IsNullOrWhiteSpace(definition.ResourceHash)
            || run.Room is not {} room || !run.InitializedRooms.Contains((room.X,room.Y))
            || !run.ClearedRooms.Contains((room.X,room.Y)))return null;
        if(run.InCinematicLayer && !ClearedBossCinematicLayer(run,definition,room))return null;
        if(!DeclaredOrBossCombatLayer(definition,room) || !LocalDungeonCombatRules.RoomCleared(run,room))return null;
        return room;
    }
    // 遗忘之地三家杂货商按商店文件里的 [NPC] 绑定。客户端确认框有时只带回商店号。
    public const uint LostLandDungeonId = 4000;
    public static uint LostLandShopNpc(uint shop) => shop switch
    {
        1005 => 1051,
        1006 => 1054,
        1007 => 1052,
        _ => 0
    };
    internal static bool IsLostLandMaterialShop(uint npc, uint shop)
        => npc != 0 && LostLandShopNpc(shop) == npc;
    internal static LocalCommerceCommand BindLostLandShop(LocalCommerceCommand command, bool requireMatchingNpc = true)
    {
        switch(command)
        {
            case LocalNpcBuyCommand buy when LostLandShopNpc(buy.Shop) is uint npc && npc != 0 && buy.Npc != npc:
                if (requireMatchingNpc && buy.Npc != 0)
                    throw new InvalidDataException("Lost Land buyer specified a different merchant");
                return buy with { Npc = npc };
            case LocalSellCommand sale when LostLandShopNpc(sale.Shop) is uint npc && npc != 0 && sale.Npc != npc:
                if (requireMatchingNpc && sale.Npc != 0)
                    throw new InvalidDataException("Lost Land seller specified a different merchant");
                return sale with { Npc = npc };
            default:
                return command;
        }
    }
    // 这三家店摆在尚未通关的房间里。只认当前已加载、已清空、并且地图上放了该 NPC 的房间。
    internal static LocalDungeonRoom? PlacedShopRoom(LocalAccountSnapshot account, LocalDungeonState? run, LocalTownRecovery? recovery, uint npc)
    {
        if(npc is not (1051 or 1052 or 1054) || run?.Definition is not { Id: LostLandDungeonId }
            || LoadedRoom(account, run, recovery) is not { } room || !room.NpcTemplates.Contains(npc))
            return null;
        return LocalDungeonCombatRules.RoomCleared(run, room) ? room : null;
    }
    private static bool DeclaredOrBossCombatLayer(LocalDungeonDefinition definition,LocalDungeonRoom room)
    {
        var declared=LocalDungeonNavigation.OrderedRooms(definition).SingleOrDefault(r=>r.X==room.X && r.Y==room.Y);
        if(declared==room)return true;
        return declared is not null && room.X==definition.BossX && room.Y==definition.BossY
            && declared.CinematicLayer==room;
    }
    private static bool ClearedBossCinematicLayer(LocalDungeonState run,LocalDungeonDefinition definition,LocalDungeonRoom room)
    {
        var declared=LocalDungeonNavigation.OrderedRooms(definition).SingleOrDefault(r=>r.X==room.X && r.Y==room.Y);
        return run.DungeonCleared && !LocalOculusCommerceRules.IsDungeon(run)
            && declared==room && room.X==definition.BossX && room.Y==definition.BossY
            && room.CinematicLayer is {} layer && layer.X==room.X && layer.Y==room.Y && run.Scene==layer
            && run.InitializedLayers.Contains((room.X,room.Y)) && run.ClearedRooms.Contains((room.X,room.Y))
            && LocalDungeonCombatRules.RoomCleared(run,room);
    }
}
