using System.Buffers;
using System.Collections.Immutable;
using System.Diagnostics;
using System.Text.Json;
using Serve100.Game;

namespace Serve100.Tests;

internal static partial class GameplayProfileEqualityTests
{
    private static Task RichProfileComparison()
    {
        string hash=new('A',64);
        var template=new LocalItemTemplate(120,LocalItemKind.Equipment,9,64,14,1,45,1,1,hash)
            {WornSlotIsNative=true,WeaponQualification=new(true,[new(0,12)])};
        var asset=new LocalItemAsset(Guid.NewGuid(),template,1,0,9,
            new(123,45){Mythology=new(hash,3,1,2,3)},ImmutableArray.CreateRange(new byte[119]),[]);
        var mail=new LocalMail(1,"rich-mail","fingerprint","sender","title","body",0,1,[new(1,asset)]);
        var special=Enumerable.Range(0,80).Select(i=>new LocalSpecialAsset(Guid.NewGuid(),
            new((uint)(1000+i),LocalSpecialItemKind.Avatar,0,100,1,1,hash),1,(ushort)i,new(123,100),
            ImmutableArray.CreateRange(new byte[153]),new(Guid.NewGuid(),ImmutableArray.CreateRange(new byte[10]),
                ImmutableArray.CreateRange(new byte[9]),0))).ToImmutableArray();
        var left=Profile() with {Mailbox=new([mail],ImmutableDictionary<string,LocalMailDeliveryReceipt>.Empty),
            CharacterRename=LocalCharacterRenameState.Empty,SpecialAssets=new(special),
            EquipmentSpecificity=new LocalEquipmentSpecificitySelection(1,1001,1002,0,0,0,0)};
        var cold=Clone(left);
        var changedCore = new byte[153];
        changedCore[7] = 42;
        var variants=new[]{cold,cold with {Progression=cold.Progression with {Experience=1}},
            cold with {CharacterRename=new(1,2,3,4)},
            cold with {SpecialAssets=new(special.SetItem(0,special[0] with {Core153=ImmutableArray.CreateRange(changedCore)}))},
            cold with {SpecialAssets=new(special.SetItem(0,special[0] with {Core153=default}))},
            cold with {Mailbox=cold.Mailbox with {Mails=[mail with {Gold=1}]}},
            cold with {Mailbox=cold.Mailbox with {Mails=[mail with {Attachments=[new(1,asset with
                {Template=template with {WornSlotIsNative=false}})]}]}},
            cold with {Mailbox=cold.Mailbox with {Mails=[mail with {Attachments=[new(1,asset with
                {Attributes=asset.Attributes with {Mythology=new(hash,4,1,2,3,4)}})]}]}}};
        foreach(var candidate in variants)Check.Equal(Oracle(left,candidate),LocalItemRules.SameProfile(left,candidate));
        // Frozen templates distinguish an omitted flag from explicit false in JSON.
        var explicitFalse=cold with {Mailbox=cold.Mailbox with {Mails=[mail with {Attachments=[new(1,asset with
            {Template=template with {AccountMaterialInventory=false}})]}]}};
        Check.False(Oracle(left,explicitFalse));
        Check.False(LocalItemRules.SameProfile(left,explicitFalse));
        Check.True(LocalItemRules.SameProfile(explicitFalse,Clone(explicitFalse)));
        var defaultCoreLeft=left with {SpecialAssets=new(special.SetItem(0,special[0] with {Core153=default}))};
        var defaultCoreRight=cold with {SpecialAssets=new(special.SetItem(0,special[0] with {Core153=default}))};
        Check.Equal(Oracle(defaultCoreLeft,defaultCoreRight),LocalItemRules.SameProfile(defaultCoreLeft,defaultCoreRight));

        // Newly supported derived getters must not hide serializer failures in
        // their own dependencies, even after an earlier experience difference.
        foreach(var invalid in new[]{mail with {Attachments=default},mail with {Attachments=[new(1,asset with
            {Template=template with {WeaponQualification=new(true,default)}})]}})
        {
            var broken=left with {Mailbox=left.Mailbox with {Mails=[invalid]}};
            var different=broken with {Progression=broken.Progression with {Experience=1}};
            Exception? expected=null,actual=null;
            try{Oracle(broken,different);}catch(Exception error){expected=error;}
            try{LocalItemRules.SameProfile(broken,different);}catch(Exception error){actual=error;}
            Check.True(expected is not null,"Invalid derived-field dependencies must fail JSON serialization");
            Check.Equal(expected!.GetType(),actual?.GetType());
        }

        var changed=left with {Progression=left.Progression with {Experience=1}};
        Func<bool> legacy=()=>LocalGameplayJsonEquality.Same(left,changed,ArrayPool<byte>.Shared,4096);
        Func<bool> current=()=>LocalItemRules.SameProfile(left,changed);
        for(int i=0;i<4;i++){Check.True(!legacy());Check.True(!current());}
        var old=Measure(legacy);var next=Measure(current);
        Console.WriteLine($"RICH_PROFILE bytes={JsonSerializer.SerializeToUtf8Bytes(left).Length} comparisons=16 legacyBytes={old.Bytes} currentBytes={next.Bytes} legacyMs={old.Ms:F3} currentMs={next.Ms:F3}");
        Check.True(next.Bytes < old.Bytes / 10,
            $"Rich profile equality with CompactImmutableByteArrayJsonConverter must stay on the fast structural path (legacyBytes={old.Bytes}, currentBytes={next.Bytes})");
        // Timing is diagnostic: the complete TCP A/B workload owns the latency
        // claim. Structural boxing can allocate more than the pooled JSON path.
        return Task.CompletedTask;

        static (long Bytes,double Ms) Measure(Func<bool> comparison)
        {
            long before=GC.GetAllocatedBytesForCurrentThread();var watch=Stopwatch.StartNew();
            for(int i=0;i<16;i++)Check.True(!comparison());
            return(GC.GetAllocatedBytesForCurrentThread()-before,watch.Elapsed.TotalMilliseconds);
        }
    }
}
