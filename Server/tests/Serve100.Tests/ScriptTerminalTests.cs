using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static class ScriptTerminalTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Awakening cinematic and ACT terminal reports bind exact quests and prior APC proofs without rewards",Rules);
    }
    private static Task Rules()
    {
        foreach(var (battle,terminalLevel) in new (bool,byte)[]{(false,100),(false,96),(true,100)})
        {
            ushort questId=battle?(ushort)6422:(ushort)12301;uint dungeon=battle?100000194U:100000325U;
            uint map=battle?100000355U:100001118U,target=battle?100000442U:100001118U;byte x=battle?(byte)1:(byte)0;
            var quest=LocalQuestCatalog.Parse(questId,LocalGameplayRulesTests.MeetNpc.Replace("meet npc","clear map",StringComparison.Ordinal)
                .Replace("100\n[/int data]",target+"\n[/int data]",StringComparison.Ordinal)+"[dungeon info]\n"+dungeon+" -1\n[/dungeon info]\n")
                with {MinimumLevel=95,MaximumLevel=100,AdvancementChain=4};
            var quests=new LocalGameplayRulesTests.QuestCatalog(quest);
            var character=new LocalCharacter(1,0,"TERMINAL",0,100,0,10,new(ImmutableDictionary<string,long>.Empty),38,1,0,0,5,0,new('A',64))
            {Gameplay=new([],new(0,0,0,0x21,0,156,0,100,100),new(ImmutableDictionary<ushort,LocalActiveQuest>.Empty
                .Add(questId,new(quest.Hash,[1],ImmutableHashSet<string>.Empty)),ImmutableDictionary<ushort,byte>.Empty),true)};
            var owner=Guid.NewGuid();var account=new LocalAccountSnapshot("local",owner,1,LocalEntryPhase.TownReady,[character],character);
            var dummy=new LocalDungeonMonster(107009972,terminalLevel,3){Dummy=true};
            ImmutableArray<LocalDungeonMonster> monsters=battle?ImmutableArray.Create(dummy,new LocalDungeonMonster(25437,95,0){AiScriptIndex=0},
                new LocalDungeonMonster(5449,95,0){AiScriptIndex=1},new LocalDungeonMonster(10456,95,0){AiScriptIndex=2}):[dummy];
            var room=new LocalDungeonRoom(x,0,map,monsters){MapAliases=battle?ImmutableHashSet.Create(target):ImmutableHashSet<uint>.Empty};
            var definition=new LocalDungeonDefinition(dungeon,95,0,x,0,room)
            {Rooms=[room],ResourceHash=terminalLevel==96
                ?"D843038D2B7C4A219BFE3AFDA7FAB90271FCC77C21EEF0A7F9529DD2008D42E2":new('D',64),QuestConnections=ImmutableHashSet.Create(questId),DisableDrops=battle,UsesOrdinaryRewards=false};
            var run=new LocalDungeonState(owner,1,1,LocalDungeonPhase.Ready,battle?186:185,[dungeon],definition)
            {RunId=Guid.NewGuid(),RewardLevel=100,Room=room,InitializedRooms=ImmutableHashSet.Create((x,(byte)0)),
                DeadActors=battle?ImmutableHashSet.Create((ushort)403,(ushort)404,(ushort)405):ImmutableHashSet<ushort>.Empty};
            var receipts=ImmutableDictionary.CreateBuilder<string,LocalRewardReceipt>();
            var dependencies=new Dictionary<ushort,(LocalDungeonDeathReceiptInput Input,LocalDungeonDeathReceiptResult Result,LocalRewardReceipt Receipt)>();
            if(battle)for(int i=1;i<=3;i++)
            {
                ushort actor=(ushort)(402+i);byte[] body=new byte[88];BinaryPrimitives.WriteUInt32LittleEndian(body,actor);
                BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(4),1);body[30]=1;
                var report=new LocalDungeonDeathCommand(actor,1,body.ToImmutableArray());
                string input=LocalDungeonCombatRules.Input(account,run,room,actor,monsters[i],report,new('E',64),0);
                var result=new LocalDungeonDeathReceiptResult(actor,0,false,false,LocalDungeonCombatRules.RoomMaps(room),0,[0,0,0,0]);
                var receipt=new LocalRewardReceipt(LocalDungeonCombatRules.DeathKey(run,room,actor),input,JsonSerializer.Serialize(result),i);
                receipts.Add(receipt.Key,receipt);dependencies.Add(actor,(JsonSerializer.Deserialize<LocalDungeonDeathReceiptInput>(input)!,result,receipt));
            }
            var assets=new LocalAssetsSnapshot(owner,1,1,10,[]){Receipts=receipts.ToImmutable()};
            ushort reportOwner=battle?(ushort)1:ushort.MaxValue;byte reportReason=battle?(byte)0:(byte)7;
            byte[] raw=new byte[74];BinaryPrimitives.WriteUInt32LittleEndian(raw,402);BinaryPrimitives.WriteUInt16LittleEndian(raw.AsSpan(4),reportOwner);raw[68]=reportReason;
            var terminalReport=new LocalDungeonDeathCommand(402,reportOwner,raw.ToImmutableArray());
            var proof=LocalDungeonScriptTerminal.Prepare(account,assets,run,room,402,dummy,terminalReport,quests);
            if(terminalLevel==96)
                Check.Throws<InvalidDataException>(()=>LocalDungeonScriptTerminal.Prepare(account,assets,
                    run with { Definition=definition with {ResourceHash=new('D',64)} },room,402,dummy,terminalReport,quests));
            Check.Equal(questId,proof.QuestId);Check.Equal(battle?3:0,proof.PrerequisiteActors.Length);
            Check.True(LocalDungeonScriptTerminal.IsTarget(run,room,dummy));
            Check.True(LocalDungeonSettlementRules.ScriptedSettlementActor(run) is null);
            var clearedRun=run with {DungeonCleared=true,DeadActors=run.DeadActors.Add(402)};
            Check.Equal((ushort?)402,LocalDungeonSettlementRules.ScriptedSettlementActor(clearedRun));
            foreach(byte reason in (battle?new byte[]{1,6,7,8}:new byte[]{0,1,6,8}))
            {
                raw[68]=reason;var invalid=terminalReport with {CompleteBody=raw.ToImmutableArray()};
                Check.Throws<InvalidDataException>(()=>LocalDungeonScriptTerminal.Prepare(account,assets,run,room,402,dummy,invalid,quests));
            }
            raw[68]=reportReason;ushort wrongOwner=battle?ushort.MaxValue:(ushort)1;BinaryPrimitives.WriteUInt16LittleEndian(raw.AsSpan(4),wrongOwner);
            Check.Throws<InvalidDataException>(()=>LocalDungeonScriptTerminal.Prepare(account,assets,run,room,402,dummy,
                terminalReport with {ReportedOwnerKey=wrongOwner,CompleteBody=raw.ToImmutableArray()},quests));
            Check.Throws<InvalidDataException>(()=>LocalDungeonScriptTerminal.Prepare(account,assets,run,room with {MapId=999},402,dummy,terminalReport,quests));
            Check.Throws<InvalidDataException>(()=>LocalDungeonScriptTerminal.Prepare(account,assets,run with {Owner=Guid.NewGuid()},room,402,dummy,terminalReport,quests));
            var withoutQuest=account with {Selected=character with {Gameplay=character.Gameplay with {Quests=LocalQuestState.Empty}}};
            Check.Throws<InvalidDataException>(()=>LocalDungeonScriptTerminal.Prepare(withoutQuest,assets,run,room,402,dummy,terminalReport,quests));
            Check.Throws<InvalidDataException>(()=>LocalDungeonScriptTerminal.Prepare(account with {Selected=character with {Level=90}},assets,run,room,402,dummy,terminalReport,quests));
            var wrongStage=account with {Selected=character with {Gameplay=character.Gameplay with {Progression=character.Gameplay.Progression with {GrowType=0x11}}}};
            Check.Throws<InvalidDataException>(()=>LocalDungeonScriptTerminal.Prepare(wrongStage,assets,run,room,402,dummy,terminalReport,quests));
            if(battle)Check.Throws<InvalidDataException>(()=>LocalDungeonScriptTerminal.Prepare(account,assets with
                {Receipts=assets.Receipts.Remove(dependencies[404].Receipt.Key)},run,room,402,dummy,terminalReport,quests));
            var terminalInput=JsonSerializer.Deserialize<LocalDungeonDeathReceiptInput>(LocalDungeonCombatRules.Input(account,run,room,402,dummy,terminalReport,new('E',64),0))!
                with {Version=LocalDungeonScriptTerminal.Version,ScriptTerminal=proof};
            var terminalResult=new LocalDungeonDeathReceiptResult(402,0,true,true,LocalDungeonCombatRules.RoomMaps(room),1,[0,0,0,0]);
            var terminalReceipt=new LocalRewardReceipt(LocalDungeonCombatRules.DeathKey(run,room,402),JsonSerializer.Serialize(terminalInput),JsonSerializer.Serialize(terminalResult),4);
            LocalDungeonScriptTerminal.ValidateHistorical(terminalInput,terminalResult,terminalReceipt,quest,id=>dependencies[id]);
            if(terminalLevel==96)
                Check.Throws<InvalidDataException>(()=>LocalDungeonScriptTerminal.ValidateHistorical(
                    terminalInput with {ResourceHash=new('D',64)},terminalResult,terminalReceipt,quest,id=>dependencies[id]));
            Check.Throws<InvalidDataException>(()=>LocalDungeonScriptTerminal.ValidateHistorical(terminalInput,terminalResult,terminalReceipt,quest with {Hash=new('F',64)},id=>dependencies[id]));
            Check.Throws<InvalidDataException>(()=>LocalDungeonScriptTerminal.ValidateHistorical(terminalInput,terminalResult with {ExperienceAward=1},terminalReceipt,quest,id=>dependencies[id]));
            if(battle)
            {
                var original=dependencies[404];dependencies[404]=(original.Input with {OwnerGuid=Guid.NewGuid()},original.Result,original.Receipt);
                Check.Throws<InvalidDataException>(()=>LocalDungeonScriptTerminal.ValidateHistorical(terminalInput,terminalResult,terminalReceipt,quest,id=>dependencies[id]));
                dependencies[404]=(original.Input,original.Result,original.Receipt with {Revision=4});
                Check.Throws<InvalidDataException>(()=>LocalDungeonScriptTerminal.ValidateHistorical(terminalInput,terminalResult,terminalReceipt,quest,id=>dependencies[id]));
            }
        }
        return Task.CompletedTask;
    }
}
