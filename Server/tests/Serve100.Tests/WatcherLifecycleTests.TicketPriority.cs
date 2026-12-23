using System.Buffers.Binary;
using System.Collections.Immutable;
using System.Text.Json;
using Serve100.Game;

namespace Serve100.Tests;

internal static partial class WatcherLifecycleTests
{
    private sealed partial class Harness
    {
        public void SeedAdmission(LocalWatcherTickets tickets,params LocalItemAsset[] items)
        {
            Definition=Definition with {Watcher=Definition.Watcher! with {Tickets=tickets}};
            Fixture.Assets=Assets with {Items=items.ToImmutableArray()};
            ((Client110BakalRaidTests.InMemoryBakalMailStore)Fixture.AssetsStore).Seed(Account,Assets);
        }
    }

    private static async Task WithWatcherExpiry(bool fixedOff,bool allOff,Func<Task> test)
    {
        bool oldFixed=LocalFixedExpirationPolicy.DisableFixedExpirations;
        bool oldAll=LocalFixedExpirationPolicy.DisableAllItemExpirations;
        try
        {
            LocalFixedExpirationPolicy.DisableFixedExpirations=fixedOff;
            LocalFixedExpirationPolicy.DisableAllItemExpirations=allOff;
            await test();
        }
        finally
        {
            LocalFixedExpirationPolicy.DisableFixedExpirations=oldFixed;
            LocalFixedExpirationPolicy.DisableAllItemExpirations=oldAll;
        }
    }

    private static LocalItemAsset TicketStack(LocalItemTemplate template,ushort slot,uint count,long? expiry=null)
    {
        byte[] raw=new byte[119];
        if(expiry is {} end)BinaryPrimitives.WriteInt32LittleEndian(raw.AsSpan(56,4),checked((int)end));
        return new(Guid.NewGuid(),template,count,0,slot,new(0,0,ExpiresAt:expiry),raw.ToImmutableArray(),[]);
    }

    private static async Task<LocalWatcherTicketSelection> AdmitAndReplay(Harness h)
    {
        await h.Select();
        var entry=Enter(h.Definition.Id);
        var outcome=await h.Commit(entry);
        Check.True(outcome.Result==LocalDungeonStatus.EntryStarted,outcome.Reason??"Expected Watcher admission");
        LocalWatcherRules.RequireEntry(h.Assets,h.Run);
        var receipt=h.Assets.Receipts[LocalWatcherRules.EntryKey(h.Run.RunId)];
        var input=JsonSerializer.Deserialize<LocalWatcherEntryInput>(receipt.Input)!;
        long revision=h.Assets.Revision;
        Check.Equal(LocalDungeonStatus.EntryReplay,(await h.Commit(entry)).Result);
        Check.Equal(revision,h.Assets.Revision);
        Check.Equal(input.Run,h.Run.RunId);
        return input.Tickets;
    }

    private static async Task WatcherTimedPass()
    {
        await using var h=Harness.RetryRoom(LocalWatcherRules.Dungeon);
        long now=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var old=h.Pass with {PvfGiftItem=true,ResourceExpiration=now-3600};
        var timed=h.Pass with {TemplateId=10323336,ResourceHash=new('9',64),PvfGiftItem=true,RelativeLifetimeSeconds=86400};
        var active=TicketStack(timed,122,1,now+3600);
        var tickets=h.Definition.Watcher!.Tickets;
        h.SeedAdmission(tickets with {Passes=tickets.Passes.Add(new(timed.TemplateId,timed.ResourceHash,false))},
            TicketStack(old,121,1,now-3600),active);
        var paid=await AdmitAndReplay(h);
        Check.Equal(active.InstanceId,paid.Debits.Single().InstanceId);
        Check.Equal(1u,h.Count(old.TemplateId));
        Check.Equal(0u,h.Count(timed.TemplateId));
    }

    private static async Task TerminalStoneOrder()
    {
        await using var h=Harness.RetryRoom(LocalWatcherRules.EndGuide);
        long now=DateTimeOffset.UtcNow.ToUnixTimeSeconds();
        var extra=h.Stone with {TemplateId=10319281,ResourceHash=new('8',64),PvfGiftItem=true,RelativeLifetimeSeconds=86400};
        var first=TicketStack(extra,122,18,now+3600);
        var second=TicketStack(extra,123,16,now-3600);
        var tickets=h.Definition.Watcher!.Tickets with {ExtraStones=[new(extra.TemplateId,extra.ResourceHash,false)]};
        h.SeedAdmission(tickets,TicketStack(h.Stone,121,27),first,second);
        var paid=await AdmitAndReplay(h);
        Check.Equal(2,paid.Debits.Length);
        Check.Equal(first.InstanceId,paid.Debits[0].InstanceId);
        Check.Equal(18u,paid.Debits[0].Count);
        Check.Equal(second.InstanceId,paid.Debits[1].InstanceId);
        Check.Equal(9u,paid.Debits[1].Count);
        Check.Equal(7u,h.Assets.Items.Single(row=>row.InstanceId==second.InstanceId).Count);
        Check.Equal(27u,h.Count(h.Stone.TemplateId));
        Check.Equal(0,LocalWatcherGaugeRules.Read(h.Account.Selected!.Gameplay));
    }

    private static async Task WatcherExpiryGuards()
    {
        await using var h=Harness.RetryRoom(LocalWatcherRules.Dungeon);
        var now=DateTimeOffset.UtcNow;
        var tickets=h.Definition.Watcher!.Tickets;
        var timed=h.Pass with {PvfGiftItem=true,RelativeLifetimeSeconds=86400};
        var expired=TicketStack(timed,121,1,now.ToUnixTimeSeconds());
        var live=TicketStack(timed,122,1,now.ToUnixTimeSeconds()+3600);
        var reusable=TicketStack(h.Reusable,123,1);
        Check.True(!LocalWatcherTicketRules.TrySelect(h.Assets with {Items=[expired]},tickets,now,out _));
        Check.True(LocalWatcherTicketRules.TrySelect(h.Assets with {Items=[expired,live]},tickets,now,out var chosen));
        Check.Equal(live.InstanceId,chosen.Debits.Single().InstanceId);
        h.SeedAdmission(tickets,expired,live,reusable);
        var paid=await AdmitAndReplay(h);
        Check.True(paid.Debits.IsEmpty && paid.ReusablePass?.InstanceId==reusable.InstanceId);
        Check.Equal(2u,h.Count(timed.TemplateId));
        Check.Equal(1u,h.Count(h.Reusable.TemplateId));
    }
}
