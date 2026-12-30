using System.Collections.Immutable;
using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Tests;

internal static class Client110FateDifficultyTests
{
    public static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return ("110CN Fate difficulty thresholds use character level and actual sin spend",Thresholds);
        yield return ("110CN Fate difficulty selects and verifies five native layout pairs, preserving legacy runs",Routes);
        yield return ("110CN Fate difficulty rejects bypasses, recovery in the finale and broken layout graphs",InvalidLayouts);
    }

    public static IEnumerable<(string,Func<Task>)> FullCases()
    {
        if(Environment.GetEnvironmentVariable("DNF110_PROFILE_PATH") is {Length:>0} profile
            && Environment.GetEnvironmentVariable("DNF110_FATE_PVF_PATH") is {Length:>0} pvf)
            yield return ("110CN Fate difficulty actual PVF guarantees elite encounters on every path and preserves hidden rooms",()=>Actual(pvf,profile));
    }

    private static LocalFateDefinition Definition()
    {
        var original=FateRulesTests.Definition();
        var layouts=ImmutableDictionary.CreateBuilder<(int,int),LocalFateLayout>();
        for(int grid=0;grid<5;grid++)
        for(int preset=0;preset<5;preset++)
        {
            var nodes=ImmutableDictionary<int,LocalFateNode>.Empty
                .Add(0,new(0,1,[1])).Add(1,new(1,grid==0?2:4,[2])).Add(2,new(2,grid==2?4:2,[3]))
                .Add(3,new(3,5,[4])).Add(4,new(4,2,[5])).Add(5,new(5,3,[]));
            layouts.Add((grid,preset),new(grid,preset,nodes));
        }
        return original with
        {
            Layouts=layouts.ToImmutable(),SinPointLimit=77000,
            Sins=[new(5,2000),new(5,3000),new(5,3000),new(1,5000),new(1,5000),new(3,5000),new(3,4000)],
            Client110Rewards=new(original.Rewards,original.Rewards[0],original.Rewards[1])
        };
    }

    private static Task Thresholds()
    {
        var definition=Definition();
        var empty=LocalFateProfile.Empty;
        Check.Equal((byte)1,Client110FateDifficulty.Tier(110,empty,definition));
        foreach(var (ranks,spent,tier) in new (ImmutableArray<int>,int,byte)[]
            {([5,5,0,0,0,0,1],29000,1),([0,5,5,0,0,0,0],30000,2),([5,5,5,1,0,2,1],59000,2),
             ([5,5,5,1,1,2,0],60000,3),([5,5,5,1,1,3,3],77000,3)})
        {
            var profile=empty with {FullClears=1,Sins=ranks};
            Check.Equal(spent,LocalFateRules.SinSpent(profile,definition));
            Check.Equal(tier,Client110FateDifficulty.Tier(110,profile,definition));
            Check.Equal((byte)0,Client110FateDifficulty.Tier(110,profile,definition with {Client110Rewards=null}));
            foreach(byte level in new byte[]{100,101,109,111})Check.Equal((byte)0,Client110FateDifficulty.Tier(level,profile,definition));
        }
        return Task.CompletedTask;
    }

    private static Task Routes()
    {
        var definition=Definition();
        Client110FateDifficulty.ValidateLayouts(definition);
        foreach(var (tier,expected) in new (byte,int[])[]
            {(1,[0,0,0,0,0,0,1,4,1,4]),(2,[0,0,0,0,1,4,1,4,1,4]),(3,[0,0,1,4,1,4,1,4,2,0])})
        {
            var chosen=Client110FateDifficulty.ChoosePresets(definition,tier,_=>0);
            Check.True(chosen.SequenceEqual(expected));
            Client110FateDifficulty.ValidatePresets(definition,tier,chosen);
            Client110FateDifficulty.ValidatePresets(definition,tier,Client110FateDifficulty.ChoosePresets(definition,tier,n=>n-1));
            for(int i=0;i<5;i++)
            {
                var invalid=chosen.SetItem(2*i,1).SetItem(2*i+1,0);
                Check.Throws<InvalidDataException>(()=>Client110FateDifficulty.ValidatePresets(definition,tier,invalid));
            }
        }
        var old=FateRulesTests.Definition();
        var legacy=Client110FateDifficulty.ChoosePresets(old,0,n=>n-1);
        Check.True(legacy.SequenceEqual(LocalFateRules.ChoosePresets(old,n=>n-1)));
        Client110FateDifficulty.ValidatePresets(definition,0,legacy);
        Check.Throws<InvalidDataException>(()=>Client110FateDifficulty.ValidatePresets(definition,1,legacy));
        Check.Throws<InvalidDataException>(()=>Client110FateDifficulty.ValidatePresets(definition,4,legacy));
        Check.Throws<InvalidDataException>(()=>Client110FateDifficulty.ValidatePresets(definition,1,[]));
        Check.Throws<InvalidDataException>(()=>Client110FateDifficulty.ChoosePresets(definition,4,_=>0));
        Check.Throws<InvalidDataException>(()=>Client110FateDifficulty.ChoosePresets(old,1,_=>0));
        Check.Throws<InvalidDataException>(()=>Client110FateDifficulty.ChoosePresets(definition,2,n=>n));
        Check.Throws<InvalidDataException>(()=>Client110FateDifficulty.ChoosePresets(definition,3,_=>-1));
        return Task.CompletedTask;
    }

    private static Task InvalidLayouts()
    {
        var d=Definition();
        void Reject(LocalFateLayout changed)=>Check.Throws<InvalidDataException>(()=>
            Client110FateDifficulty.ValidateLayouts(d with {Layouts=d.Layouts.SetItem((changed.Grid,changed.Preset),changed)}));
        var elite=d.Layouts[(3,1)];
        Reject(elite with {Nodes=elite.Nodes.SetItem(0,new(0,1,[1,6])).Add(6,new(6,2,[2]){Hidden=true})});
        Reject(elite with {Nodes=elite.Nodes.SetItem(2,new(2,2,[1]))});
        Reject(elite with {Nodes=elite.Nodes.SetItem(2,new(2,3,[]))});
        Reject(elite with {Nodes=elite.Nodes.Remove(5)});
        var final=d.Layouts[(2,3)];
        Reject(final with {Nodes=final.Nodes.SetItem(3,new(3,6,[4]))});
        Reject(final with {Nodes=final.Nodes.SetItem(1,new(1,2,[2]))});
        Check.Throws<InvalidDataException>(()=>Client110FateDifficulty.ValidateLayouts(d with {Layouts=d.Layouts.Remove((2,0))}));
        return Task.CompletedTask;
    }

    private static Task Actual(string pvf,string profile)
    {
        using var provider=new PvfResourceProvider(pvf,profile,budgetPolicy:ResourceBudgetPolicy.Client110);
        var catalog=new LocalFateCatalog(provider);
        Check.Equal(1,catalog.Prepare());
        var d=catalog.Definition!;
        Check.Equal(77000,d.SinPointLimit);
        Check.Equal((byte)1,Client110FateDifficulty.Tier(110,LocalFateProfile.Empty,d));
        Client110FateDifficulty.ValidateLayouts(d);
        foreach(byte tier in new byte[]{1,2,3})
        {
            var possible=Enumerable.Range(0,5).Select(_=>new HashSet<(int,int)>()).ToArray();
            for(int draw=0;draw<5;draw++)
            {
                var pairs=Client110FateDifficulty.ChoosePresets(d,tier,n=>draw%n);
                Client110FateDifficulty.ValidatePresets(d,tier,pairs);
                for(int i=0;i<5;i++)possible[i].Add((pairs[2*i],pairs[2*i+1]));
            }
            Check.True(possible[0].Any(k=>d.Layouts[k].Nodes.Values.Any(n=>n is {Type:7,Hidden:true})));
            int minimum=0;
            for(int phase=0;phase<5;phase++)
            {
                var routes=possible[phase].SelectMany(k=>Paths(d.Layouts[k],0,[])).ToArray();
                Check.True(routes.All(r=>r.Length==6 && r[0]==1 && r[5]==3));
                minimum+=routes.Min(r=>r.Count(t=>t==4));
                if(tier==3 && phase==4)
                    Check.True(routes.Length==2 && routes.All(r=>!r.Contains(6) && r.Count(t=>t==4)==2));
            }
            Check.Equal(tier==1?2:tier==2?3:5,minimum);
        }
        return Task.CompletedTask;

        static IEnumerable<ImmutableArray<int>> Paths(LocalFateLayout layout,int id,ImmutableArray<int> prior)
        {
            var node=layout.Nodes[id];var path=prior.Add(node.Type);
            if(node.Next.IsEmpty)yield return path;
            else foreach(int next in node.Next)foreach(var route in Paths(layout,next,path))yield return route;
        }
    }
}
