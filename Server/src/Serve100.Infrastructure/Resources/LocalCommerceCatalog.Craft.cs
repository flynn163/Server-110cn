using System.Text.RegularExpressions;
using Serve100.Game;

namespace Serve100.Infrastructure.Resources;

public sealed partial class LocalCommerceCatalog
{
    private readonly Dictionary<LocalEquipmentCraftMethod,HashSet<uint>> _craftNpcs=[];
    private readonly HashSet<uint> _cargoTransportNpcs=[];
    private readonly HashSet<uint> _equipmentSelectionNpcs=[];
    private readonly HashSet<uint> _ozmaAmalgamationNpcs=[];
    private readonly HashSet<uint> _goldenEpicExchangeNpcs=[];
    private void PrepareCraftNpc(uint npc,string role)
    {
        PrepareRuneSynthesisNpc(npc,role);
        if(Regex.IsMatch(role,@"`\[trans using soul\]`\s+0(?=\s|$)",RegexOptions.IgnoreCase))_cargoTransportNpcs.Add(npc);
        if(Regex.IsMatch(role,@"`\[equipment change ability\]`\s+0(?=\s|$)",RegexOptions.IgnoreCase))_equipmentSelectionNpcs.Add(npc);
        if(Regex.IsMatch(role,@"`\[amalgamation for ozma\]`\s+0(?=\s|$)",RegexOptions.IgnoreCase))_ozmaAmalgamationNpcs.Add(npc);
        if(Regex.IsMatch(role,@"`\[lightsmithy epic item exchange\]`\s+1(?=\s|$)",RegexOptions.IgnoreCase))_goldenEpicExchangeNpcs.Add(npc);
        foreach(var (method,tag) in new[]{(LocalEquipmentCraftMethod.Reinforce,"open upgrade item"),
            (LocalEquipmentCraftMethod.Reinforce,"upgrade item"),(LocalEquipmentCraftMethod.Reinforce,"upgrade item cost free"),
            (LocalEquipmentCraftMethod.Reinforce,"equip upgrade green light"),
            (LocalEquipmentCraftMethod.Amplify,"amplify item"),(LocalEquipmentCraftMethod.Forge,"genuine damage upgrade"),
            (LocalEquipmentCraftMethod.Inheritance,"equip inherit"),(LocalEquipmentCraftMethod.Inheritance,"integration carving inherit"),
            (LocalEquipmentCraftMethod.EpicExchange,"blacksoul epic item exchange"),(LocalEquipmentCraftMethod.EpicExchange,"epic item exchange multi"),
            (LocalEquipmentCraftMethod.Texture,"equipment texture change"),
            (LocalEquipmentCraftMethod.Amalgamation,"amalgamation"),(LocalEquipmentCraftMethod.Amalgamation,"integration amalgamation")})
            if(Regex.IsMatch(role,@"`\["+Regex.Escape(tag)+@"\]`\s+0(?=\s|$)",RegexOptions.IgnoreCase))
            {
                if(!_craftNpcs.TryGetValue(method,out var npcs))_craftNpcs.Add(method,npcs=[]);npcs.Add(npc);
            }
    }
    public void RequireCraft(LocalCharacter character,LocalEquipmentCraftMethod method,short npc,bool ozmaAmalgamation=false)
        =>RequireCraft(character,method,npc,ozmaAmalgamation,3);

    internal void RequireCraft(LocalCharacter character,LocalEquipmentCraftMethod method,short npc,bool ozmaAmalgamation,byte epicExchangeMode)
    {
        Ready();
        // Native1734 carries no NPC identity and native100 validates remodeling
        // through the item definition alone, so no town NPC gates this method.
        if(method==LocalEquipmentCraftMethod.Remodel)return;
        var candidates=method switch
        {
            LocalEquipmentCraftMethod.Amalgamation when ozmaAmalgamation=>_ozmaAmalgamationNpcs,
            LocalEquipmentCraftMethod.EpicExchange when epicExchangeMode==5=>_goldenEpicExchangeNpcs,
            LocalEquipmentCraftMethod.EpicExchange when epicExchangeMode!=3=>null,
            _=>_craftNpcs.GetValueOrDefault(method)
        };
        if(candidates is null || _townScenes is null || _visibility is null
            || !candidates.Any(placed=>(npc==-1 || placed==unchecked((ushort)npc))
                && _townScenes.HasNpc(character,placed) && _visibility.Allows(character,placed)))
            throw new InvalidDataException("Craft NPC is absent, hidden or has no matching upgrade role in the current town");
    }
    public void RequireCargoTransport(LocalCharacter character)
    {
        Ready();
        if(_townScenes is null||_visibility is null||!_cargoTransportNpcs.Any(npc=>_townScenes.HasNpc(character,npc)&&_visibility.Allows(character,npc)))
            throw new InvalidDataException("Cargo transport NPC is absent, hidden or has no soul transfer role in this town");
    }
    public void RequireEquipmentSelection(LocalCharacter character)
    {
        Ready();
        if(_townScenes is null||_visibility is null||!_equipmentSelectionNpcs.Any(npc=>_townScenes.HasNpc(character,npc)&&_visibility.Allows(character,npc)))
            throw new InvalidDataException("Equipment selection altar is absent or hidden in this town");
    }
}
