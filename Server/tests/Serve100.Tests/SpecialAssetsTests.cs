using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Host;
using Serve100.Infrastructure.Resources;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class SpecialAssetsTests
{
    private static readonly string Hash=new('A',64);
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Special native avatar suffix creature serial and artifact vector",Packets);
        yield return("Special full instance container swap wearer expiry lock and detail conservation",Moves);
        yield return("Pet default nickname projection clears duplicate title and preserves custom saved names",PetNames);
        yield return("Pet nickname resource catalog requires exact frozen hash creature kind and bounded default name",PetNameResources);

        yield return("Pet skin slot33 unlock movement swap removal and complete detail conservation",PetSkinMoves);
        yield return("Special explicit PVF subtype mapping and bounded ordinary creation",Templates);
        yield return("Actor native Mode1 actual two skill trees and independent pet endpoint",Actor);
        yield return("Avatar native lifetime replaces quality in bag worn and actor without mutating stored identity",AvatarLifetime);
        yield return("Permanent pet artifact native period projection preserves saved quality and deadlines",ArtifactLifetime);
        yield return("Aura skin slot11 normal aura source unlock swap rejection and complete identity preservation",AuraMoves);
        yield return("Special asset validation and materialization fast paths reject duplicate slots and preserve transition checks",ValidationFastPaths);
    }
    internal static LocalSpecialTemplate Template(LocalSpecialItemKind kind,ushort slot=0,uint id=100)=>new(id,kind,kind==LocalSpecialItemKind.Pet?(ushort)26:kind==LocalSpecialItemKind.PetArtifact?(ushort)27:slot,
        kind==LocalSpecialItemKind.Pet?(ushort)0:(ushort)45,1,ushort.MaxValue,Hash);
    internal static LocalSpecialAsset Asset(LocalSpecialItemKind kind,ushort bagSlot=0,uint id=100)=>new(Guid.NewGuid(),Template(kind,id:id),kind==LocalSpecialItemKind.Avatar?(byte)1:(byte)7,
        kind==LocalSpecialItemKind.Avatar?bagSlot:kind==LocalSpecialItemKind.Pet?(ushort)100:(ushort)160,new(kind==LocalSpecialItemKind.Pet?0u:1234567u,kind==LocalSpecialItemKind.Pet?(ushort)0:(ushort)37),new byte[153].ToImmutableArray(),
        Avatar:kind==LocalSpecialItemKind.Avatar?new(Guid.NewGuid(),[1,2,3],[4,5],7):null,
        Pet:kind==LocalSpecialItemKind.Pet?new(Guid.NewGuid(),123,"PET",5,90,80,1234,1,2,3,1):null,
        Artifact:kind==LocalSpecialItemKind.PetArtifact?new(Guid.NewGuid(),27):null);
    private sealed class Names : ILocalPetNameCatalog
    {public string? DefaultName(uint id,string hash)=>id==100&&hash==Hash?"PET":null;}
    private static Task PetNames()
    {
        var names=new Names();var pet=Asset(LocalSpecialItemKind.Pet);
        foreach(string saved in new[]{"PET","MyPet","pet",""})
        {
            var row=pet with {Pet=pet.Pet! with {Name=saved}};
            var view=LocalSpecialAssetsModule.CreatureView(row,names:names);
            Check.Equal(saved=="PET"?"":saved,view.Name);Check.Equal(saved,row.Pet!.Name);
            Check.Equal(saved,LocalSpecialAssetsModule.CreatureView(row).Name);
        }
        var wire=LocalSpecialAssetsPackets.Creatures([LocalSpecialAssetsModule.CreatureView(pet,names:names)]);
        Check.Bytes(Convert.FromHexString("017B00000050015A0000000203050000000001"),wire);
        foreach(var row in new[]{pet with {Template=pet.Template with {ResourceHash=new string('B',64)}},pet with {Template=pet.Template with {TemplateId=101}}})
            Check.Equal("PET",LocalSpecialAssetsModule.CreatureView(row,names:names).Name);
        return Task.CompletedTask;
    }
    private static Task PetNameResources()
    {
        const string text="[equipment type]\n`[creature]` 0\n[name]\n`克里斯`\n";
        string longText=text.Replace("克里斯",new string('宠',15));
        var resources=new CommerceResourceTexts(new Dictionary<string,string>
            {["pet.equ"]=text,["long.equ"]=longText,["other.equ"]=text.Replace("[creature]","[hat avatar]")},
            new Dictionary<string,IReadOnlyDictionary<long,string>>
                {["equipment"]=new Dictionary<long,string>{{200,"pet.equ"},{201,"long.equ"},{202,"other.equ"}}});
        var catalog=new LocalPetNameCatalog(resources);
        Check.Equal("克里斯",catalog.DefaultName(200,resources.Hash("pet.equ"))!);
        Check.True(catalog.DefaultName(200,new string('B',64)) is null);
        Check.Equal("克里斯",catalog.DefaultName(200,resources.Hash("pet.equ").ToLowerInvariant())!);
        Check.Equal(new string('宠',14),catalog.DefaultName(201,resources.Hash("long.equ"))!);
        Check.True(catalog.DefaultName(202,resources.Hash("other.equ")) is null);
        Check.True(catalog.DefaultName(999,new string('A',64)) is null);
        return Task.CompletedTask;
    }
    private static LocalAccountSnapshot Account(LocalGameplayProfile profile)
    {
        var character=new LocalCharacter(1,0,"TEST",0,1,0,0,new(ImmutableDictionary<string,long>.Empty),38,0,0,0,0,0,""){Gameplay=profile};
        return new(LocalAccountSnapshot.LocalAccount,Guid.NewGuid(),1,LocalEntryPhase.TownReady,[character],character,0);
    }
    private static Task Packets()
    {
        var avatar=new LocalSpecialItemView(0,100,1234567,37,new byte[153],new([1,2,3],[4,5],7));
        var bag=LocalSpecialAssetsPackets.AvatarBag([avatar]);Check.Equal(5+153+12+5,bag.Length);Check.Bytes([1,0,0,1,0],bag[..5]);
        Check.Equal(3u,BinaryPrimitives.ReadUInt32LittleEndian(bag.AsSpan(158)));Check.Bytes([1,2,3],bag[162..165]);Check.Equal(2u,BinaryPrimitives.ReadUInt32LittleEndian(bag.AsSpan(165)));
        Check.Bytes([4,5,7,0,0,0],bag[169..]);var worn=LocalSpecialAssetsPackets.AvatarWorn([avatar]);Check.Equal(3+12*153+17,worn.Length);
        Check.Equal(uint.MaxValue,BinaryPrimitives.ReadUInt32LittleEndian(worn.AsSpan(3+153+17+2)));
        var pet=new LocalCreatureView(200,0xF1234567,"PET",5,90,80,1,2,3,1);var creatures=LocalSpecialAssetsPackets.Creatures([pet]);
        Check.Bytes(Convert.FromHexString("01674523F150015A0000000203050300000050455401"),creatures);
        var pets=LocalSpecialAssetsPackets.PetBag([new(100,200,0,0,new byte[153],Pet:pet)]);Check.Equal(156,pets.Length);Check.Equal(0xF1234567u,BinaryPrimitives.ReadUInt32LittleEndian(pets.AsSpan(9)));
        Check.Equal(-1,BinaryPrimitives.ReadInt32LittleEndian(pets.AsSpan(25)));
        var timed=pet with {RemainingSeconds=3600};
        Check.Equal(3600,BinaryPrimitives.ReadInt32LittleEndian(LocalSpecialAssetsPackets.Core(new(0,200,0,0,new byte[153],Pet:timed)).AsSpan(22)));
        Check.Equal(3600,BinaryPrimitives.ReadInt32LittleEndian(LocalEquipmentPackets.ActorCreature(timed).AsSpan(24)));
        Check.Equal(0,BinaryPrimitives.ReadInt32LittleEndian(LocalEquipmentPackets.ActorCreature(pet with {RemainingSeconds=0}).AsSpan(24)));
        var petWorn=LocalSpecialAssetsPackets.PetWorn(new(26,200,0,0,new byte[153],Pet:pet));
        Check.Equal(156,petWorn.Length);Check.Bytes(Convert.FromHexString("0301001A00C8000000674523F1"),petWorn[..13]);
        var petEmpty=LocalSpecialAssetsPackets.PetWorn(null);Check.Bytes(Convert.FromHexString("0301001A00FFFFFFFF"),petEmpty[..9]);Check.True(petEmpty[9..].All(x=>x==0));
        Check.Throws<ProtocolException>(()=>LocalSpecialAssetsPackets.PetWorn(new(27,200,0,0,new byte[153],Pet:pet)));
        var artifacts=LocalSpecialAssetsPackets.ArtifactWorn([new(27,300,1234567,37,new byte[153])]);Check.Equal(462,artifacts.Length);Check.Equal((ushort)27,BinaryPrimitives.ReadUInt16LittleEndian(artifacts.AsSpan(3)));
        Check.Equal(uint.MaxValue,BinaryPrimitives.ReadUInt32LittleEndian(artifacts.AsSpan(3+153+2)));return Task.CompletedTask;
    }
    private static Task AvatarLifetime()
    {
        var now=new DateTimeOffset(2026,10,20,12,0,0,TimeSpan.Zero);
        var original=Asset(LocalSpecialItemKind.Avatar);
        var raw=original.Core153.ToArray();
        BinaryPrimitives.WriteUInt32LittleEndian(raw.AsSpan(6),482811653);
        var permanent=original with {Attributes=original.Attributes with {QualitySeed=482811653},Core153=raw.ToImmutableArray()};
        foreach(int seconds in new[]{0,604800,2592000,1,-1,-86400})
        {
            long? expiry=seconds==0?null:now.ToUnixTimeSeconds()+seconds;
            var saved=raw.ToArray();BinaryPrimitives.WriteInt32LittleEndian(saved.AsSpan(56),checked((int)(expiry??0)));
            var row=permanent with {Attributes=permanent.Attributes with {ExpiresAt=expiry},Core153=saved.ToImmutableArray()};
            int expected=seconds<0?-1:seconds;
            var item=LocalSpecialAssetsModule.ItemView(row,now);
            var core=LocalSpecialAssetsPackets.Core(item);
            Check.Equal(expected,BinaryPrimitives.ReadInt32LittleEndian(core.AsSpan(6)));
            Check.Equal(expiry??0,(long)BinaryPrimitives.ReadInt32LittleEndian(core.AsSpan(56)));
            Check.Equal(expected,BinaryPrimitives.ReadInt32LittleEndian(LocalSpecialAssetsPackets.AvatarBag([item]).AsSpan(11)));
            Check.Equal(expected,BinaryPrimitives.ReadInt32LittleEndian(LocalSpecialAssetsPackets.AvatarWorn([item]).AsSpan(9)));
            var actor=LocalEquipmentPackets.ActorRow(LocalSpecialAssetsModule.EquipmentView(row with {Location=3},now));
            Check.Equal(expected,BinaryPrimitives.ReadInt32LittleEndian(actor.AsSpan(5)));
            Check.Bytes(saved,row.Core153.ToArray());Check.Equal(permanent.InstanceId,row.InstanceId);Check.Equal(permanent.Avatar,row.Avatar);
            Check.Equal(482811653u,row.Attributes.QualitySeed);
            int later=seconds==0?0:seconds>60?seconds-60:-1;
            Check.Equal(later,LocalSpecialAssetsModule.ItemView(row,now.AddSeconds(60)).AvatarLifetimeSeconds);
        }
        var atDeadline=permanent with {Attributes=permanent.Attributes with {ExpiresAt=now.ToUnixTimeSeconds()}};
        Check.Equal(-1,LocalSpecialAssetsModule.ItemView(atDeadline,now).AvatarLifetimeSeconds);
        var artifact=Asset(LocalSpecialItemKind.PetArtifact);
        Check.Equal(artifact.Attributes.QualitySeed,BinaryPrimitives.ReadUInt32LittleEndian(LocalSpecialAssetsPackets.Core(LocalSpecialAssetsModule.ItemView(artifact,now)).AsSpan(6)));
        return Task.CompletedTask;
    }
    private static Task Moves()
    {
        var a=Asset(LocalSpecialItemKind.Avatar);var b=Asset(LocalSpecialItemKind.Avatar,1,101);var profile=LocalGameplayProfile.Empty with {SpecialAssets=new([a,b])};var account=Account(profile);
        LocalAssetMove Move(byte from,ushort slot,uint id,byte to,ushort dest,uint other=0,uint count=0)=>new(1,from,slot,id,count,to,dest,other,0,uint.MaxValue,0,0);
        var swap=LocalSpecialMoveRules.Plan(account,profile,Move(1,0,100,1,1,101));Check.True(LocalSpecialAssetsRules.Same(a with {Slot=1},swap.Next.SpecialAssets.Items.Single(r=>r.InstanceId==a.InstanceId)));
        var worn=LocalSpecialMoveRules.Plan(account,swap.Next,Move(1,1,100,3,0));Check.True(LocalSpecialAssetsRules.Same(a with {Location=3},worn.Next.SpecialAssets.Items.Single(r=>r.InstanceId==a.InstanceId)));
        var back=LocalSpecialMoveRules.Plan(account,worn.Next,Move(1,2,0,3,0,100));Check.True(LocalSpecialAssetsRules.Same(a with {Slot=2},back.Next.SpecialAssets.Items.Single(r=>r.InstanceId==a.InstanceId)));
        Check.Throws<InvalidDataException>(()=>LocalSpecialMoveRules.Plan(account,profile,Move(1,0,100,3,1)));
        Check.Throws<InvalidDataException>(()=>LocalSpecialMoveRules.Plan(account,profile with {SpecialAssets=new([a with {Attributes=a.Attributes with {Locked=true}}])},Move(1,0,100,3,0)));
        Check.Throws<InvalidDataException>(()=>LocalSpecialMoveRules.Plan(account,profile with {SpecialAssets=new([a with {Attributes=a.Attributes with {ExpiresAt=1}}])},Move(1,0,100,3,0)));
        Check.Throws<InvalidDataException>(()=>LocalSpecialAssetsRules.ValidateSpecialTransition(profile,profile with {SpecialAssets=new([a,b with {Avatar=b.Avatar! with {Option=99}}])}));
        var pet=Asset(LocalSpecialItemKind.Pet);var pets=profile with {SpecialAssets=new([pet])};var petWorn=LocalSpecialMoveRules.Plan(Account(pets),pets,Move(7,100,100,3,26));
        Check.Equal(pet.Pet,petWorn.Next.SpecialAssets.Items.Single().Pet);Check.Equal(pet.InstanceId,petWorn.Next.SpecialAssets.Items.Single().InstanceId);
        var petBack=LocalSpecialMoveRules.Plan(Account(petWorn.Next),petWorn.Next,Move(3,26,100,7,ushort.MaxValue));Check.Equal((ushort)0,petBack.Result.DestinationSlot);
        Check.True(LocalSpecialAssetsRules.Same(pet with {Slot=0},petBack.Next.SpecialAssets.Items.Single()));
        var full=profile with {SpecialAssets=new(Enumerable.Range(0,120).Select(n=>Asset(LocalSpecialItemKind.Avatar,(ushort)n)).Append(a with {Location=3}).ToImmutableArray())};
        Check.Throws<InvalidDataException>(()=>LocalSpecialMoveRules.Plan(Account(full),full,Move(3,0,100,1,ushort.MaxValue)));
        byte[] invalidCore=a.Core153.ToArray();invalidCore[0x27]=3;
        Check.Throws<InvalidDataException>(()=>LocalSpecialAssetsRules.Validate(new([a with {Core153=invalidCore.ToImmutableArray()}])));
        var artifact=Asset(LocalSpecialItemKind.PetArtifact);Check.Throws<InvalidDataException>(()=>LocalSpecialMoveRules.Plan(Account(profile with {SpecialAssets=new([artifact])}),profile with {SpecialAssets=new([artifact])},Move(7,160,100,3,28)));
        return Task.CompletedTask;
    }
    private static Task Templates()
    {
        string Script(string type)=>"[equipment type]\n`["+type+"]`\n[usable job]\n`[all]`\n";
        Check.Equal((ushort)11,LocalPvfSpecialTemplates.Parse(100,Script("aura skin avatar"),Hash).WornSlot);
        Check.Equal((ushort)26,LocalPvfSpecialTemplates.Parse(100,Script("creature"),Hash).WornSlot);
        Check.Equal((ushort)29,LocalPvfSpecialTemplates.Parse(100,Script("artifact green"),Hash).WornSlot);
        Check.Throws<InvalidDataException>(()=>LocalPvfSpecialTemplates.Parse(100,Script("unknown detail"),Hash));
        Check.Throws<InvalidDataException>(()=>LocalPvfSpecialTemplates.Parse(100,Script("hat avatar")+"[usable period]\n10\n",Hash));
        var grant=new LocalSpecialAssetGrant(Template(LocalSpecialItemKind.Avatar),new(1234567,45),new byte[153].ToImmutableArray(),new(Guid.Empty,[],[],0));
        var plan=LocalSpecialAssetsRules.PlanGrant(LocalGameplayProfile.Empty,[grant]);Check.Equal(Guid.Empty,plan.SpecialAssets.Items.Single().InstanceId);
        var materialized=plan.MaterializeSpecialAssets(Guid.NewGuid,()=>1);Check.True(LocalSpecialAssetsRules.MatchesSpecialMaterialization(plan,materialized));
        Check.True(materialized.SpecialAssets.Items.Single().InstanceId!=materialized.SpecialAssets.Items.Single().Avatar!.DetailId);
        Check.Throws<InvalidDataException>(()=>LocalSpecialAssetsRules.PlanGrant(LocalGameplayProfile.Empty,[grant with {Avatar=grant.Avatar! with {Sockets=[1]}}]));return Task.CompletedTask;
    }
    private static Task AuraMoves()
    {
        static LocalAssetMove Move(byte from,ushort slot,uint id,byte to,ushort dest,uint other=0)=>new(1,from,slot,id,1,to,dest,other,0,uint.MaxValue,0,0);
        var aura=Asset(LocalSpecialItemKind.Avatar,8,401590070) with {Template=Template(LocalSpecialItemKind.Avatar,9,401590070)};
        var active=aura with {InstanceId=Guid.NewGuid(),Location=3,Slot=9,Avatar=aura.Avatar! with {DetailId=Guid.NewGuid()}};
        var profile=LocalGameplayProfile.Empty with {AuraSkinUnlocked=true,SpecialAssets=new([aura,active])};
        var request=Move(1,8,401590070,3,11);
        var lockedAura = aura with { Attributes = aura.Attributes with { Locked = true, UnlockAt = 2100000000 } };
        var lockedProfile = profile with { SpecialAssets = new([lockedAura, active]) };
        var lockedMove = LocalSpecialMoveRules.Plan(Account(lockedProfile), lockedProfile,
            request with { Client110WearMove = true }).Next;
        Check.True(LocalSpecialAssetsRules.Same(lockedAura with { Location = 3, Slot = 11 },
            lockedMove.SpecialAssets.Items.Single(x => x.Slot == 11)));
        var takeOff = LocalSpecialMoveRules.Plan(Account(lockedMove), lockedMove,
            Move(3,11,401590070,1,8) with { Client110WearMove = true }).Next;
        Check.True(LocalSpecialAssetsRules.Same(lockedAura, takeOff.SpecialAssets.Items.Single(x => x.Slot == 8)));
        var next=LocalSpecialMoveRules.Plan(Account(profile),profile,request).Next;
        Check.True(LocalSpecialAssetsRules.Same(aura with {Location=3,Slot=11},next.SpecialAssets.Items.Single(x=>x.Slot==11)));
        Check.True(LocalSpecialAssetsRules.Same(active,next.SpecialAssets.Items.Single(x=>x.Slot==9)));
        Check.Throws<InvalidDataException>(()=>LocalSpecialMoveRules.Plan(Account(profile),profile with {AuraSkinUnlocked=false},request));
        Check.Throws<InvalidDataException>(()=>LocalSpecialAssetsRules.ValidateSpecialTransition(profile with {AuraSkinUnlocked=false},next with {AuraSkinUnlocked=false}));
        foreach(var invalid in new[]{aura with {Attributes=aura.Attributes with {Locked=true}},aura with {Attributes=aura.Attributes with {ExpiresAt=1}},
            aura with {Template=aura.Template with {WornSlot=0}},aura with {Template=aura.Template with {MinimumLevel=100}},
            aura with {Template=aura.Template with {UsableJobs=2}}})
        {var bad=profile with {SpecialAssets=new([invalid,active])};Check.Throws<InvalidDataException>(()=>LocalSpecialMoveRules.Plan(Account(bad),bad,request));}
        var swapped=LocalSpecialMoveRules.Plan(Account(next),next,Move(3,9,401590070,3,11,401590070)).Next;
        Check.True(LocalSpecialAssetsRules.Same(active with {Slot=11},swapped.SpecialAssets.Items.Single(x=>x.Slot==11)));
        var removed=LocalSpecialMoveRules.Plan(Account(next),next with {AuraSkinUnlocked=false},Move(3,11,401590070,1,ushort.MaxValue));
        Check.Equal((ushort)0,removed.Result.DestinationSlot);
        Check.True(LocalSpecialAssetsRules.Same(aura with {Slot=0},removed.Next.SpecialAssets.Items.Single(x=>x.InstanceId==aura.InstanceId)));
        var full=profile with {SpecialAssets=new(Enumerable.Range(0,120).Select(i=>aura with {InstanceId=Guid.NewGuid(),Slot=(ushort)i,
            Avatar=aura.Avatar! with {DetailId=Guid.NewGuid()}}).Append(aura with {Location=3,Slot=11}).ToImmutableArray())};
        Check.Throws<InvalidDataException>(()=>LocalSpecialMoveRules.Plan(Account(full),full,Move(3,11,401590070,1,ushort.MaxValue)));
        return Task.CompletedTask;
    }
    private static Task PetSkinMoves()
    {
        static LocalAssetMove Move(byte from,ushort slot,uint id,byte to,ushort dest,uint other=0)
            =>new(1,from,slot,id,1,to,dest,other,0,uint.MaxValue,0,0);
        var pet=Asset(LocalSpecialItemKind.Pet);
        var active=pet with {InstanceId=Guid.NewGuid(),Location=3,Slot=26,Pet=pet.Pet! with {DetailId=Guid.NewGuid(),NativeSerial=124}};
        var profile=LocalGameplayProfile.Empty with {PetSkinUnlocked=true,SpecialAssets=new([pet,active])};
        var move=Move(7,100,100,3,33);
        Check.True(LocalSpecialMoveRules.IsSpecialRoute(move));
        var next=LocalSpecialMoveRules.Plan(Account(profile),profile,move).Next;
        var skin=next.SpecialAssets.Items.Single(x=>x.Slot==33);
        Check.True(LocalSpecialAssetsRules.Same(pet with {Location=3,Slot=33},skin));
        Check.True(LocalSpecialAssetsRules.Same(active,next.SpecialAssets.Items.Single(x=>x.Slot==26)));
        Check.Throws<InvalidDataException>(()=>LocalSpecialMoveRules.Plan(Account(profile),profile with {PetSkinUnlocked=false},move));
        Check.Throws<InvalidDataException>(()=>LocalSpecialAssetsRules.ValidateSpecialTransition(profile with {PetSkinUnlocked=false},next with {PetSkinUnlocked=false}));
        foreach(var invalid in new[]{pet with {Attributes=pet.Attributes with {Locked=true}},pet with {Attributes=pet.Attributes with {ExpiresAt=1}}})
        {
            var denied=profile with {SpecialAssets=new([invalid,active])};
            Check.Throws<InvalidDataException>(()=>LocalSpecialMoveRules.Plan(Account(denied),denied,move));
        }
        var swapped=LocalSpecialMoveRules.Plan(Account(next),next,Move(3,26,100,3,33,100)).Next;
        Check.True(LocalSpecialAssetsRules.Same(active with {Slot=33},swapped.SpecialAssets.Items.Single(x=>x.Slot==33)));
        // Historical locked-slot data can always be recovered into a free bag slot.
        var removed=LocalSpecialMoveRules.Plan(Account(next),next with {PetSkinUnlocked=false},Move(3,33,100,7,ushort.MaxValue));
        Check.Equal((ushort)0,removed.Result.DestinationSlot);
        Check.True(LocalSpecialAssetsRules.Same(pet with {Slot=0},removed.Next.SpecialAssets.Items.Single(x=>x.InstanceId==pet.InstanceId)));
        var view=LocalSpecialAssetsModule.Decorate(Account(next).Selected!,new(1,"TEST",0,1,0,0,new byte[92],true));
        Check.Equal(124u,view.Pet!.NativeSerial);Check.Equal(123u,view.PetSkin!.NativeSerial);
        var expected=new byte[80];expected[0]=33;BinaryPrimitives.WriteUInt32LittleEndian(expected.AsSpan(1),100);expected[72]=4;
        BinaryPrimitives.WriteUInt32LittleEndian(expected.AsSpan(5),123);BinaryPrimitives.WriteInt32LittleEndian(expected.AsSpan(24),-1);
        Check.Bytes(expected,LocalEquipmentPackets.ActorCreature(view.PetSkin,33));
        Check.True(LocalEntryPackets.Mode1(view,true).AsSpan().IndexOf(expected)>=0);
        Check.True(LocalEntryPackets.Mode3(view).AsSpan().IndexOf(expected)>=0);
        return Task.CompletedTask;
    }
    private static Task Actor()
    {
        var pet=new LocalCreatureView(200,0xF1234567,"PET",5,90,80,1,2,3,1,true);
        var character=new LocalCharacterView(1,"TEST",0,1,0,0,new byte[92],true){Experience=0x0102030405060708UL,Pet=pet,Skills=[new(3,7,2),new(0,5,1)]};
        byte[] body=LocalEntryPackets.Mode1(character,true);var reader=new PacketReader(body);reader.Raw(21);Check.Equal((ushort)1,reader.U16());
        Check.Bytes(Convert.FromHexString("0807060504030201"),reader.Raw(8).ToArray());
        Check.Equal(92u,reader.U32());reader.Raw(92);Check.Equal((byte)0,reader.U8());Check.Equal((byte)1,reader.U8());
        var expectedPet=new byte[80];expectedPet[0]=26;BinaryPrimitives.WriteUInt32LittleEndian(expectedPet.AsSpan(1),200);expectedPet[72]=4;
        BinaryPrimitives.WriteUInt32LittleEndian(expectedPet.AsSpan(5),0xF1234567);
        BinaryPrimitives.WriteInt32LittleEndian(expectedPet.AsSpan(24),-1);
        Check.Bytes(expectedPet,reader.Raw(80).ToArray());Check.Equal(0u,reader.U32());
        Check.Equal((byte)0,reader.U8()); // native worn-jade count follows the equipment extension U32
        Check.Equal((ushort)0,reader.U16());Check.Equal((byte)0,reader.U8());Check.Equal(0u,reader.U32());Check.Equal(0u,reader.U32());Check.Equal((byte)255,reader.U8());
        // Independent native vector sorted by skill id in each tree, not by the shortcut slot.
        Check.Bytes(Convert.FromHexString("0205000107000202050001070002"),reader.Raw(14).ToArray());Check.Equal((byte)5,reader.U8());reader.Raw(19);reader.End();
        var mode3=LocalEntryPackets.Mode3(character);Check.True(mode3.AsSpan().IndexOf(expectedPet)>=0);
        var invalid=character with {Skills=[new(0,5,1),new(1,5,2)]};Check.Throws<ProtocolException>(()=>LocalEntryPackets.Mode1(invalid));
        var mode0=LocalEntryPackets.Mode0(character);Check.True(mode0.AsSpan().IndexOf("PET"u8)>=0);return Task.CompletedTask;
    }
    private static Task ValidationFastPaths()
    {
        var a1=Asset(LocalSpecialItemKind.Avatar,bagSlot:0,id:101);
        var a2=Asset(LocalSpecialItemKind.Avatar,bagSlot:1,id:102);
        var state=new LocalSpecialAssetsState([a1,a2]);
        var profile=LocalGameplayProfile.Empty with {SpecialAssets=state};
        // Same-reference transition and materialization pass for valid state.
        LocalSpecialAssetsRules.ValidateSpecialTransition(profile,profile with {Progression=profile.Progression with {Experience=99}});
        Check.True(LocalSpecialAssetsRules.MatchesSpecialMaterialization(profile,profile with {Progression=profile.Progression with {Experience=99}}));
        // Duplicate slot in same-reference state must still be rejected by both paths.
        var dupSlot=LocalGameplayProfile.Empty with {SpecialAssets=new([a1,a2 with {Slot=0}])};
        Check.Throws<InvalidDataException>(()=>LocalSpecialAssetsRules.ValidateSpecialTransition(dupSlot,dupSlot with {}));
        Check.True(!LocalSpecialAssetsRules.MatchesSpecialMaterialization(dupSlot,dupSlot with {}));
        // Invalid resource hash must still be rejected.
        var badHash=LocalGameplayProfile.Empty with {SpecialAssets=new([a1 with {Template=a1.Template with {ResourceHash=new string('Z',64)}}])};
        Check.Throws<InvalidDataException>(()=>LocalSpecialAssetsRules.Validate(badHash.SpecialAssets));
        // Valid slot move transition passes; forging a new non-empty identity fails.
        var moved=profile with {SpecialAssets=new([a1 with {Slot=2},a2])};
        LocalSpecialAssetsRules.ValidateSpecialTransition(profile,moved);
        var forged=profile with {SpecialAssets=new([a1,a2,Asset(LocalSpecialItemKind.Avatar,bagSlot:3,id:103)])};
        Check.Throws<InvalidDataException>(()=>LocalSpecialAssetsRules.ValidateSpecialTransition(profile,forged));
        return Task.CompletedTask;
    }
}
