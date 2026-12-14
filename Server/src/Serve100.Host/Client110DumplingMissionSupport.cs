using Serve100.Game;
using Serve100.Infrastructure.Resources;

namespace Serve100.Host;

public sealed record Client110DumplingMissionSupport(Client110DumplingMissionCatalog? Catalog)
{
    public static Client110DumplingMissionSupport Load(PvfResourceProvider resources,ILocalItemTemplates templates,Client110FestivalCatalog festival)
        =>!festival.GetActiveEventIds().Contains(Client110DumplingHouseState.EventId)?new(Catalog:null)
            :new(Client110DumplingMissionResources.Load(resources,templates));
}
