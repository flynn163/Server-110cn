using System.Buffers.Binary;
using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

public static partial class Client110LegionPreBakalTests
{
    private static async Task LegionPartyPortrait()
    {
        foreach (var (channel, town, partyType, selector) in new (int, ushort, byte, byte)[]
        {
            (81,146,16,23),
            (84,160,18,28),
            (91,178,20,36)
        })
        {
            await using var f = await MultiPlayerLegionFixture.CreateAsync(2, channel, town, 2, new(), []);
            var session = f.Sessions[1];
            var assets = session.Snapshot.Get<LocalAssetsSnapshot>()!;
            var account = session.Snapshot.Get<LocalAccountSnapshot>()!;
            var c = account.Selected!;
            c = c with { Gameplay = c.Gameplay with { Progression = c.Gameplay.Progression with { Fatigue = 0, FatigueLimit = 188 } } };
            var read = f.PartyWorld.ReadLegionProgress!;
            f.PartyWorld.ReadLegionProgress = (member, actualChannel) =>
            {
                Check.Equal(channel,actualChannel);
                Check.Equal(((ushort)0,(byte)0),read(member,actualChannel));
                return member.Character == c.Id ? ((ushort)2,(byte)2) : default;
            };
            await session.SubmitAsync(new SeedStateCommand(assets, account with { Selected=c, Characters=[c] }));
            ushort seq = 1;
            for (int i=0;i<2;i++) await f.SendAsync(i,2,BuildUdpRegister((ushort)(8201+i)),seq++);
            Check.Equal("LocalPartyCreated",(await f.SendAsync(0,12,BuildC12LegionParty(partyType),seq++)).Outcome);
            Check.Equal("LocalPartyInvited",(await f.SendAsync(0,10,new PacketWriter().U16(c.Id).U8(0).U32(0).U16(0).U32(0).Bytes(),seq++)).Outcome);
            Check.Equal("LocalPartyJoined",(await f.SendAsync(1,11,new PacketWriter().U16(f.Characters[0].Id).U8(0).U32(0).Bytes(),seq++)).Outcome);
            byte[] expected = [selector,2,0,0,0,(byte)(channel==81?4:3), 0,0,156,0,0,0,0,0,0,0,0,0,
                .. channel==81 ? new byte[2] : Array.Empty<byte>(), 188,0,188,0,2,0,0,0,1,0,0,0,
                .. channel==81 ? new byte[2] : Array.Empty<byte>()];
            for(int i=0;i<2;i++)
            {
                byte[] body = f.Sent[i].Last(p=>p.Class==0&&p.Opcode==9).Body;
                Check.True(body.AsSpan().EndsWith(expected), $"Channel {channel}, receiver {i}, N9 tail {Convert.ToHexString(body.AsSpan(^expected.Length))}");
            }
        }
    }

    private static async Task PreBakalGhostDragon(bool ghostReports)
    {
        var start = new LocalDungeonRoom(0, 3, 100007870, [], 15);
        var boss = new LocalDungeonRoom(2, 1, 100007900, [new(109014950, 140, 3)], 15);
        var next = new LocalDungeonRoom(2, 2, 100007896, [], 15);
        var definition = new LocalDungeonDefinition(100003219, 1, 0, 6, 6, start)
        {
            Rooms = [start, boss, next], ResourceHash = SampleHash, EntryFatigueCost = 0, RoomFatigueCost = 0,
            DisableDrops = true, DisableExperience = true, DisableClearReward = true, UsesOrdinaryRewards = false,
            UsesOrdinaryMonsterDrops = false, ExperienceMultiplier = 0
        };
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var f = await MultiPlayerLegionFixture.CreateAsync(2, 83, 161, 2,
            new() { [(339, 100003219)] = definition }, [], preBakalStartCountdownMs: 50,
            onRouteResult: (_, outcome) => { if (outcome == "Client110PreBakalCountdownAutoEntered") entered.TrySetResult(); });
        ushort seq = 1;
        for (int i = 0; i < 2; i++) await f.SendAsync(i, 2, BuildUdpRegister((ushort)(8201 + i)), seq++);
        Check.Equal("LocalPartyCreated", (await f.SendAsync(0, 12, BuildC12LegionParty(17), seq++)).Outcome);
        Check.Equal("LocalPartyInvited", (await f.SendAsync(0, 10, new PacketWriter().U16(f.Characters[1].Id).U8(0).U32(0).U16(0).U32(0).Bytes(), seq++)).Outcome);
        Check.Equal("LocalPartyJoined", (await f.SendAsync(1, 11, new PacketWriter().U16(f.Characters[0].Id).U8(0).U32(0).Bytes(), seq++)).Outcome);
        await f.SendAsync(0, 2064, [], seq++);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        LocalDungeonState Run(int i) => f.Sessions[i].Snapshot.Get<LocalDungeonState>()!;
        for (int i = 0; i < 2; i++)
        {
            await f.SendAsync(i, 37, new byte[8], seq++);
            await f.Sessions[i].SubmitAsync(new SeedStateCommand(Run(i) with
            {
                Room = boss, InitializedRooms = Run(i).InitializedRooms.Add((boss.X, boss.Y))
            }));
        }
        var death = new PacketWriter().U16(300).U16(200).U16(0).Bytes();
        var coin = new PacketWriter().U16(f.Characters[1].Id).Bytes();
        Check.Equal("LocalRevivalDead", (await f.SendAsync(1, 40, death, seq++)).Outcome);
        var dead = Run(1);
        await f.Sessions[1].SubmitAsync(new SeedStateCommand(dead with
        {
            Death = dead.Death! with { Started = System.Diagnostics.Stopwatch.GetTimestamp() - 19 * System.Diagnostics.Stopwatch.Frequency }
        }));
        f.ClearAll();
        if (!ghostReports)
        {
            Check.Equal("LocalRevivalRevived", (await f.SendAsync(1, 41, coin, seq++)).Outcome);
            Check.True(f.Sent[0].Any(p => p.Opcode == 2290 && p.Body[0xf2] == 1));
            await f.SendAsync(1, 41, coin, seq++);
            Check.Equal(4, (int)f.Store.AssetsFor(f.Characters[1].Id).Coin);
            Check.Equal("LocalRevivalDead", (await f.SendAsync(1, 40, death, seq++)).Outcome);
            f.ClearAll();
        }
        ushort actor = LocalDungeonNavigation.SceneActorBase(Run(0));
        var body = new byte[Client110DungeonPackets.MonsterKillBaseBytes];
        BinaryPrimitives.WriteUInt32LittleEndian(body, actor);
        BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(4), f.Characters[0].Id);
        var result = await f.SendAsync(ghostReports ? 1 : 0, 39, body, seq++);
        Check.True(result.Outcome == "LocalDungeonCombatAccepted", result.Outcome + " " + result.Detail);
        for (int i = 0; i < 2; i++)
        {
            Check.True(Run(i).ClearedRooms.Contains((1, 0)), $"Dragon kill must clear the whole zone for both members, actor={actor}, live={Run(0).DeadActors.Contains(actor)}, ghost={Run(1).DeadActors.Contains(actor)}");
            Check.True(Run(i).Death is null && !Run(i).DungeonCleared, "Only the first dragon died");
            Check.True(f.Sent[i].Any(p => p.Opcode == 38 && BinaryPrimitives.ReadUInt16LittleEndian(p.Body) == actor));
        }
        Check.True(f.Sent[1].Any(p => p.Opcode == 32 && p.Body[2] == 1));
        Check.Equal(ghostReports ? 5 : 4, (int)f.Store.AssetsFor(f.Characters[1].Id).Coin);
        f.ClearAll();
        Check.Equal("LocalDungeonCombatReplay", (await f.SendAsync(1, 39, body, seq++)).Outcome);
        Check.True(f.Sent[1].All(p => p.Opcode != 32));
        var move = new byte[118]; move[0] = 2; move[1] = 2;
        await f.SendAsync(0, 45, move, seq++);
        for (int i = 0; i < 2; i++) Check.Equal((byte)2, Run(i).Room!.Y);
    }

    private static async Task PreBakalTwoPlayerFirstCombatRoom()
    {
        foreach(int killer in new[]{0,1})
        {
            var start=new LocalDungeonRoom(0,3,100007870,[],15);
            var fight=new LocalDungeonRoom(1,3,100007871,[new(109015120,140,0),new(109015123,140,0),
                new(109015123,140,0),new(109015123,140,0),new(109015120,140,0)],15);
            var next=new LocalDungeonRoom(2,3,100007872,[],15);
            var definition=new LocalDungeonDefinition(100003219,1,0,6,6,start)
            {
                Rooms=[start,fight,next],ResourceHash=SampleHash,EntryFatigueCost=0,RoomFatigueCost=0,
                DisableDrops=true,DisableExperience=true,DisableClearReward=true,UsesOrdinaryRewards=false,
                UsesOrdinaryMonsterDrops=false,ExperienceMultiplier=0
            };
            var entered=new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            await using var f=await MultiPlayerLegionFixture.CreateAsync(2,83,161,2,
                new(){[(339,100003219)]=definition},[],preBakalStartCountdownMs:50,
                onRouteResult:(_,outcome)=>{if(outcome=="Client110PreBakalCountdownAutoEntered")entered.TrySetResult();});
            ushort sequence=1;
            for(int i=0;i<2;i++)await f.SendAsync(i,2,BuildUdpRegister((ushort)(8201+i)),sequence++);
            Check.Equal("LocalPartyCreated",(await f.SendAsync(0,12,BuildC12LegionParty(17),sequence++)).Outcome);
            Check.Equal("LocalPartyInvited",(await f.SendAsync(0,10,new PacketWriter().U16(f.Characters[1].Id).U8(0).U32(0).U16(0).U32(0).Bytes(),sequence++)).Outcome);
            Check.Equal("LocalPartyJoined",(await f.SendAsync(1,11,new PacketWriter().U16(f.Characters[0].Id).U8(0).U32(0).Bytes(),sequence++)).Outcome);
            await f.SendAsync(0,2064,[],sequence++);
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
            for(int i=0;i<2;i++)await f.SendAsync(i,37,new byte[8],sequence++);
            var leader=f.Sessions[0].Snapshot.Get<LocalDungeonState>()!;
            var follower=f.Sessions[1].Snapshot.Get<LocalDungeonState>()!;
            Check.Equal(leader.RunId,follower.RunId);Check.Equal(leader.ActorFirst,follower.ActorFirst);
            async Task Move(int member,byte x,byte y)
            {
                f.ClearAll();var body=new byte[118];body[0]=x;body[1]=y;
                var result=await f.SendAsync(member,45,body,sequence++);
                Check.True(f.Sent[member].Any(p=>p.Class==1&&p.Opcode==45&&p.Body[0]==1),result.Outcome+" "+result.Detail);
                for(int i=0;i<2;i++)
                {
                    Check.Equal((x,y),(f.Sessions[i].Snapshot.Get<LocalDungeonState>()!.Room!.X,f.Sessions[i].Snapshot.Get<LocalDungeonState>()!.Room!.Y));
                    await f.SendAsync(i,37,new byte[8],sequence++);
                }
            }
            await Move(0,1,3);
            ushort first=LocalDungeonNavigation.SceneActorBase(f.Sessions[killer].Snapshot.Get<LocalDungeonState>()!);
            for(int index=0;index<5;index++)
            {
                f.ClearAll();
                var body=new byte[102];
                BinaryPrimitives.WriteUInt32LittleEndian(body,(uint)(first+index));
                BinaryPrimitives.WriteUInt16LittleEndian(body.AsSpan(4),f.Characters[1-killer].Id);
                body[30]=2;
                for(int member=0;member<2;member++)
                {
                    var row=body.AsSpan(31+14*member,14);
                    BinaryPrimitives.WriteUInt16LittleEndian(row,0x0111);
                    BinaryPrimitives.WriteUInt16LittleEndian(row[2..],f.Characters[member].Id);
                    BinaryPrimitives.WriteUInt64LittleEndian(row[4..],(ulong)(1000+member));
                    BinaryPrimitives.WriteUInt16LittleEndian(row[12..],1);
                }
                var result=await f.SendAsync(killer,39,body,sequence++);
                Check.Equal("LocalDungeonCombatAccepted",result.Outcome);
                for(int member=0;member<2;member++)
                {
                    Check.True(f.Sessions[member].Snapshot.Get<LocalDungeonState>()!.DeadActors.Contains((ushort)(first+index)));
                    Check.True(f.Sent[member].Any(packet=>packet.Class==0&&packet.Opcode==38&&packet.Body.Length==9
                        &&BinaryPrimitives.ReadUInt16LittleEndian(packet.Body)==first+index),
                        $"Member{member} needs the native death confirmation even when only member{killer} reports C39");
                    Check.True(f.Sent[member].All(packet=>packet.Opcode!=31),"An ordinary first-room kill cannot send dungeon completion");
                }
                var assets=f.Store.AssetsFor(f.Characters[1-killer].Id);
                var replay=await f.SendAsync(1-killer,39,body,sequence++);
                Check.Equal("LocalDungeonCombatReplay",replay.Outcome);
                Check.Equal(assets.Revision,f.Store.AssetsFor(f.Characters[1-killer].Id).Revision);
            }
            for(int member=0;member<2;member++)
                Check.True(f.Sessions[member].Snapshot.Get<LocalDungeonState>()!.ClearedRooms.Contains((1,3)));
            await Move(killer,2,3);
        }
    }
    private static Task PreBakalNamedMapsAndDynamicActorRanges()
    {
        const string source = "[maze info]\n[map specification]\n`map` 1 2 100007894 `map` 4 3 100007875 `map` 1 4 100007883 `map` 4 2 100007874\n[/map specification]";
        string selected = LocalDungeonCatalog.SelectPreBakalNamedRoomMaps(source);
        Check.True(selected.Contains("`map` 1 2 100007903"));
        Check.True(selected.Contains("`map` 4 3 100007901"));
        Check.True(selected.Contains("`map` 1 4 100007902"));
        Check.True(selected.Contains("`map` 4 2 100007874"), "Only the actual named board cells change maps");

        var start = new LocalDungeonRoom(0, 3, 100007870u, []);
        var corridor = new LocalDungeonRoom(2, 2, 100007896u, [new(109015120u, 140, 0)]);
        var boss = new LocalDungeonRoom(2, 5, 100007891u, [new(109015103u, 140, 3)]);
        var definition = new LocalDungeonDefinition(100003219u, 1, 0, 6, 6, start) { Rooms = [start, corridor, boss] };
        var run = new LocalDungeonState(Guid.NewGuid(), 1, 1, LocalDungeonPhase.Ready, 339, [], definition, 1)
        { Room = boss, ActorFirst = 402 };
        ushort originalBossActor = LocalDungeonNavigation.SceneActorBase(run);
        var device = new LocalDungeonMonster(109015128u, 140, 0) { NativeSpawnIndex = 10001u };
        var brute = new LocalDungeonMonster(109015119u, 140, 0) { NativeSpawnIndex = 10000u };
        var populated = corridor with { Monsters = corridor.Monsters.AddRange(ImmutableArray.Create(brute, device)) };
        var updated = definition with { Rooms = [start, populated, boss] };
        Check.Equal(originalBossActor, LocalDungeonNavigation.SceneActorBase(run with { Definition = updated }));
        ushort targetBase = LocalDungeonNavigation.SceneActorBase(run with { Definition = updated, Room = populated });
        Check.True(targetBase + populated.Monsters.Length <= originalBossActor,
            "The two event actors cannot overlap a later room or shift its permanent death identity");
        var ordinary = definition with { Id = 11u };
        Check.Equal(2, LocalDungeonNavigation.LayoutFor(ordinary).ActorCount);
        return Task.CompletedTask;
    }
}
