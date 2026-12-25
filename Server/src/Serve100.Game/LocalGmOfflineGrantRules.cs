using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Serve100.Game;

/// <summary>Frozen asset mutation for an authorized GM delivery.</summary>
public sealed record LocalGmOfflineGrantPlan(LocalCharacter Character, LocalAssetsSnapshot Assets);

public static class LocalGmOfflineGrantRules
{
    private static void RequireTarget(LocalAccountSnapshot account, ushort character)
    {
        if(account.OwnerGuid!=Guid.Empty||account.Phase!=LocalEntryPhase.Exited
            ||account.Selected is not {Gameplay.Initialized:true} selected||selected.Id!=character)
            throw new InvalidDataException("Offline delivery requires an initialized character and no account owner");
    }

    public static void ValidateWalletIntent(LocalGmWalletGrantCommand command)
    {
        if(!LocalAccountIdentity.IsValid(command.Account)||!LocalGmWalletExecution.Targets(command.OperationId,command.Character)
            ||command.CeraAmount is <0 or >int.MaxValue||command.GoldAmount is <0 or >int.MaxValue
            ||command.CeraAmount==0&&command.GoldAmount==0||!ValidReason(command.Reason))
            throw new InvalidDataException("Invalid bounded wallet intent or character-bound operation identity");
    }
    public const string GoldOnlyResourceHash = "0000000000000000000000000000000000000000000000000000000000000000";

    public static void ValidateMailIntent(LocalGmMailGrantCommand command,LocalItemTemplate? template,LocalGmWeiyangMailRules? weiyang=null)
    {
        if(!LocalAccountIdentity.IsValid(command.Account)||command.Character==0||command.OperationId==Guid.Empty
            ||!ValidReason(command.Reason))
            throw new InvalidDataException("Invalid bounded GM mail intent or frozen PVF template");
        if(command.Sender is {} sender&&(string.IsNullOrWhiteSpace(sender)||sender.Length>24||sender.Any(char.IsControl)))
            throw new InvalidDataException("Invalid GM mail sender");
        if(command.Title is {} title&&(string.IsNullOrWhiteSpace(title)||title.Length>120||title.Any(char.IsControl)))
            throw new InvalidDataException("Invalid GM mail title");
        if(command.Body is {} body&&(body.Length>400||body.Any(c=>char.IsControl(c)&&c is not ('\n' or '\r'))))
            throw new InvalidDataException("Invalid GM mail body");
        if(command.QualityPercent>100||command.Reinforcement>31||command.Forge>8||command.AmplificationType>4
            ||(command.AmplificationType==0?command.AmplificationValue!=0:command.AmplificationValue==0))
            throw new InvalidDataException("Invalid GM equipment craft or quality attributes");
        if(command.IsGoldOnly)
        {
            if(template is not null||command.Weiyang is not null||command.CustomEpic is not null||command.QualityPercent!=0||command.HasEquipmentCraft||command.HasGraduationFinish)
                throw new InvalidDataException("Gold-only GM mail cannot carry item template or craft attributes");
            return;
        }
        if(command.TemplateId==0||command.Count is 0 or >1_000_000||template is null
            ||template.TemplateId!=command.TemplateId||!LocalItemRules.ValidTemplate(template))
            throw new InvalidDataException("Invalid bounded GM mail intent or frozen PVF template");
        if(command.Weiyang is not null)
        {
            if(command.QualityPercent!=0||command.HasEquipmentCraft||command.CustomEpic is not null||command.HasGraduationFinish)
                throw new InvalidDataException("Custom odd mail cannot carry ordinary equipment craft attributes");
            var rules=weiyang??throw new InvalidDataException("Custom odd mail resources are not ready");
            rules.Validate(command);
            if(template!=rules.Template(command.TemplateId))throw new InvalidDataException("Custom odd mail template differs from its resource owner");
        }
        else
        {
            if(LocalWeiyangAssetRules.IsWeiyang(template)||command.Count>template.StackLimit
                ||template.Kind!=LocalItemKind.Stackable&&command.Count!=1)
                throw new InvalidDataException("Mail quantity exceeds the PVF template limit or requires explicit custom odd attributes");
            if(template.Kind==LocalItemKind.Stackable&&(command.QualityPercent!=0||command.HasEquipmentCraft))
                throw new InvalidDataException("Stackable items cannot carry equipment quality, reinforcement, forge or amplification");
            if(command.Forge>0&&template.Kind!=LocalItemKind.Weapon)
                throw new InvalidDataException("Forge level is only valid for weapon templates");
        }
        if(command.Enchantment!=0&&template.Kind is not (LocalItemKind.Weapon or LocalItemKind.Equipment))
            throw new InvalidDataException("Enchantment requires a weapon or equipment template");
        if(command.EnchantUpgrade!=0&&(command.Enchantment==0||command.EnchantUpgrade>2))
            throw new InvalidDataException("Enchant upgrade requires an enchant card and stage 0..2");
        if(command.Amalgamation is {} fusion)
        {
            if(template.Kind is not (LocalItemKind.Weapon or LocalItemKind.Equipment)
                ||fusion.SourceTemplateId is 0 or >int.MaxValue||fusion.SourceTemplateId==template.TemplateId)
                throw new InvalidDataException("Invalid GM equipment amalgamation source or target");
            if(fusion.Group is not (5 or 6 or 7 or 8 or 15 or 16 or 18))
                throw new InvalidDataException("Unsupported GM equipment amalgamation group");
            if(fusion.Group==7)
            {
                if(template.Kind!=LocalItemKind.Weapon||fusion.Option0==0||fusion.Option1==0)
                    throw new InvalidDataException("Bakal weapon amalgamation requires a weapon and two ability options");
            }
            else if((fusion.Option0|fusion.Option1|fusion.Option2)!=0)
                throw new InvalidDataException("Equipment amalgamation group carries unrelated weapon ability options");
        }
        if(!command.Emblems.IsDefaultOrEmpty)
        {
            if(template.Kind!=LocalItemKind.Equipment||command.Emblems.Length is <1 or >2
                ||command.Emblems.Any(id=>id==0||id>int.MaxValue))
                throw new InvalidDataException("Invalid GM equipment emblem sockets");
        }
        if(command.CustomEpic is {} customEpic)
        {
            if(template is null||template.Kind is not (LocalItemKind.Weapon or LocalItemKind.Equipment))
                throw new InvalidDataException("Custom epic options require a weapon or equipment template");
            bool growthOnly = customEpic.Option0==0&&customEpic.Option1==0&&customEpic.Option2==0&&customEpic.Option3==0;
            if(customEpic.GrowthLevel is <1 or >80||customEpic.OptionExp==0||customEpic.OptionExp>1_000_000_000
                ||(!growthOnly&&(customEpic.Option0==0||customEpic.Option1==0||customEpic.Option2==0||customEpic.Option3==0)))
                throw new InvalidDataException("Invalid custom epic options or growth level");
            if(!growthOnly&&new HashSet<ushort>{customEpic.Option0,customEpic.Option1,customEpic.Option2,customEpic.Option3}.Count!=4)
                throw new InvalidDataException("Custom epic options must be four distinct option IDs");
        }
    }
    public static void ValidateSpecialMailIntent(LocalGmMailGrantCommand command,LocalGiftSpecialProduct special)
    {
        var kind=special.Template.Kind;
        bool rune=kind is LocalSpecialItemKind.RuneStone or LocalSpecialItemKind.RuneTotem;
        bool cosmetic=kind is LocalSpecialItemKind.Avatar or LocalSpecialItemKind.Pet or LocalSpecialItemKind.PetArtifact;
        if(!LocalAccountIdentity.IsValid(command.Account)||command.Character==0||command.OperationId==Guid.Empty
            ||command.TemplateId==0||command.Weiyang is not null||command.CustomEpic is not null||command.Gold!=0||command.QualityPercent!=0||command.HasEquipmentCraft||command.AmplificationValue!=0||command.Forge!=0
            ||!ValidReason(command.Reason)
            ||special.Template.TemplateId!=command.TemplateId||!LocalSpecialAssetsRules.ValidTemplate(special.Template)
            ||!rune&&!cosmetic
            ||special.ResourcePeriod!=0)
            throw new InvalidDataException("Invalid bounded GM special direct grant intent");
        var bag=LocalSpecialAssetsRules.Bag(kind);
        int limit=Math.Min(255,bag.Last-bag.First+1);
        if(command.Count==0||command.Count>limit)
            throw new InvalidDataException("Special item quantity exceeds its native category capacity");
        if(rune)
        {
            if(command.Enchantment!=0||command.EnchantUpgrade!=0||!command.Emblems.IsDefaultOrEmpty)
                throw new InvalidDataException("Rune or talisman direct grant cannot carry enchant or emblem attributes");
            return;
        }
        // 装扮/宠物/宠物装备：装扮可携带已镶嵌徽章（数量须等于初始孔数），宠物可携带附魔卡片，
        // 宠物装备/武器装扮/无孔装扮不得携带多余属性；每封邮件仅发放一件带属性的特殊资产。
        if(!command.Emblems.IsDefaultOrEmpty)
        {
            int sockets=special.Template.Kind==LocalSpecialItemKind.Avatar?special.Template.InitialAvatarSocketCount:0;
            if(sockets<=0||command.Emblems.Length!=sockets||command.Emblems.Any(id=>id==0||id>int.MaxValue)||command.Count!=1)
                throw new InvalidDataException("GM avatar emblem count must equal its native sockets and be sent one at a time");
        }
        if(command.Enchantment!=0||command.EnchantUpgrade!=0)
        {
            if(kind!=LocalSpecialItemKind.Pet||command.Enchantment>int.MaxValue||command.EnchantUpgrade>2||command.Count!=1)
                throw new InvalidDataException("Only a single pet direct grant may carry a pet enchant card");
            if(command.Enchantment==0||command.EnchantUpgrade!=0)
                throw new InvalidDataException("Pet enchant requires a card template and upgrade stage 0");
        }
    }
    private static bool ValidReason(string reason)=>!string.IsNullOrWhiteSpace(reason)&&reason.Length<=256&&!reason.Any(char.IsControl);
    public static string WalletInput(LocalGmWalletGrantCommand command)=>JsonSerializer.Serialize(new LocalGmWalletAuditInput("LocalOperator","AuthorizedWalletGrant/v1",command));
    public static string MailInput(LocalGmMailGrantCommand command,LocalItemTemplate? template,LocalGmWeiyangMailRules? weiyang=null)
    {
        if(command.Weiyang is not null)
            return JsonSerializer.Serialize(new {Source="LocalOperator",Version=LocalGmWeiyangMailRules.Policy,
                command.Account,command.Character,command.TemplateId,command.Count,command.OperationId,command.Reason,command.Weiyang,
                ResourceHash=(weiyang??throw new InvalidDataException("Custom odd mail resources are not ready")).ResourceHash(command)});
        if(command.CustomEpic is not null||command.HasGraduationFinish)
            return JsonSerializer.Serialize(new
            {
                Source="LocalOperator",Version="AuthorizedLocalGmMail/v4",
                command.Account,command.Character,command.TemplateId,command.Count,command.OperationId,command.Reason,
                command.Sender,command.Title,command.Body,command.Gold,command.QualityPercent,
                command.Reinforcement,command.Forge,command.AmplificationType,command.AmplificationValue,
                command.CustomEpic,command.Enchantment,command.EnchantUpgrade,command.Amalgamation,
                Emblems=command.Emblems.IsDefault?[]:command.Emblems,
                ResourceHash=template?.ResourceHash??GoldOnlyResourceHash
            });
        if(!command.HasExtendedOptions&&!command.IsGoldOnly&&template is not null)
            return JsonSerializer.Serialize(new
            {Source="LocalOperator",Version="AuthorizedLocalGmMail/v1",command.Account,command.Character,command.TemplateId,command.Count,
                command.OperationId,command.Reason,ResourceHash=template.ResourceHash});
        return JsonSerializer.Serialize(new
        {
            Source="LocalOperator",Version="AuthorizedLocalGmMail/v2",
            command.Account,command.Character,command.TemplateId,command.Count,command.OperationId,command.Reason,
            command.Sender,command.Title,command.Body,command.Gold,command.QualityPercent,
            command.Reinforcement,command.Forge,command.AmplificationType,command.AmplificationValue,
            ResourceHash=template?.ResourceHash??GoldOnlyResourceHash
        });
    }
    public static string SpecialMailInput(LocalGmMailGrantCommand command,LocalGiftSpecialProduct special)
        =>JsonSerializer.Serialize(new
        {Source="LocalOperator",Version="AuthorizedLocalGmSpecialDirect/v2",command.Account,command.Character,command.TemplateId,command.Count,
            command.OperationId,command.Reason,ResourceHash=special.Template.ResourceHash,Kind=special.Template.Kind,
            command.Enchantment,command.EnchantUpgrade,Emblems=command.Emblems.IsDefault?[]:command.Emblems});

    public static LocalGmOfflineGrantPlan Wallet(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalGmWalletGrantCommand command,Guid authority,long writerGeneration)
    {
        ValidateWalletIntent(command);RequireTarget(account,command.Character);LocalAssetsRules.Validate(before,account);
        if(command.Account!=account.Account||authority==Guid.Empty||writerGeneration<=0)
            throw new InvalidDataException("Offline wallet authority or account differs");
        long cera=checked(before.Cera+command.CeraAmount),gold=checked(before.Gold+command.GoldAmount);
        if(cera>int.MaxValue||gold>int.MaxValue)throw new InvalidDataException("Wallet grant exceeds the native signed limit");
        var result=new LocalGmWalletAuditResult(before.Cera,cera,before.Gold,gold,authority,writerGeneration,
            before.Revision,before.AccountRevision,typeof(LocalGmExecutor).Assembly.ManifestModule.ModuleVersionId);
        var assets=LocalAssetMutations.PlanChange(account,before,[],[],new(Gold:command.GoldAmount,Cera:command.CeraAmount),
            new($"gm-wallet:{command.OperationId:N}",WalletInput(command),JsonSerializer.Serialize(result)),account.Selected!) with {LastMove=before.LastMove};
        return new(account.Selected!,assets);
    }

    public static LocalGmOfflineGrantPlan Mail(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalGmMailGrantCommand command,LocalItemTemplate? template,DateTimeOffset now,LocalGmWeiyangMailRules? weiyang=null)
    {
        RequireTarget(account,command.Character);
        return PlanMail(account,before,command,template,now,weiyang);
    }

    public static LocalGmOfflineGrantPlan MailForOwner(LocalAccountSnapshot target,LocalAssetsSnapshot before,
        LocalGmMailGrantCommand command,LocalItemTemplate? template,DateTimeOffset now,Guid owner,LocalGmWeiyangMailRules? weiyang=null)
    {
        if(!LocalEntryRules.Owns(target,owner)||target.Selected is not { Gameplay.Initialized:true } character||character.Id!=command.Character)
            throw new LocalEntryLeaseException();
        return PlanMail(target,before,command,template,now,weiyang);
    }

    public static LocalGmOfflineGrantPlan SpecialMail(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalGmMailGrantCommand command,LocalGiftSpecialProduct special,DateTimeOffset now)
    {
        RequireTarget(account,command.Character);
        return PlanSpecialMail(account,before,command,special,now);
    }

    public static LocalGmOfflineGrantPlan SpecialMailForOwner(LocalAccountSnapshot target,LocalAssetsSnapshot before,
        LocalGmMailGrantCommand command,LocalGiftSpecialProduct special,DateTimeOffset now,Guid owner)
    {
        if(!LocalEntryRules.Owns(target,owner)||target.Selected is not { Gameplay.Initialized:true } character||character.Id!=command.Character)
            throw new LocalEntryLeaseException();
        return PlanSpecialMail(target,before,command,special,now);
    }

    private static LocalGmOfflineGrantPlan PlanSpecialMail(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalGmMailGrantCommand command,LocalGiftSpecialProduct special,DateTimeOffset now)
    {
        ValidateSpecialMailIntent(command,special);
        LocalAssetsRules.Validate(before,account);
        if(command.Account!=account.Account)throw new InvalidDataException("GM mail account differs");
        string key=$"gm-mail:{command.OperationId:N}";
        byte ability=0;
        if(special.Template.Kind==LocalSpecialItemKind.Avatar)
        {
            var legal=special.Abilities.Where(pair=>pair.Key!=255&&(pair.Value&special.Template.UsableJobs)!=0)
                .OrderBy(pair=>pair.Key).Select(pair=>pair.Key).ToArray();
            if(legal.Length==0) throw new InvalidDataException("GM avatar has no legal creation ability");
            ability=legal[0];
        }
        var grants=ImmutableArray.CreateBuilder<LocalSpecialAssetGrant>(checked((int)command.Count));
        for(uint n=0;n<command.Count;n++)
        {
            byte[] seed=SHA256.HashData(Encoding.UTF8.GetBytes($"gm-mail-special:{command.OperationId:N}:{special.Template.ResourceHash}:{n}"));
            uint quality=1+BinaryPrimitives.ReadUInt32LittleEndian(seed)%999_999_997;
            grants.Add(CustomizeSpecialGrant(LocalGiftSpecialRewards.Create(special,ability,now,quality),special,command));
        }
        var character=account.Selected! with {Gameplay=LocalSpecialAssetsRules.PlanGrant(account.Selected.Gameplay,grants.ToImmutable())};
        var result=new LocalGmMailAuditResult(0,command.TemplateId,command.Count,special.Template.ResourceHash);
        return new(character,LocalAssetMutations.PlanChange(account,before,[],[],new(),
            new(key,SpecialMailInput(command,special),JsonSerializer.Serialize(result)),character));
    }

    private static LocalSpecialAssetGrant CustomizeSpecialGrant(LocalSpecialAssetGrant grant,LocalGiftSpecialProduct special,
        LocalGmMailGrantCommand command)
    {
        if(grant.Template.Kind==LocalSpecialItemKind.Avatar && !command.Emblems.IsDefaultOrEmpty)
        {
            if(grant.Avatar is not {} avatar) throw new InvalidDataException("Avatar creation is missing its detail");
            int sockets=special.Template.InitialAvatarSocketCount;
            if(sockets<=0||command.Emblems.Length!=sockets||avatar.Sockets.Length<sockets*6)
                throw new InvalidDataException("GM avatar emblem count differs from its native sockets");
            var layout=avatar.Sockets.ToArray();
            for(int i=0;i<sockets;i++)
            {
                uint emblem=command.Emblems[i];
                if(emblem==0||emblem>int.MaxValue) throw new InvalidDataException("GM avatar emblem identity is invalid");
                BinaryPrimitives.WriteInt32LittleEndian(layout.AsSpan(i*6+2,4),checked((int)emblem));
            }
            grant=grant with {Avatar=avatar with {Sockets=layout.ToImmutableArray()}};
        }
        if(grant.Template.Kind==LocalSpecialItemKind.Pet && command.Enchantment!=0)
        {
            var core=grant.Core153.ToArray();
            BinaryPrimitives.WriteUInt32LittleEndian(core.AsSpan(14,4),command.Enchantment);
            core[18]=command.EnchantUpgrade;
            grant=grant with
            {
                Attributes=grant.Attributes with {Enchantment=command.Enchantment,EnchantUpgradeCount=command.EnchantUpgrade},
                Core153=core.ToImmutableArray()
            };
        }
        return grant;
    }

    public static uint QualitySeedFromPercent(byte percent)
    {
        if(percent>=100)return LocalQualityBoxRules.TopSeed;
        return (uint)Math.Clamp((long)percent*10_000_000L-5_000_000L,1,LocalQualityBoxRules.RandomSeedCount);
    }

    private static LocalGmOfflineGrantPlan PlanMail(LocalAccountSnapshot account,LocalAssetsSnapshot before,
        LocalGmMailGrantCommand command,LocalItemTemplate? template,DateTimeOffset now,LocalGmWeiyangMailRules? weiyang)
    {
        ValidateMailIntent(command,template,weiyang);
        LocalAssetsRules.Validate(before,account);
        if(command.Account!=account.Account)throw new InvalidDataException("GM mail account differs");
        string key=$"gm-mail:{command.OperationId:N}";
        string sender=string.IsNullOrWhiteSpace(command.Sender)?"S7 GM":command.Sender.Trim();
        string title=string.IsNullOrWhiteSpace(command.Title)?"GM 发放":command.Title.Trim();
        string body=string.IsNullOrWhiteSpace(command.Body)?command.Reason:command.Body.Replace("\r\n","\n").Trim();
        ImmutableArray<LocalAssetGrant> attachments;
        bool allowSupportedNew=false;
        if(command.IsGoldOnly)
        {
            attachments=[];
        }
        else if(command.Weiyang is not null)
        {
            attachments=weiyang!.CreateGrants(command);
        }
        else
        {
            byte[] seed=SHA256.HashData(Encoding.UTF8.GetBytes($"gm-mail:{command.OperationId:N}:{command.TemplateId}:{template!.ResourceHash}"));
            uint quality=template.Kind==LocalItemKind.Stackable?0
                :command.QualityPercent>0?QualitySeedFromPercent(command.QualityPercent)
                :1+BinaryPrimitives.ReadUInt32LittleEndian(seed)%999_999_997;
            var grant=template.PvfGiftItem||template.CashPackage||template.CashPackageReward
                ?LocalGiftBoxRules.Grant(template,command.Count,now,quality)
                :new LocalAssetGrant(template,command.Count,new(quality,template.MaximumDurability));
            if(command.HasEquipmentCraft||command.HasGraduationFinish)
            {
                var raw=grant.Raw119.IsDefault?new byte[119]:grant.Raw119.ToArray();
                raw[10]=command.Reinforcement;
                raw[0x57]=command.Forge;
                raw[19]=command.AmplificationType;
                BinaryPrimitives.WriteUInt16LittleEndian(raw.AsSpan(20,2),command.AmplificationValue);
                if(command.HasGraduationFinish)
                {
                    if(command.Enchantment!=0)
                    {
                        BinaryPrimitives.WriteUInt32LittleEndian(raw.AsSpan(14,4),command.Enchantment);
                        raw[18]=command.EnchantUpgrade;
                    }
                    if(command.Amalgamation is {} fusion)
                    {
                        raw.AsSpan(0x72,5).Clear();
                        if(fusion.Group==7)
                        {
                            raw[0x72]=fusion.Option0;
                            raw[0x73]=fusion.Option1;
                            raw[0x74]=fusion.Option2;
                        }
                    }
                    if(!command.Emblems.IsDefaultOrEmpty)
                    {
                        raw.AsSpan(60,9).Clear();
                        raw[60]=checked((byte)command.Emblems.Length);
                        for(int i=0;i<command.Emblems.Length;i++)
                            BinaryPrimitives.WriteInt32LittleEndian(raw.AsSpan(61+i*4,4),checked((int)command.Emblems[i]));
                    }
                }
                grant=grant with
                {
                    Attributes=grant.Attributes with
                    {
                        Reinforcement=command.Reinforcement,
                        Forge=command.Forge,
                        AmplificationType=command.AmplificationType,
                        AmplificationValue=command.AmplificationValue,
                        Enchantment=command.Enchantment,
                        EnchantUpgradeCount=command.EnchantUpgrade,
                        Amalgamation=command.Amalgamation is {} applied
                            ?new LocalAmalgamationState(applied.SourceTemplateId){Group=applied.Group}:null,
                        BanTransportStone=command.Amalgamation is not null||grant.Attributes.BanTransportStone
                    },
                    Raw119=ImmutableArray.Create(raw)
                };
                allowSupportedNew=true;
            }
            if(command.CustomEpic is {} customEpic)
            {
                grant=grant with
                {
                    Attributes=grant.Attributes with
                    {
                        Epic110Options=new LocalEpic110OptionState(customEpic.OptionExp,customEpic.Option0,
                            customEpic.Option1,customEpic.Option2,customEpic.Option3)
                    }
                };
                allowSupportedNew=true;
            }
            attachments=[grant];
        }
        var delivery=LocalMailboxRules.Deliver(command.Character,account.Selected!.Gameplay.Mailbox,key,
            new(sender,title,body,command.Gold,attachments),checked((uint)now.ToUnixTimeSeconds()),allowSupportedNew:allowSupportedNew);
        var character=account.Selected with {Gameplay=account.Selected.Gameplay with {Mailbox=delivery.Next}};
        var result=new LocalGmMailAuditResult(delivery.MailId,command.TemplateId,command.Count,
            command.Weiyang is not null?weiyang!.ResourceHash(command):template?.ResourceHash??GoldOnlyResourceHash)
            {Gold=command.Gold};
        return new(character,LocalAssetMutations.PlanChange(account,before,[],[],new(),
            new(key,MailInput(command,template,weiyang),JsonSerializer.Serialize(result)),character));
    }

    public static LocalRewardReceipt? WalletReceipt(LocalAssetsSnapshot assets,LocalGmWalletGrantCommand command)
    {
        string key=$"gm-wallet:{command.OperationId:N}";
        if(!assets.Receipts.TryGetValue(key,out var receipt))return null;
        RequireReceipt(assets,receipt,key,WalletInput(command));
        var result=JsonSerializer.Deserialize<LocalGmWalletAuditResult>(receipt.Result)??throw new InvalidDataException("Wallet result is absent");
        if(result.CeraBefore is <0 or >int.MaxValue||result.CeraAfter is <0 or >int.MaxValue
            ||result.GoldBefore is <0 or >int.MaxValue||result.GoldAfter is <0 or >int.MaxValue
            ||checked(result.CeraBefore+command.CeraAmount)!=result.CeraAfter||checked(result.GoldBefore+command.GoldAmount)!=result.GoldAfter
            ||result.Owner==Guid.Empty||result.Epoch<=0||result.CharacterRevision<0||result.AccountRevision<0
            ||result.ExecutorBuild==Guid.Empty||receipt.Revision!=checked(result.CharacterRevision+1)
            ||receipt.Result!=JsonSerializer.Serialize(result))throw new InvalidDataException("Wallet receipt has an invalid committed result");
        return receipt;
    }
    public static LocalRewardReceipt? MailReceipt(LocalAssetsSnapshot assets,LocalGmMailGrantCommand command,LocalItemTemplate? template,
        LocalGmWeiyangMailRules? weiyang=null)
    {
        string key=$"gm-mail:{command.OperationId:N}";
        if(!assets.Receipts.TryGetValue(key,out var receipt))return null;
        RequireReceipt(assets,receipt,key,MailInput(command,template,weiyang));
        var result=JsonSerializer.Deserialize<LocalGmMailAuditResult>(receipt.Result)??throw new InvalidDataException("GM mail result is absent");
        string expectedHash=command.Weiyang is not null?weiyang!.ResourceHash(command):template?.ResourceHash??GoldOnlyResourceHash;
        if(result.MailId<=0||result.TemplateId!=command.TemplateId||result.Count!=command.Count||result.Gold!=command.Gold
            ||result.ResourceHash!=expectedHash
            ||receipt.Result!=JsonSerializer.Serialize(result))throw new InvalidDataException("GM mail receipt has an invalid committed result");
        return receipt;
    }
    public static LocalRewardReceipt? SpecialMailReceipt(LocalAssetsSnapshot assets,LocalGmMailGrantCommand command,LocalGiftSpecialProduct special)
    {
        string key=$"gm-mail:{command.OperationId:N}";
        if(!assets.Receipts.TryGetValue(key,out var receipt))return null;
        RequireReceipt(assets,receipt,key,SpecialMailInput(command,special));
        var result=JsonSerializer.Deserialize<LocalGmMailAuditResult>(receipt.Result)??throw new InvalidDataException("GM special direct result is absent");
        if(result.MailId!=0||result.TemplateId!=command.TemplateId||result.Count!=command.Count
            ||result.ResourceHash!=special.Template.ResourceHash
            ||receipt.Result!=JsonSerializer.Serialize(result))throw new InvalidDataException("GM special direct receipt has an invalid committed result");
        return receipt;
    }
    private static void RequireReceipt(LocalAssetsSnapshot assets,LocalRewardReceipt receipt,string key,string input)
    {
        if(receipt.Key!=key||receipt.Input!=input||receipt.Revision<=0||receipt.Revision>assets.Revision
            ||receipt.Grants.IsDefault||!receipt.Grants.IsEmpty)
            throw new InvalidDataException("GM operation conflicts with its committed intent");
    }
}
