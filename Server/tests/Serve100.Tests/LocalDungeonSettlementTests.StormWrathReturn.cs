using System.Text.Json;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class LocalDungeonSettlementTests
{
    private sealed class StormReturnClock:TimeProvider
    {
        private long _milliseconds=1000;
        public override long TimestampFrequency=>1000;
        public override long GetTimestamp()=>_milliseconds;
        public override DateTimeOffset GetUtcNow()=>new DateTimeOffset(2026,12,8,12,0,0,TimeSpan.Zero).AddMilliseconds(_milliseconds);
        public void Advance()=>_milliseconds+=5000;
    }

    private static async Task StormWrathReturnAfterCardCompletion()
    {
        var scenarios=new (uint Dungeon,uint Materials,ushort Fatigue,byte? Notice,bool Automatic)[]
        {
            (100003295,30,20,9,true),(100003296,30,20,9,false),(100003297,30,20,9,true),
            (100003295,29,20,5,true),(100003295,30,0,1,false),(3,30,20,null,true)
        };
        foreach(var scenario in scenarios)
        {
            var clock=new StormReturnClock();
            await using var session=new GameSession(8,new FoundationExecutor());
            await using var f=await Seed("storm-return-after-card",owner:session.Id,dungeonId:scenario.Dungeon);
            f.Run=f.Run with {Definition=f.Run.Definition! with
            {
                // Actual 110 ordinary Storm Wrath has reward card0/result board0/disable clear reward.
                DisableClearReward=true,
                MaterialEntryCost=new LocalMaterialEntryCost(10327283,30,"金绿柱石","风暴逆鳞（普通）",[10348513])
            }};
            var material=new LocalItemTemplate(10327283,LocalItemKind.Stackable,121,176,ushort.MaxValue,1000,0,1,
                ushort.MaxValue,new string('B',64));
            await SaveAssets(f,LocalAssetMutations.PlanChange(f.Account,f.Assets,[],[new(material,scenario.Materials,new(0,0))],new()));
            await Kill(f,402);await Kill(f,403);await Execute(f,Boss(),timeProvider:clock);
            var sent=new List<WirePacket>();
            var context=new RouteContext(session,(raw,_)=>
            {sent.Add(PacketCodec.Decode(raw,TransportKind.Game,PacketDirection.ServerToClient));return ValueTask.CompletedTask;},
                (_,_)=>ValueTask.CompletedTask){Client110Bridge=true};
            var first=await ProjectResult(1,LocalDungeonSettlementStatus.Completed);
            bool storm=scenario.Notice.HasValue;
            Check.True(first.SequenceEqual(storm?new ushort[]{34,37,35,36,261}:new ushort[]{34,37,35,36}));
            long completedRevision=f.Assets.Revision;
            // Two distinct C46 sequences can arrive even before the first C69.
            var duplicate=await ProjectResult(2,LocalDungeonSettlementStatus.ResultReplay);
            Check.True(storm?duplicate.Length==0:duplicate.SequenceEqual(first),
                "A repeated Storm Wrath C46 must not start a second score window");
            if(storm)
            {
                // A fresh window uses the existing result receipt. It may have no in-memory
                // settlement yet, or only the persisted fields (including ResultSent).
                f.Settlement=scenario.Automatic?null:
                    JsonSerializer.Deserialize<LocalDungeonSettlementState>(JsonSerializer.Serialize(f.Settlement));
                if(!scenario.Automatic)Check.True(f.Settlement!.ResultSent);
                Check.True((await ProjectResult(3,LocalDungeonSettlementStatus.ResultReplay)).SequenceEqual(first));
                Check.Equal(0,(await ProjectResult(4,LocalDungeonSettlementStatus.ResultReplay)).Length);
                var conflicting=Play() with {RankPoint=24};
                Check.Equal(LocalDungeonSettlementStatus.Rejected,(await Execute(f,conflicting,timeProvider:clock)).Result);
            }
            Check.Equal(completedRevision,f.Assets.Revision);
            var character=f.Account.Selected!;
            character=character with {Gameplay=character.Gameplay with {Progression=character.Gameplay.Progression with
                {Fatigue=scenario.Fatigue,FatigueDay=LocalProgressionRules.DayKey(clock.GetUtcNow())}}};
            using(var write=await f.Store.PrepareGameplayChangeAsync(f.Account,f.Assets,character,f.Assets,default))
            {write.Commit();f.Account=write.ProposedAccount;f.Assets=write.ProposedAssets;}
            var scroll=new LocalDungeonCardScrollCommand {Client110Bridge=true};
            sent.Clear();
            await Client110DungeonModule.ProjectSettlementAsync(Packet(69,[],5),scroll,
                await Execute(f,scroll,timeProvider:clock),context,null,default);
            Check.Equal((ushort)69,sent.Single().Opcode);
            var layout=new LocalDungeonCardLayoutCommand {Client110Bridge=true};
            sent.Clear();
            await Client110DungeonModule.ProjectSettlementAsync(Packet(70,[],6),layout,
                await Execute(f,layout,timeProvider:clock),context,null,default);
            Check.True(sent.Select(p=>p.Opcode).SequenceEqual(new ushort[]{70,261}));
            if(storm)
            {
                var opened=f.Settlement!.FreeCardOpenedAt;
                Check.Equal(0,(await ProjectResult(7,LocalDungeonSettlementStatus.ResultReplay)).Length);
                Check.True(f.Settlement!.LayoutSent&&opened.HasValue&&opened==f.Settlement.FreeCardOpenedAt);
            }
            var receipts=JsonSerializer.Serialize(f.Assets.Receipts);long revision=f.Assets.Revision;
            Guid runId=f.Run.RunId;
            await Sql(f,"CREATE TRIGGER storm_menu_no_save BEFORE UPDATE ON local_entry_characters FOR EACH ROW SIGNAL SQLSTATE '45000' SET MESSAGE_TEXT='storm menu refresh must not save'");

            // C1426 is sent immediately after C70 in the observed no-board path.
            // Both the first skip and its replay refresh only the supported menu.
            for(int repeat=0;repeat<2;repeat++)
            {
                var command=new LocalDungeonCardSkipCommand();
                var outcome=await Execute(f,command,timeProvider:clock);
                Check.Equal(LocalDungeonSettlementStatus.CardSkipObserved,outcome.Result);
                sent.Clear();
                await Client110DungeonModule.ProjectSettlementAsync(Packet(1426,[],11),command,outcome,context,null,default);
                Check.Equal(scenario.Notice.HasValue?1:0,sent.Count);
                if(scenario.Notice is {} notice){Check.Equal((ushort)261,sent[0].Opcode);Check.Bytes([notice],sent[0].Body);}
            }

            byte member=LocalOperationHopeAdmission.CardMember(f.Run);
            clock.Advance();
            SessionCommand claim=scenario.Automatic
                ?new LocalDungeonCardTimeoutCommand(f.Run.RunId,f.Settlement!.FreeCardOpenedAt!.Value)
                :new LocalDungeonFreeCardCommand(member,false,[0,member]);
            var beforeCard=f.Settlement;
            var claimed=await Execute(f,claim,timeProvider:clock);
            Check.Equal(LocalDungeonSettlementStatus.FreeCard,claimed.Result);
            Check.True(claimed.Receipt!.FreeCardReward is null,"A no-card result must not acquire a reward while refreshing its controls");
            sent.Clear();
            if(scenario.Automatic)
            {
                // The existing solo and party clocks use this exact shared projection pair.
                await Client110DungeonModule.ProjectFreeCardAsync(claimed,context,0,default);
                await Client110DungeonModule.SendRechallengeIfPresentAsync(claimed,context,0,default);
            }
            else await Client110DungeonModule.ProjectSettlementAsync(Packet(71,[0,member],12),claim,claimed,context,beforeCard,default);
            CheckCardRefresh();

            // The manual replay after an automatic claim must also leave the native controls usable.
            var manual=new LocalDungeonFreeCardCommand(member,false,[0,member]);
            var replay=await Execute(f,manual,timeProvider:clock);sent.Clear();
            await Client110DungeonModule.ProjectSettlementAsync(Packet(71,[0,member],13),manual,replay,context,f.Settlement,default);
            CheckCardRefresh();
            Check.Equal(revision,f.Assets.Revision);
            Check.Equal(receipts,JsonSerializer.Serialize(f.Assets.Receipts));
            Check.Equal(runId,f.Run.RunId);Check.True(f.Settlement!.ExitOption is null&&f.Settlement.EmptyCardRevealed);
            Check.Equal(scenario.Fatigue,f.Account.Selected!.Gameplay.Progression.Fatigue);
            Check.Equal(scenario.Materials,LocalItemRules.All(f.Assets).Single(row=>row.Template.TemplateId==10327283).Count);
            await Sql(f,"DROP TRIGGER storm_menu_no_save");
            // Return remains legal with missing retry materials or zero fatigue; its existing transaction is unchanged.
            byte option=scenario.Dungeon==100003297?(byte)0:(byte)2;
            var exit=await Execute(f,ExitCommand(option,1),timeProvider:clock);
            Check.Equal(LocalDungeonSettlementStatus.Exited,exit.Result);
            Check.Equal(option,exit.Settlement!.ExitOption!.Value);
            Check.Equal(LocalDungeonPhase.Idle,f.Run.Phase);

            async Task<ushort[]> ProjectResult(ushort sequence,LocalDungeonSettlementStatus expected)
            {
                var play=Play() with {Sequence=sequence};
                var result=await Execute(f,play,rewards:new CardRewards(),timeProvider:clock);
                Check.Equal(expected,result.Result);
                sent.Clear();
                await Client110DungeonModule.ProjectSettlementAsync(Packet(46,play.CompleteBody.ToArray(),sequence),play,result,context,null,default);
                return sent.Select(p=>p.Opcode).ToArray();
            }

            void CheckCardRefresh()
            {
                Check.True(sent.Select(p=>p.Opcode).SequenceEqual(scenario.Notice.HasValue?new ushort[]{71,261}:new ushort[]{71}));
                Check.Equal((byte)1,sent[0].Class);Check.Equal(33,sent[0].Body.Length);
                if(scenario.Notice is {} notice){Check.Equal((byte)0,sent[1].Class);Check.Bytes([notice],sent[1].Body);}
            }
        }
        static WirePacket Packet(ushort opcode,byte[] body,ushort sequence)
            =>PacketCodec.Decode(PacketCodec.EncodeGame(PacketDirection.ClientToServer,1,opcode,sequence,body),
                TransportKind.Game,PacketDirection.ClientToServer);
    }
}
