using Serve100.Protocol;
using Serve100.Game;

namespace Serve100.Host;

/// <summary>Connection identity shared by CHANNELINFO and all local actor modes.</summary>
public static class LocalActorProjection
{
    internal static Func<LocalAccountSnapshot?, LocalCharacter, LocalAssetsSnapshot?, uint>? Client110FameResolver;
    internal static Func<string, IReadOnlyList<ushort>, CancellationToken, Task<IReadOnlyDictionary<ushort, uint>>>? Client110RosterWeaponSkinsResolver;
    internal static Func<ILocalClient110GrowthCatalog?>? Client110GrowthCatalogResolver;
    internal static Func<ILocalPetHatchCatalog?>? Client110PetHatchCatalogResolver;
    internal static Client110AccountFlagCatalog? Client110FlagCatalog;
    internal static Func<LocalAccountSnapshot, LocalActiveCollectBoxView?>? Client110ActiveCollectBoxResolver;

    private static bool ResolveClient110BlackDiamond(
        RouteContext recipient,
        SessionSnapshot subject,
        LocalAccountSnapshot account,
        LocalCharacterView character)
    {
        if (!recipient.Client110Bridge)
            return character.BlackDiamond;
        bool duel = LocalSkillBuilds.IsDuel(subject.Get<LocalChannelState>());
        if (duel)
            return false;
        return character.BlackDiamond
            || LocalPremiumRules.IsBlackDiamondActive(account.Premium, DateTimeOffset.UtcNow);
    }

    internal static (uint PocketGold, ushort AvatarCount, ushort CreatureCount) ComputeClient110PocketCounts(
        LocalAccountSnapshot? account,
        LocalCharacter character,
        LocalAssetsSnapshot? assets,
        ILocalPetHatchCatalog? petHatches,
        long nowSec)
    {
        long totalGold = Math.Max(0L, assets?.Gold ?? 0L)
            + Math.Max(0L, assets?.AccountCargoGold ?? account?.AccountCargoGold ?? 0L);
        uint pocketGold = totalGold >= int.MaxValue ? (uint)int.MaxValue : (uint)totalGold;

        int avatars = 0;
        int creatures = 0;
        foreach (var row in character.Gameplay.SpecialAssets.Items)
        {
            if (LocalFixedExpirationPolicy.IsExpired(row, nowSec))
                continue;

            if (row.Avatar is not null && row.Location is 1 or 3)
            {
                avatars++;
            }
            else if (row.Pet is not null)
            {
                // 对齐 DNF.exe 0x144628850 (GetMyCreatureCountInMyPocket)：
                // 穿戴槽 26 / 皮肤槽 33 直接计入；宠物栏 list=7 仅统计已孵化宠物（排除宠物蛋）。
                if (row.Location == 3 && row.Slot is 26 or 33)
                {
                    creatures++;
                }
                else if (row.Location == 7 && (petHatches is null || petHatches.Get(row.Template.TemplateId) is null))
                {
                    creatures++;
                }
            }
        }

        return (
            pocketGold,
            (ushort)Math.Clamp(avatars, 0, short.MaxValue),
            (ushort)Math.Clamp(creatures, 0, short.MaxValue));
    }

    internal static uint ResolveClient110Fame(LocalAccountSnapshot? account, LocalCharacter character, LocalAssetsSnapshot? assets = null)
    {
        if (Client110FameResolver is { } resolver)
            return resolver(account, character, assets);
        long fallback = LocalFarmingDungeonRules.Fame(character);
        return fallback <= 0 ? 0u : fallback > int.MaxValue ? int.MaxValue : (uint)fallback;
    }

    internal static LocalEquipmentSpecificityView ResolveClient110EquipmentSpecificity(
        LocalCharacter character,
        LocalAssetsSnapshot? assets = null)
    {
        var catalog = Client110GrowthCatalogResolver?.Invoke();
        var snap = LocalEquipmentSpecificityRules.BuildSnapshot(character, assets, catalog);
        return new LocalEquipmentSpecificityView(
            snap.TotalOptionLevel,
            snap.Category,
            snap.SelectedCount,
            snap.Slot0,
            snap.Slot1,
            snap.Slot2,
            snap.Slot3,
            snap.Slot4,
            snap.Slot5);
    }

    public static byte Channel(RouteContext context)
    {
        if(!LocalChannelCatalog.IsTownChannel(context.ChannelId)
            &&context.ChannelId is not (LocalChannelCatalog.FreeDuelId
            or LocalChannelCatalog.RankedDuelId or LocalChannelCatalog.OculusId or LocalChannelCatalog.SirocoGuideId or LocalChannelCatalog.OzmaGuideId)
            &&Serve100.Game.LocalSpecialChannelRules.Find(context.ChannelId) is null)
            throw new ProtocolException("No native local actor identity for channel");
        return checked((byte)context.ChannelId);
    }
    private static LocalCharacterView Bind(RouteContext context,LocalCharacterView character)
        =>character with {ServerGroup=context.Client110Bridge?(byte)Client110ChannelDirectoryPackets.DefaultServerGroup:(byte)0,Channel=context.NativeChannelInformation?Channel(context):(byte)0};
    public static byte[] Mode0(RouteContext context,LocalCharacterView character)
        =>Mode0(context,context.Session.Snapshot,character);
    public static byte[] Mode0(RouteContext recipient,SessionSnapshot subject,LocalCharacterView character)
        {
        var account=subject.Get<LocalAccountSnapshot>();
        if(account?.Selected?.Id==character.Id)
        {
            var bonuses=account.MarriageBonuses;
            var skinSnap=recipient.Client110Bridge?subject.Get<Client110SkinStorageSnapshot>():null;
            bool hasSkin=skinSnap is not null&&skinSnap.CharacterId==character.Id;
            uint partyFrame=hasSkin&&skinSnap!.Character.PartyFrame!=Client110SkinStorageRules.DefaultPartyFrame
                ?skinSnap.Character.PartyFrame:character.PartyFrameId;
            uint partyRequestFrame=hasSkin&&skinSnap!.Character.PartyRequestFrame!=Client110SkinStorageRules.DefaultRequestFrame
                ?skinSnap.Character.PartyRequestFrame:character.PartyRequestFrameId;
            uint characterInfoBg=hasSkin&&skinSnap!.Character.CharacterInfoBg!=Client110SkinStorageRules.DefaultCharacterInfoBg
                ?skinSnap.Character.CharacterInfoBg:character.CharacterInfoBgId;
            uint partyListFrame=hasSkin&&skinSnap!.Character.PartyListFrame!=Client110SkinStorageRules.DefaultPartyListFrame
                ?skinSnap.Character.PartyListFrame:character.PartyListFrameId;
            uint weaponSkin=hasSkin&&skinSnap!.Character.WeaponSkin!=0
                ?skinSnap.Character.WeaponSkin:character.WeaponSkinId;
            character=character with {AdventureName=account.Adventure.Name,
                MarriageBonuses=bonuses==null?null:new(bonuses.RingLevel,bonuses.RoomScore),
                Fame=recipient.Client110Bridge&&character.Fame==0
                    ?ResolveClient110Fame(account,account.Selected,subject.Get<LocalAssetsSnapshot>())
                    :character.Fame,
                PartyFrameId=partyFrame,
                PartyRequestFrameId=partyRequestFrame,
                CharacterInfoBgId=characterInfoBg,
                PartyListFrameId=partyListFrame,
                WeaponSkinId=weaponSkin,
                BlackDiamond=ResolveClient110BlackDiamond(recipient,subject,account,character)};
        }
        var decorated = Bind(recipient, LocalUniqueAvatarActionModule.Decorate(recipient,subject,
            LocalDisguiseModule.Decorate(subject, character)));
        return recipient.Client110Bridge
            ? ProjectClient110Mode0(subject, decorated)
            : LocalEntryPackets.Mode0(decorated, recipient.NativeTownProfile140);
    }
    public static byte[] Mode1(RouteContext context,LocalCharacterView character,bool full=false,LocalAssetsSnapshot? assets=null)
        =>context.Client110Bridge
            ?Client110EntryPackets.Mode1(Bind(context,WithActorDetails(context,character,assets)))
            :LocalEntryPackets.Mode1(Bind(context,WithActorDetails(context,character,assets)),full);
    internal static byte[] TownMode1(RouteContext recipient,SessionSnapshot subject,Guid owner,LocalCharacterView character)
        =>recipient.Client110Bridge
            ?Client110EntryPackets.Mode1(Bind(recipient,WithActorDetails(subject,owner,character)))
            :LocalEntryPackets.Mode1(Bind(recipient,WithActorDetails(subject,owner,character)),full:true);
    internal static byte[] Client110Mode0(RouteContext recipient,SessionSnapshot subject,LocalCharacterView character,byte? channelOverride=null)
    {
        var decorated=DecorateClient110Actor(recipient,subject,character,includeDetails:false,owner:Guid.Empty,channelOverride);
        return ProjectClient110Mode0(subject, decorated);
    }
    private static byte[] ProjectClient110Mode0(SessionSnapshot subject, LocalCharacterView actor)
    {
        var account = subject.Get<LocalAccountSnapshot>();
        return account?.Selected?.Id == actor.Id
            ? Client110EntryPackets.Mode0(actor, account.Client110GameOptions.AsSpan(),
                Client110AccountFlagModule.ResolveView(account.Adventure, Client110FlagCatalog))
            : Client110EntryPackets.Mode0(actor);
    }
    internal static byte[] Client110Mode3(RouteContext recipient,SessionSnapshot subject,Guid owner,LocalCharacterView character,byte? channelOverride=null)
    {
        var decorated=DecorateClient110Actor(recipient,subject,character,includeDetails:true,owner:owner,channelOverride);
        return ProjectClient110Mode3(subject, owner, decorated);
    }
    private static byte[] ProjectClient110Mode3(SessionSnapshot subject, Guid owner, LocalCharacterView actor)
    {
        var account = subject.Get<LocalAccountSnapshot>();
        var activeBox = account?.Selected?.Id == actor.Id && account.OwnerGuid == owner
            ? Client110ActiveCollectBoxResolver?.Invoke(account)
            : null;
        return Client110EntryPackets.Mode3(actor, activeBox);
    }
    private static LocalCharacterView DecorateClient110Actor(
        RouteContext recipient,
        SessionSnapshot subject,
        LocalCharacterView character,
        bool includeDetails,
        Guid owner,
        byte? channelOverride)
    {
        var account=subject.Get<LocalAccountSnapshot>();
        if(account?.Selected?.Id==character.Id)
        {
            var bonuses=account.MarriageBonuses;
            var skinSnap=subject.Get<Client110SkinStorageSnapshot>();
            bool hasSkin=skinSnap is not null&&skinSnap.CharacterId==character.Id;
            uint partyFrame=hasSkin&&skinSnap!.Character.PartyFrame!=Client110SkinStorageRules.DefaultPartyFrame
                ?skinSnap.Character.PartyFrame:character.PartyFrameId;
            uint partyRequestFrame=hasSkin&&skinSnap!.Character.PartyRequestFrame!=Client110SkinStorageRules.DefaultRequestFrame
                ?skinSnap.Character.PartyRequestFrame:character.PartyRequestFrameId;
            uint characterInfoBg=hasSkin&&skinSnap!.Character.CharacterInfoBg!=Client110SkinStorageRules.DefaultCharacterInfoBg
                ?skinSnap.Character.CharacterInfoBg:character.CharacterInfoBgId;
            uint partyListFrame=hasSkin&&skinSnap!.Character.PartyListFrame!=Client110SkinStorageRules.DefaultPartyListFrame
                ?skinSnap.Character.PartyListFrame:character.PartyListFrameId;
            uint weaponSkin=hasSkin&&skinSnap!.Character.WeaponSkin!=0
                ?skinSnap.Character.WeaponSkin:character.WeaponSkinId;
            character=character with
            {
                AdventureName=account.Adventure.Name,
                MarriageBonuses=bonuses==null?null:new(bonuses.RingLevel,bonuses.RoomScore),
                Fame=character.Fame==0
                    ?ResolveClient110Fame(account,account.Selected,subject.Get<LocalAssetsSnapshot>())
                    :character.Fame,
                PartyFrameId=partyFrame,
                PartyRequestFrameId=partyRequestFrame,
                CharacterInfoBgId=characterInfoBg,
                PartyListFrameId=partyListFrame,
                WeaponSkinId=weaponSkin,
                BlackDiamond=ResolveClient110BlackDiamond(recipient,subject,account,character)
            };
        }
        var baseView=includeDetails?WithActorDetails(subject,owner,character):character;
        byte channel=channelOverride??(recipient.ChannelId is >=0 and <=byte.MaxValue?(byte)recipient.ChannelId:(byte)0);
        return LocalUniqueAvatarActionModule.Decorate(recipient,subject,LocalDisguiseModule.Decorate(subject,baseView)) with
        {
            ServerGroup=(byte)Client110ChannelDirectoryPackets.DefaultServerGroup,
            Channel=channel
        };
    }
    internal static byte[] Client110PeerMode1(RouteContext recipient,SessionSnapshot subject,Guid owner,LocalCharacterView character)
    {
        byte channel=recipient.ChannelId is >=0 and <=byte.MaxValue?(byte)recipient.ChannelId:(byte)0;
        var decorated=WithActorDetails(subject,owner,character) with
        {
            ServerGroup=(byte)Client110ChannelDirectoryPackets.DefaultServerGroup,
            Channel=channel
        };
        return Client110EntryPackets.Mode1(decorated);
    }
    public static byte[] Mode3(RouteContext context,LocalCharacterView character)
        =>Mode3(context,context.Session.Snapshot,context.Session.Id,character);
    public static byte[] Mode3(RouteContext recipient,SessionSnapshot subject,Guid owner,LocalCharacterView character)
        =>recipient.Client110Bridge
            ?ProjectClient110Mode3(subject,owner,Bind(recipient,WithActorDetails(subject,owner,character)))
            :LocalEntryPackets.Mode3(Bind(recipient,WithActorDetails(subject,owner,character)));
    private static LocalCharacterView WithActorDetails(RouteContext context,LocalCharacterView character,LocalAssetsSnapshot? assets=null)
        =>WithActorDetails(context.Session.Snapshot,context.Session.Id,character,assets);
    private static LocalCharacterView WithActorDetails(SessionSnapshot snapshot,Guid owner,LocalCharacterView character,LocalAssetsSnapshot? assets=null)
    {
        var account=snapshot.Get<LocalAccountSnapshot>();assets??=snapshot.Get<LocalAssetsSnapshot>();
        // Progress-only writes may advance character.Revision without changing
        // the published inventory. Bind its committed rows by their actual owner,
        // epoch and selected character, rather than clearing jade on a stat update.
        if(account?.Selected?.Id!=character.Id||account.OwnerGuid!=owner)return character;
        if(account.AdventureEconomy!=null)character=character with {AdventureLevel=checked((uint)account.Adventure.Level)};
        var currentAssets=assets is not null&&assets.Owner==owner&&assets.Epoch==account.Epoch&&assets.CharacterId==character.Id
            ?assets:null;
        if(character.Fame==0)
            character=character with {Fame=ResolveClient110Fame(account,account.Selected,currentAssets)};
        var (pocketGold, pocketAvatars, pocketCreatures) = ComputeClient110PocketCounts(
            account,
            account.Selected,
            currentAssets,
            Client110PetHatchCatalogResolver?.Invoke(),
            DateTimeOffset.UtcNow.ToUnixTimeSeconds());
        character=character with
        {
            EquipmentSpecificity=ResolveClient110EquipmentSpecificity(account.Selected,currentAssets),
            PocketGold=pocketGold,
            PocketAvatarCount=pocketAvatars,
            PocketCreatureCount=pocketCreatures,
            CrystalContractSelection=LocalPremiumRules.Remaining(account.Premium,LocalPremiumRules.Crystal,DateTimeOffset.UtcNow)>0
                ?account.Selected.Gameplay.CrystalContractSelection
                :byte.MaxValue
        };
        return currentAssets is not null
            ?LocalWeiyangProjection.Decorate(character,currentAssets):character;
    }
    public static byte[] ActorDisplayRemove(RouteContext context,LocalCharacterView character,bool nativePartyNotices)
        =>LocalEntryPackets.ActorDisplayRemove(Bind(context,character),nativePartyNotices,allowClient110:context.Client110Bridge);
    public static byte[] ActorDisplayAdd(RouteContext context,LocalCharacterView character,bool nativePartyNotices)
        =>LocalEntryPackets.ActorDisplayAdd(Bind(context,character),nativePartyNotices,allowClient110:context.Client110Bridge);
}
