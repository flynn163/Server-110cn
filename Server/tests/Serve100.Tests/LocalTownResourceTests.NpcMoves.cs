using Serve100.Game;
using Serve100.Infrastructure.Resources;
using Serve100.Host;

namespace Serve100.Tests;

internal static partial class LocalTownResourceTests
{
    private static Dictionary<string,string> NpcMoveResources()
    {
        var rows=new Dictionary<string,string>
        {
            ["list/town.lst"]="38 `Town/synthetic.twn` 115 `Town/lastline.twn`",
            ["Town/synthetic.twn"]=Town,
            ["Town/lastline.twn"]="[area]\n0 `synthetic/lastline.map`\n[permission]\n[need level]\n90\n[/permission]\n[/area]\n",
            ["map/synthetic/outdoor.map"]=Outdoor+"\n[NPC]\n400000040 `[left]` 1350 200 0\n[/NPC]\n",
            ["map/synthetic/seria_room.map"]=Room,
            // Scene placements deliberately differ origin the navigation cache.
            ["map/synthetic/lastline.map"]="[NPC]\n400000041 `[right]` 500 250 0\n[/NPC]\n",
            ["list/npc.lst"]="400000040 `Npc/support.npc` 400000041 `Npc/return.npc`",
            ["Npc/support.npc"]="[role]\n`[move town]` 400000041 `[item shop]` 123\n[/role]\n",
            ["Npc/return.npc"]="[role]\n`[move town]` 400000040\n[/role]\n",
            ["list/quest.lst"]="1 `Quest/unrelated.qst`",
            ["Quest/unrelated.qst"]="[name]\n`unrelated synthetic quest`\n",
            ["list/region.lst"]="202 `Region/synthetic.rgn`",
            ["Region/synthetic.rgn"]="[towns]\n38 115\n[/towns]\n[minimap]\n`MiniMap/synthetic.mm`\n",
            ["Region/MiniMap/synthetic.mm"]="[town]\n[index]\n38\n[area]\n[index]\n0\n[npc]\n400000040 1348 218\n[npc]\n999 10 20 42\n[npc]\n998 10 -200\n[/area]\n[/town]\n"
                +"[town]\n[index]\n115\n[area]\n[index]\n0\n[npc]\n400000041 862 315\n[/area]\n[/town]\n"
                +"[npc]\n[index]\n400000041\n[name]\n`navigation display metadata`\n[/npc]\n"
        };
        AddSeriaResources(rows);return rows;
    }
    internal static LocalTownRoutes NpcMoveCatalog(Action<Dictionary<string,string>>? change=null)
    {
        var rows=NpcMoveResources();change?.Invoke(rows);
        string directory=Path.Combine(Program.Work,"npc-area-move");Directory.CreateDirectory(directory);
        string path=Path.Combine(directory,Guid.NewGuid()+".pvf");File.WriteAllBytes(path,Archive(rows));
        using var provider=new PvfResourceProvider(path);
        var routes=new LocalTownRoutes(provider);routes.Prepare();return routes;
    }
    private static Task NpcAreaMoves()
    {
        var routes=NpcMoveCatalog();var actor=TownRouteCatalogTests.Character(100) with {Town=38,Area=0,X=1300,Y=250};
        var origin=LocalTownRules.Point(actor);var to=new LocalTownPoint(115,0,862,345,5);
        Check.True(routes.AllowsNpcWarp(actor,origin,to,400000041),"Declared support soldier must reach the minimap NPC position plus30");
        Check.True(!routes.AllowsTransition(actor,origin,to),"An NPC role does not create an ordinary road");
        var inside=actor with {Town=115,X=to.X,Y=to.Y};
        Check.True(routes.AllowsNpcWarp(inside,to,new(38,0,1348,248,5),400000040));
        Check.True(routes.ResourceProbes.Any(p=>p.Path.Equals("Region/MiniMap/synthetic.mm",StringComparison.OrdinalIgnoreCase)));
        return Task.CompletedTask;
    }
    private static Task NpcAreaMoveRefusals()
    {
        var actor=TownRouteCatalogTests.Character(100) with {Town=38,Area=0,X=1300,Y=250};
        var origin=LocalTownRules.Point(actor);var to=new LocalTownPoint(115,0,862,345,5);var routes=NpcMoveCatalog();
        Check.True(!routes.AllowsNpcWarp(actor with {Level=89},origin,to,400000041));
        Check.True(!routes.AllowsNpcWarp(actor,origin,to,400000040));
        Check.True(!routes.AllowsNpcWarp(actor,origin,to with {Y=344},400000041));
        Check.True(!routes.AllowsNpcWarp(actor,origin,to with {X=500,Y=280},400000041));
        Check.True(!routes.AllowsNpcWarp(actor,origin with {Area=1},to,400000041));
        foreach(var mutation in new Action<Dictionary<string,string>>[]
        {
            rows=>rows.Remove("Region/MiniMap/synthetic.mm"),
            rows=>rows["Region/MiniMap/synthetic.mm"]+="[town]\n[index]\n115\n[area]\n[index]\n0\n[npc]\n400000041 863 315\n[/area]\n[/town]\n",
            rows=>rows["Npc/support.npc"]="[role]\n`[move town]` 400000042\n[/role]\n",
            rows=>rows["Npc/support.npc"]+="[npc role data]\n`[move town]`\n[in progress quest]\n123\n[/in progress quest]\n[/npc role data]\n",
            rows=>rows["Npc/support.npc"]+="[move town gold]\n2500\n",
            rows=>rows["Npc/support.npc"]+="[upgrade]\n1\n[/upgrade]\n",
            rows=>rows["Npc/return.npc"]+="[open visible event]\n999\n",
            rows=>rows["Npc/return.npc"]+="[hide at town]\n115\n[/hide at town]\n",
            rows=>rows["list/quest.lst"]="",
            rows=>rows["map/synthetic/outdoor.map"]=Outdoor+"\n[if]\n1\n[NPC]\n400000040 `[left]` 1350 200 0\n[/NPC]\n[/if]\n",
            rows=>rows["map/synthetic/lastline.map"]="",
            rows=>rows["Town/lastline.twn"]=rows["Town/lastline.twn"].Replace("90","101",StringComparison.Ordinal)
        })
        {
            var invalid=NpcMoveCatalog(mutation);Check.True(!invalid.AllowsNpcWarp(actor,origin,to,400000041));
            Check.True(invalid.AllowsTransition(Point(1,873,253),Point(0,433,311),100),"One missing NPC route must not close ordinary town roads");
        }
        return Task.CompletedTask;
    }

    private static Task NpcAreaMoveVisibility()
    {
        var routes=NpcMoveCatalog(rows=>
        {
            rows["etc/hiddenNpc.etc"]="[hidden npc]\n400000040\n[/hidden npc]\n";
            rows["list/quest.lst"]="123 `Quest/show-support.qst`";
            rows["Quest/show-support.qst"]="[npc visibility]\n[npc]\n400000040\n[/npc]\n[condition]\n`[clear]`\n[visibility]\n`[show]`\n[/npc visibility]\n";
        });
        var actor=TownRouteCatalogTests.Character(100) with {Town=38,Area=0,X=1300,Y=250};
        var origin=LocalTownRules.Point(actor);var target=new LocalTownPoint(115,0,862,345,5);
        Check.True(!routes.AllowsNpcWarp(actor,origin,target,400000041));
        var shown=actor with {Gameplay=actor.Gameplay with {Quests=actor.Gameplay.Quests with {Cleared=actor.Gameplay.Quests.Cleared.Add(123,1)}}};
        Check.True(routes.AllowsNpcWarp(shown,origin,target,400000041));
        Check.True(!routes.AllowsNpcWarp(actor with {Town=115},target,new(38,0,1348,248,5),400000040));
        Check.True(routes.AllowsNpcWarp(shown with {Town=115},target,new(38,0,1348,248,5),400000040));
        return Task.CompletedTask;
    }

    private static Task DrLiAreaMoves()
    {
        using var provider=new PvfResourceProvider(Environment.GetEnvironmentVariable("DNF110_PVF_PATH")!,
            Environment.GetEnvironmentVariable("DNF110_PROFILE_PATH")!,budgetPolicy:ResourceBudgetPolicy.Client110);
        var routes=new LocalTownRoutes(provider);
        routes.Prepare();
        var actor=ConnectionCharacter(100,8717) with {Town=122,Area=0,X=510,Y=263,Direction=5};
        var origin=LocalTownRules.Point(actor);
        var hall=new LocalTownPoint(121,0,358,270,5);
        var weiyang=new LocalTownPoint(125,0,673,305,5);
        foreach(bool relaxed in new[]{false,true})
        {
            routes.RelaxedClient110QuestGates=relaxed;
            Check.True(routes.AllowsNpcWarp(actor,origin,hall,400001092),"Dr Li returns to the hall");
            Check.True(routes.AllowsNpcWarp(actor,origin,weiyang,400001114),"Dr Li takes a qualified player to Huaiyin");
            Check.True(!routes.AllowsNpcWarp(actor,origin,hall,400001114));
            Check.True(!routes.AllowsNpcWarp(actor,origin,weiyang with {Y=304},400001114));
            Check.True(!routes.AllowsNpcWarp(actor with {Level=99},origin,weiyang,400001114));
            Check.True(routes.AllowsNpcWarp(actor with {Level=99},origin,hall,400001092));
            var outside=actor with {Town=121,X=hall.X,Y=hall.Y};
            Check.True(routes.AllowsNpcWarp(outside,hall,origin,400001093));
            Check.True(!routes.AllowsNpcWarp(outside,hall,weiyang,400001114));
        }
        routes.RelaxedClient110QuestGates=false;
        var beforeLetter=ConnectionCharacter(100) with {Town=122,Area=0,X=origin.X,Y=origin.Y};
        Check.True(!routes.AllowsNpcWarp(beforeLetter,origin,weiyang,400001114));
        Check.True(routes.AllowsNpcWarp(beforeLetter,origin,hall,400001092));
        return Task.CompletedTask;
    }

    private static Task ActualNpcAreaMoves()
    {
        using var effective=EffectiveConfiguration.Load(Program.Root);
        using var provider=new PvfResourceProvider(effective.PvfPath,effective.ClientProfilePath);
        var routes=new LocalTownRoutes(provider);routes.Prepare();
        var locked=TownRouteCatalogTests.Character(100) with {Town=38,Area=0,X=2280,Y=250};
        var origin=LocalTownRules.Point(locked);var target=new LocalTownPoint(115,0,862,345,5);
        Check.True(!routes.AllowsNpcWarp(locked,origin,target,400000041));
        var unlocked=locked with {Gameplay=locked.Gameplay with {Quests=locked.Gameplay.Quests with {Cleared=locked.Gameplay.Quests.Cleared.Add(8681,1)}}};
        Check.True(routes.AllowsNpcWarp(unlocked,origin,target,400000041));
        Check.True(!routes.AllowsNpcWarp(unlocked with {Level=89},origin,target,400000041));
        Check.True(!routes.AllowsNpcWarp(unlocked,origin,target with {X=863},400000041));
        var inside=unlocked with {Town=115,X=862,Y=345};
        Check.True(routes.AllowsNpcWarp(inside,target,new(38,0,2292,220,5),400000040));
        Check.True(!routes.AllowsNpcWarp(inside,target,new(38,0,2292,221,5),400000040));
        Check.True(!routes.AllowsTransition(unlocked,origin,target));
        return Task.CompletedTask;
    }
}
