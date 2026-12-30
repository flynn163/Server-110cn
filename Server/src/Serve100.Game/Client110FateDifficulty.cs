using System.Collections.Immutable;

namespace Serve100.Game;

/// <summary>The client follows the five native grid/preset pairs sent at authorization.</summary>
public static class Client110FateDifficulty
{
    private static readonly ImmutableArray<(int Grid,int Preset)> Opening=[(0,0),(0,1),(0,2),(0,3),(0,4)];
    private static readonly ImmutableArray<(int Grid,int Preset)> Elite=[(1,4),(3,1),(4,3),(4,4)];
    private static readonly ImmutableArray<(int Grid,int Preset)> Finale=[(2,0),(2,3)];

    public static byte Tier(byte level,LocalFateProfile profile,LocalFateDefinition definition)
    {
        if(level!=110 || definition.Client110Rewards is null)return 0;
        return LocalFateRules.SinSpent(profile,definition) switch { >=60000=>3, >=30000=>2, _=>1 };
    }

    private static ImmutableArray<(int Grid,int Preset)> Pool(byte tier,int phase)
    {
        // Keep at least the opening phase eligible for hidden rooms. The last
        // 2, 3 or 4 phases require elites. The extreme finale has two of them.
        if(tier==3 && phase==4)return Finale;
        return phase<4-tier?Opening:Elite;
    }

    private static void RequireTier(LocalFateDefinition definition,byte tier)
    {
        if(tier>3 || tier!=0 && definition.Client110Rewards is null)
            throw new InvalidDataException("Invalid 110CN activity difficulty");
    }

    public static ImmutableArray<int> ChoosePresets(LocalFateDefinition definition,byte tier,Func<int,int> random)
    {
        if(tier==0)return LocalFateRules.ChoosePresets(definition,random);
        RequireTier(definition,tier);
        var result=ImmutableArray.CreateBuilder<int>(10);
        for(int phase=0;phase<5;phase++)
        {
            var pool=Pool(tier,phase);
            int choice=random(pool.Length);
            if(choice<0 || choice>=pool.Length)throw new InvalidDataException("Invalid activity layout choice");
            var route=pool[choice];
            if(!definition.Layouts.ContainsKey(route))throw new InvalidDataException("Missing activity layout");
            result.Add(route.Grid);result.Add(route.Preset);
        }
        return result.MoveToImmutable();
    }

    public static void ValidatePresets(LocalFateDefinition definition,byte tier,ImmutableArray<int> presets)
    {
        RequireTier(definition,tier);
        if(presets.IsDefault)throw new InvalidDataException("Missing activity route");
        LocalFateRules.ValidatePresets(presets,definition);
        if(tier==0)return; // Preserve pre-rebalance runs with their original layout identities.
        for(int phase=0;phase<5;phase++)
            if(!Pool(tier,phase).Contains((presets[phase*2],presets[phase*2+1])))
                throw new InvalidDataException("Activity route does not match the frozen difficulty");
    }

    // Only at resource preparation. Check the least demanding legal path,
    // including hidden branches, rather than the number of elites in the file.
    public static void ValidateLayouts(LocalFateDefinition definition)
    {
        foreach(var key in Opening)ValidateLayout(definition,key,0);
        foreach(var key in Elite)ValidateLayout(definition,key,1);
        foreach(var key in Finale)ValidateLayout(definition,key,2);
    }

    private static void ValidateLayout(LocalFateDefinition definition,(int Grid,int Preset) key,int minimum)
    {
        if(!definition.Layouts.TryGetValue(key,out var layout) || (layout.Grid,layout.Preset)!=key)
            throw new InvalidDataException($"Missing activity difficulty layout {key}");
        var checkedNodes=new Dictionary<int,(int Depth,int Minimum)>();
        int Visit(int id,int depth)
        {
            if(checkedNodes.TryGetValue(id,out var known))
            {
                if(known.Depth!=depth)throw new InvalidDataException($"Inconsistent activity floors in {key}");
                return known.Minimum;
            }
            if(!layout.Nodes.TryGetValue(id,out var node) || node.Id!=id || node.Next.IsDefault
                || (depth==0?node.Type!=1:depth==5?node.Type!=3:node.Type is not (2 or 4 or 5 or 6 or 7))
                || node.Next.IsEmpty!=(depth==5))
                throw new InvalidDataException($"Activity path must start at entry and reach a fifth-floor boss in {key}");
            if(minimum==2 && node.Type==6)
                throw new InvalidDataException($"Recovery room in extreme activity finale {key}");
            int count=0;
            if(depth<5)
            {
                count=int.MaxValue;
                foreach(int next in node.Next)count=Math.Min(count,Visit(next,depth+1));
                if(node.Type==4)count++;
            }
            checkedNodes.Add(id,(depth,count));
            return count;
        }
        if(Visit(0,0)<minimum || checkedNodes.Count!=layout.Nodes.Count)
            throw new InvalidDataException($"Unreachable rooms or insufficient required elite encounters in {key}");
    }
}
