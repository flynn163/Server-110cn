using System.Buffers.Binary;
using Serve100.Game;
using Serve100.Host;
using Serve100.Protocol;

namespace Serve100.Tests;

internal static partial class LocalRaidRecruitDeliveryTests
{
 static IEnumerable<(string,Func<Task>)> RosterChannelCases()
 {
  foreach(var (kind,type,guide) in new (LocalChannelKind,byte,bool)[]{
   (LocalChannelKind.Anton,0,false),(LocalChannelKind.Luke,1,false),
   (LocalChannelKind.Fiendwar,2,false),(LocalChannelKind.Fiendwar,2,true),
   (LocalChannelKind.Prey,3,false),(LocalChannelKind.Prey,3,true),
   (LocalChannelKind.Siroco,6,false),(LocalChannelKind.Siroco,6,true),(LocalChannelKind.SirocoGuide,6,true),
   (LocalChannelKind.Ozma,7,false),(LocalChannelKind.Ozma,7,true),(LocalChannelKind.OzmaGuide,7,true)})
   yield return($"raid creator roster and directory accept {kind} type {type} {(guide?"Guide":"Normal")} before ACK656",
    ()=>CreateOnChannel(kind,type,guide));
  yield return("raid metadata rejects mismatched channel pairs and retains real roster requirements",InvalidRosterChannels);
  yield return("raid recruitment visibility includes Anton Luke and Fiendwar with actual private membership",RecruitmentVisibility);
 }

 static LocalRaidLobbyDefinition RosterLobby(LocalChannelKind kind,byte type)
 {
  byte channel=LocalRaidLobbyRules.ChannelType(kind);
  var definition=LocalSpecialChannelRules.Find(channel)??(kind==LocalChannelKind.SirocoGuide
   ?LocalSpecialChannelRules.SirocoGuideChannel:LocalSpecialChannelRules.OzmaGuideChannel);
  return new(type,channel,definition.MinimumLevel,definition.RequiredQuest,
   new(definition.Town,definition.LobbyArea,820,200,5),new(definition.Town,(ushort)(definition.LobbyArea+1),900,260,5),
   767,768,1,4,true,false,new('A',64)){SingleEntryCosts=[new(501,1)]};
 }

 static async Task CreateOnChannel(LocalChannelKind kind,byte type,bool guide)
 {
  var rules=RosterLobby(kind,type);
  await using var f=new Fixture(channelKind:kind,rules:rules);
  var leader=await f.Add(1);var observer=await f.Add(2);
  var context=leader.Context with {SendAsync=(raw,token)=>leader.Sender.Send(raw,null,token)};
  var handler=LocalRaidModule.Routes([],f.Delivery).Single(row=>row.Key.Opcode==656).Value;
  var body=new PacketWriter().U8(type).Block([82,65,73,68]).U8(guide?(byte)1:(byte)0).U8(0).U8(0).U8(7).Bytes();
  var packet=new WirePacket(TransportKind.Game,PacketDirection.ClientToServer,1,656,31,false,body,[]);
  var result=await handler.HandleAsync(packet,context,default);
  True(result.Outcome=="LocalRaidCreated","valid creator failed for "+kind);
  var frames=leader.Sender.Snapshot();
  int roster=frames.FindIndex(frame=>frame.Opcode==578&&BinaryPrimitives.ReadUInt32LittleEndian(frame.Body.AsSpan(4))==0);
  int ack=frames.FindIndex(frame=>frame.Class==1&&frame.Opcode==656);
  uint id=1U|((uint)rules.ChannelType<<16);
  True(roster>=0&&ack>roster,"creator ACK arrived without the complete own roster");
  True(BinaryPrimitives.ReadUInt32LittleEndian(frames[roster].Body)==id,"own roster has wrong channel/index");
  Check.Bytes(new byte[]{1,(byte)id,(byte)(id>>8),(byte)(id>>16),(byte)(id>>24)},frames[ack].Body);
  Check.Equal((ushort)31,frames[ack].Sequence);
  var raid=f.Raids.FindRaid(leader.Identity)!;
  var metadata=LocalRaidSharedProjection.Metadata(raid);
  Check.Equal(type,metadata.RaidType);Check.Equal(leader.Identity.Uid,metadata.Leader.Id);
  Check.Equal(guide?(byte)1:(byte)0,metadata.Flags.SingleRaw);
  Check.Equal(guide?LocalRaidMode.Guide:LocalRaidMode.Normal,raid.Mode);
  f.Delivery.Publish();
  await Until(()=>observer.Sender.Snapshot().Any(frame=>frame.Opcode==577&&BinaryPrimitives.ReadUInt32LittleEndian(frame.Body)==1),
   "public directory omitted the created raid");
  True(observer.Sender.Has(2),"public directory omitted the real leader actor");
  Check.Equal(raid.RaidId,f.Raids.Directory(observer.Identity).Single().RaidId);
  var rows=LocalRaidSharedProjection.Rows(f.Raids.Directory(observer.Identity));
  Check.Equal((byte)1,rows.Single().ListRaw110);
  Check.Equal(leader.Identity.Uid,LocalRaidSharedProjection.Members(raid).Single().Id);
  True(leader.Closed==0&&observer.Closed==0,"valid roster closed a healthy connection");
 }

 static async Task InvalidRosterChannels()
 {
  await using var f=new Fixture();var leader=await f.Add(1);
  var created=await f.Raids.CreateAsync(leader.Identity,Create());var valid=created.Raid!;
  void Reject(LocalSharedRaid candidate)
  {
   try{LocalRaidSharedProjection.Metadata(candidate);}
   catch(ProtocolException){return;}
   throw new InvalidOperationException("invalid recruiting projection was accepted");
  }
  foreach(var channel in new[]{19,54,63,66,69,71,72,73,74,75,251,252})
   Reject(valid with {ChannelId=channel,ChannelType=checked((byte)channel)});
  foreach(var (channel,type) in new (byte,byte)[]{(23,0),(32,1),(45,2),(50,3),(67,6),(68,6),(76,7),(78,7)})
   foreach(byte wrong in new byte[]{0,1,2,3,6,7}.Where(candidate=>candidate!=type))
    Reject(valid with {ChannelId=channel,ChannelType=channel,RaidType=wrong});
  Reject(valid with {ChannelType=67});
  Reject(valid with {ChannelId=68,ChannelType=68,RaidType=6,Mode=LocalRaidMode.Normal});
  Reject(valid with {ChannelId=78,ChannelType=78,RaidType=7,Mode=LocalRaidMode.Normal});
  Reject(valid with {Index=0});Reject(valid with {Phase=LocalRaidPhase.Running});
  Reject(valid with {Members=[]});Reject(valid with {Members=[valid.Members[0],valid.Members[0]]});
  Reject(valid with {Leader=leader.Identity with {Uid=999}});
 }

 static async Task RecruitmentVisibility()
 {
  foreach(var (kind,type) in new (LocalChannelKind,byte)[]{(LocalChannelKind.Anton,0),(LocalChannelKind.Luke,1),(LocalChannelKind.Fiendwar,2),
   (LocalChannelKind.Prey,3),(LocalChannelKind.Siroco,6),(LocalChannelKind.SirocoGuide,6),(LocalChannelKind.Ozma,7),(LocalChannelKind.OzmaGuide,7)})
  {
   var rules=RosterLobby(kind,type);await using var f=new Fixture(channelKind:kind,rules:rules);
   var leader=await f.Add(1);var outsider=await f.Add(2);var otherLeader=await f.Add(3);
   True(LocalTownVisibility.IndexedRaidChannel(rules.ChannelType),"supported raid absent from visibility index");
   Guid? Audience(Player player)
   {var snapshot=player.Session.Snapshot;return LocalTownVisibility.RaidAudience(snapshot,snapshot.Get<LocalAccountSnapshot>()!,snapshot.Get<LocalChannelState>()!,rules.ChannelType);}
   Check.Equal<Guid?>(Guid.Empty,Audience(leader));
   var context=leader.Context with {SendAsync=(raw,token)=>leader.Sender.Send(raw,null,token)};
   var menu=LocalRaidModule.Routes([],f.Delivery).Single(route=>route.Key.Opcode==10).Value;
   var menuBody=new PacketWriter().U16(outsider.Identity.Uid).U8(15).U32(0).U16(0).U32(0).Bytes();
   var menuPacket=new WirePacket(TransportKind.Game,PacketDirection.ClientToServer,1,10,72,false,menuBody,[]);
   var menuResult=await menu.HandleAsync(menuPacket,context,default);
   Check.Equal("LocalNearbyMenuQueued",menuResult.Outcome);
   Check.Bytes([1],leader.Sender.Last(10).Body);
   True(leader.Sender.Has(7),"same-scene raid menu was lost");
   var request=new LocalRaidCreateCommand(type,[82],LocalRaidLobbyRules.IsGuideChannel(rules.ChannelType)?(byte)1:(byte)0,0,0,7);
   var created=await f.Raids.CreateAsync(leader.Identity,request);
   var other=await f.Raids.CreateAsync(otherLeader.Identity,request with {TitleBytes=[83]});
   True(created.Status==LocalRaidRecruitStatus.Created,"visibility fixture create failed");
   True(other.Status==LocalRaidRecruitStatus.Created,"second visibility fixture create failed");
   await leader.Session.SubmitAsync(new LocalRaidRefreshCommand());
   await otherLeader.Session.SubmitAsync(new LocalRaidRefreshCommand());
   await f.Change(leader,area:rules.WaitingPoint.Area);await f.Change(outsider,area:rules.WaitingPoint.Area);
   await f.Change(otherLeader,area:rules.WaitingPoint.Area);
   Check.Equal<Guid?>(created.Raid!.RaidId,Audience(leader));
   Check.Equal<Guid?>(other.Raid!.RaidId,Audience(otherLeader));
   True(Audience(leader)!=Audience(otherLeader),"separate raids share a private audience");
   Check.Equal<Guid?>(null,Audience(outsider));
   var rejected=await menu.HandleAsync(menuPacket,context,default);
   Check.Equal("LocalNearbyMenuRejected",rejected.Outcome);
   Check.Bytes([0,0,0,15],leader.Sender.Last(10).Body);
   True(leader.Closed==0,"Rejecting an outsider must not close the connection");
   if(type==2)
   {
    foreach(int area in new[]{3,31,33,43}){await f.Change(leader,area:area);Check.Equal<Guid?>(created.Raid.RaidId,Audience(leader));}
    foreach(int area in new[]{0,32,44}){await f.Change(leader,area:area);Check.Equal<Guid?>(null,Audience(leader));}
   }
   else {await f.Change(leader,area:99);Check.Equal<Guid?>(null,Audience(leader));}
  }
  foreach(int channel in new[]{19,54,63,66,69,71,72,73,74,75})
   True(!LocalTownVisibility.IndexedRaidChannel(channel),"unrelated channel acquired raid visibility");
 }
}
