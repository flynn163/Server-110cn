namespace Serve100.Infrastructure.Resources;

internal static class LocalEvildomWarGiftCompatibility
{
    public static string Jobs(uint id,GiftResourceScript source)
    {
        string jobs=source.Section("usable job");
        // The 110 event variants include a tradable reward. Match the action
        // and binding as a pair so unrelated account labels remain invalid.
        bool exactSource=(id,source.Section("action type"),source.Section("attach type")) is
            (10310785,"`[rune random box]` 1 1","`[account]`") or
            (10310787,"`[rune random box]` 0 1","`[account]`") or
            (490016754 or 490018313,"`[rune random box]` 1 5","`[account]`") or
            (490017224,"`[rune random box]` 1 5","`[trade]`");
        return exactSource&&jobs=="`[account]`"
            &&source.Section("minimum level")=="1"&&source.Section("rarity")=="3"
            &&source.Section("stackable type")=="`[legacy]` 0"
            ?"`[all]`":jobs;
    }
}
