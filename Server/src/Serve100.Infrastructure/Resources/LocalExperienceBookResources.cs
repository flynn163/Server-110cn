using System.Collections.Immutable;
using System.Globalization;
using Serve100.Game;
namespace Serve100.Infrastructure.Resources;

public static class LocalExperienceBookResources
{
    private static readonly ImmutableHashSet<string> Fields=ImmutableHashSet.Create(StringComparer.Ordinal,
        "name","explain","grade","attach type","rarity","weight","usable job","/usable job","minimum level",
        "stack limit","icon","field image","stackable type","price","value","move wav","use wav");
    public static bool IsBook(uint id)=>LocalExperienceBookRules.Amount(id)!=0;
    public static bool IsSkillBook(uint id)=>LocalExperienceBookRules.SkillPointAmount(id)!=0||LocalExperienceBookRules.TraitPointAmount(id)!=0;
    internal static bool RequireMetadata(uint id,GiftResourceScript script)
    {
        if(!IsBook(id))return false;
        ValidateBookFields(script,allowSubtype8:false,"Native experience book");
        return true;
    }
    internal static bool RequireSkillBookMetadata(uint id,GiftResourceScript script)
    {
        if(!IsSkillBook(id))return false;
        ValidateBookFields(script,allowSubtype8:true,"Native skill point book");
        return true;
    }
    private static void ValidateBookFields(GiftResourceScript script,bool allowSubtype8,string label)
    {
        string stackableType=script.Section("stackable type");
        bool validType=stackableType=="`[etc]` 1"||(allowSubtype8&&stackableType=="`[etc]` 8");
        if(script.Fields.Any(f=>!Fields.Contains(f.Name))||script.Fields.GroupBy(f=>f.Name).Any(g=>g.Count()!=1)
            ||script.Fields.Count(f=>f.Name=="usable job")!=1||script.Fields.Count(f=>f.Name=="/usable job")!=1
            ||script.Section("/usable job").Length!=0||!validType)
            throw new InvalidDataException(label+" has unsupported or incomplete resource metadata");
        foreach(string field in new[]{"price","value"})
            if(script.Fields.Any(f=>f.Name==field)&&!uint.TryParse(script.Section(field),NumberStyles.None,CultureInfo.InvariantCulture,out _))
                throw new InvalidDataException(label+" monetary metadata is invalid");
    }
    internal static bool IsMasteryCapsule(string text)=>text.Contains("`[honorExpUp]`",StringComparison.Ordinal);

    internal static bool TryReadMasteryCapsule(GiftResourceScript script,out uint award)
    {
        award=0;
        const string prefix="`[honorExpUp]` ";
        string effect=script.Section("increase status type");
        if(!effect.StartsWith(prefix,StringComparison.Ordinal)
            ||!uint.TryParse(effect.AsSpan(prefix.Length),NumberStyles.None,CultureInfo.InvariantCulture,out award)||award==0)
            return false;
        string[] fields=["name","explain","grade","rarity","usable job","/usable job","attach type","minimum level",
            "maximum level","icon","stackable type","item group name","move wav","increase status type","/increase status type"];
        var actual=script.Fields.Select(field=>field.Name).ToArray();
        var increase=script.Fields.FirstOrDefault(field=>field.Name=="increase status type");
        return actual.Distinct(StringComparer.Ordinal).Count()==actual.Length
            &&actual.Where(field=>field is not ("field image" or "fatiguetime monthly delete")).Order(StringComparer.Ordinal)
                .SequenceEqual(fields.Order(StringComparer.Ordinal))
            &&script.Section("usable job")=="`[all]`"&&script.Section("/usable job").Length==0
            &&script.Section("attach type") is "`[account]`" or "`[trade]`"
            &&script.Section("minimum level")=="-1"&&script.Section("maximum level")=="110"
            &&script.Section("stackable type")=="`[etc]` 0"&&script.Section("item group name")=="`potion`"
            &&script.Section("fatiguetime monthly delete").Length==0
            &&increase is not null&&script.Fields.Any(field=>field.Name=="/increase status type"&&field.Start==increase.End&&field.Value.Length==0);
    }
    public static LocalExperienceItemDefinition Parse(LocalItemTemplate template,string text,bool isClient110=false)
    {
        if(!RequireMetadata(template.TemplateId,new GiftResourceScript(text)))throw new InvalidDataException("Unknown native experience book");
        var acquired=LocalPvfGiftItemTemplates.Parse(template.TemplateId,false,text,template.ResourceHash);
        if(!LocalItemRules.SameBoxSourceTemplate(template,acquired)||template.Kind!=LocalItemKind.Stackable||template.FirstBagSlot!=65)
            throw new InvalidDataException("Native experience book acquisition identity changed");
        return new(template,LocalExperienceItemKind.Fixed,LocalExperienceBookRules.Amount(template.TemplateId),[],
            isClient110?(byte)109:(byte)99,0,null,[]){NativeBook=true};
    }

    internal static LocalExperienceItemDefinition ParseMasteryCapsule(LocalItemTemplate template,string text)
    {
        if(!TryReadMasteryCapsule(new GiftResourceScript(text),out uint award))
            throw new InvalidDataException("Native mastery capsule has unsupported resource metadata");
        var acquired=LocalPvfGiftItemTemplates.ParseGiftBoxAcquisition(template.TemplateId,false,text,template.ResourceHash,isClient110:true);
        if(!LocalItemRules.SameBoxSourceTemplate(template,acquired)||template.Kind!=LocalItemKind.Stackable||template.FirstBagSlot!=65)
            throw new InvalidDataException("Native mastery capsule acquisition identity changed");
        return new(template,LocalExperienceItemKind.Mastery,award,[],110,0,null,[]){NativeBook=true};
    }

    internal static LocalExperienceItemDefinition ParseSkillBook(LocalItemTemplate template,string text)
    {
        if(!RequireSkillBookMetadata(template.TemplateId,new GiftResourceScript(text)))
            throw new InvalidDataException("Unknown native skill point book");
        var acquired=LocalPvfGiftItemTemplates.ParseGiftBoxAcquisition(template.TemplateId,false,text,template.ResourceHash,isClient110:true);
        if(!LocalItemRules.SameBoxSourceTemplate(template,acquired)||template.Kind!=LocalItemKind.Stackable||template.FirstBagSlot!=65)
            throw new InvalidDataException("Native skill point book acquisition identity changed");
        uint sp=LocalExperienceBookRules.SkillPointAmount(template.TemplateId);
        uint tp=LocalExperienceBookRules.TraitPointAmount(template.TemplateId);
        var kind=sp>0?LocalExperienceItemKind.SkillPoint:LocalExperienceItemKind.TraitPoint;
        return new(template,kind,sp>0?sp:tp,[],110,0,null,[]){NativeBook=true};
    }
}
