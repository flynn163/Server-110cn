using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Serve100.Host;

namespace Serve100.Tests;

internal static class ClientSourcePackageTests
{
    internal static IEnumerable<(string,Func<Task>)> Cases()
    {
        yield return("Source client tools verify the complete synthetic pair and precheck launcher identity",Valid);
        yield return("Source client tools reject invalid selection manifest rows and paths",InvalidMetadata);
        yield return("Source client tools reject every altered helper and an unselected launcher",ChangedFiles);
    }
    internal static IEnumerable<(string,Func<Task>)> WindowsCases()
    {yield return("Source client tools reject linked selections folders and helper files",Reparse);}

    private sealed class Fixture
    {
        internal readonly string Client,Package,Launcher,Pointer,Manifest;
        internal readonly JsonObject Selection,Document;
        internal static readonly string[] Names=
        [
            "Launcher/DNF100Launcher.exe",
            "ResourceCompatibility/DNF100ResourceLauncher.exe",
            "ResourceCompatibility/DNF100ResourceLauncher.dll",
            "ResourceCompatibility/DNF100ResourceLauncher.deps.json",
            "ResourceCompatibility/DNF100ResourceLauncher.runtimeconfig.json"
        ];
        internal Fixture()
        {
            string buildId=Guid.NewGuid().ToString("N");
            Client=Path.Combine(Program.Work,"Synthetic client tools "+buildId);
            Package=Path.Combine(Client,"LocalTools","SourceBuilds",buildId);
            Directory.CreateDirectory(Path.Combine(Package,"Launcher"));Directory.CreateDirectory(Path.Combine(Package,"ResourceCompatibility"));
            File.WriteAllText(Path.Combine(Client,"DNF.exe"),"Synthetic non-executable client");
            Launcher=Path.Combine(Package,"Launcher","DNF100Launcher.exe");
            Pointer=Path.Combine(Client,"LocalTools","source-tools.local.json");Manifest=Path.Combine(Package,"manifest.json");
            var rows=new JsonArray();
            foreach(string name in Names)
            {
                string file=Path.Combine(Package,name);File.WriteAllText(file,"Synthetic non-executable tools: "+name);
                rows.Add(new JsonObject{["Path"]=name,["Bytes"]=new FileInfo(file).Length,["SHA256"]=Hash(file)});
            }
            Selection=new JsonObject{["Schema"]=1,["BuildId"]=buildId};
            Document=new JsonObject{["Schema"]=1,["Kind"]="DNF100ClientTools",["BuildId"]=buildId,
                ["SourceDigest"]=new string('A',64),["DelegateLauncherSHA256"]=Hash(Launcher),["Files"]=rows};
            Write();
        }
        internal void Write()
        {File.WriteAllText(Pointer,Selection.ToJsonString());File.WriteAllText(Manifest,Document.ToJsonString());}
        internal Task<ClientLauncherValidation> Validate(string? launcher=null)=>ClientSourcePackage.ValidateLauncherAsync(Client,launcher ?? Launcher);
    }
    private static string Hash(string path){using var input=File.OpenRead(path);return Convert.ToHexString(SHA256.HashData(input));}
    private static void Rejected(ClientLauncherValidation result)
    {Check.True(!result.Accepted,"Incomplete or mismatched source tools must be rejected");Check.True(!string.IsNullOrWhiteSpace(result.Error));}

    private static async Task Valid()
    {
        using var environment=new InputPreflightTests.IsolatedEnvironment();
        var fixture=new Fixture();var result=await fixture.Validate();
        Check.True(result.Accepted && result.SourceBuild);Check.Equal(Hash(fixture.Launcher),result.ExpectedLauncherSha256);
        Check.Equal(fixture.Selection["BuildId"]!.GetValue<string>(),result.BuildId);Check.Equal(new string('A',64),result.SourceDigest);
        string root=Path.Combine(Program.Work,"source tools readonly precheck");Directory.CreateDirectory(Path.Combine(root,"config"));
        File.WriteAllText(Path.Combine(root,"config/server.json"),JsonSerializer.Serialize(new
        {
            Server=new{Address="127.0.0.1",ChannelPort=7001,GamePort=10019},
            Gameplay=new{LocalAccountEnabled=true,ClientDirectory=fixture.Client,Launcher=fixture.Launcher,ChannelScript="missing-channel.etc"},
            Resources=new{Pvf="missing.pvf",ClientProfile="missing-profile.json"}
        }));
        using var effective=EffectiveConfiguration.Load(root);var report=await InputPreflight.CheckAsync(effective);
        var launcher=report.Files.Single(row=>row.Name=="Launcher");
        Check.Equal("Matched",launcher.Outcome);Check.Equal("VerifiedSourceBuildManifest",launcher.IdentityBasis);
        Check.Equal(Hash(fixture.Launcher),launcher.ExpectedSha256.Single());
        Check.Equal("Passed",report.Checks.Single(row=>row.Name=="ClientLauncherIdentity").Outcome);
        Check.Equal("Passed",report.Checks.Single(row=>row.Name=="ClientSourcePackageStableAtCompletion").Outcome);
        Check.True(!report.Passed,"Source launcher identity does not authorize missing private client resources");
        Check.True(!Directory.Exists(Path.Combine(root,"runtime")));
        File.AppendAllText(Path.Combine(fixture.Package,Fixture.Names[2])," changed helper");
        var changed=await InputPreflight.CheckAsync(effective);
        Check.Equal("Failed",changed.Checks.Single(row=>row.Name=="ClientLauncherIdentity").Outcome);
        Check.True(!changed.Passed && !Directory.Exists(Path.Combine(root,"runtime")));
        await Check.ThrowsAsync<InvalidDataException>(()=>ClientLaunchPreparation.PrepareAsync(effective));
    }

    private static async Task InvalidMetadata()
    {
        Action<Fixture>[] changes=
        [
            f=>f.Selection["Schema"]=2,
            f=>f.Selection["BuildId"]="../escape",
            f=>f.Document["Schema"]=2,
            f=>f.Document["Kind"]="OtherTools",
            f=>f.Document["BuildId"]=new string('0',32),
            f=>f.Document["SourceDigest"]="not-a-source-digest",
            f=>f.Document["DelegateLauncherSHA256"]=new string('B',64),
            f=>((JsonArray)f.Document["Files"]!).RemoveAt(4),
            f=>
            {
                var rows=(JsonArray)f.Document["Files"]!;
                while(rows.Count<65)rows.Add(rows[0]!.DeepClone());
            },
            f=>
            {
                File.Move(Path.Combine(f.Package,Fixture.Names[2]),Path.Combine(f.Package,"ResourceCompatibility/unrequired.dll"));
                f.Document["Files"]![2]!["Path"]="ResourceCompatibility/unrequired.dll";
            },
            f=>((JsonArray)f.Document["Files"]!).Add(f.Document["Files"]![0]!.DeepClone()),
            f=>f.Document["Files"]![2]!["Path"]="ResourceCompatibility/../outside.dll",
            f=>f.Document["Files"]![2]!["Path"]="ResourceCompatibility/..",
            f=>f.Document["Files"]![2]!["Path"]="ResourceCompatibility/DNF100ResourceLauncher.dll.",
            f=>f.Document["Files"]![2]!["Path"]="ResourceCompatibility/DNF100ResourceLauncher.dll:other",
            f=>f.Document["Files"]![2]!["SHA256"]="invalid",
            f=>f.Document["Files"]![2]!["Bytes"]=1
        ];
        foreach(var change in changes)
        {var fixture=new Fixture();change(fixture);fixture.Write();Rejected(await fixture.Validate());}
        var duplicate=new Fixture();
        File.WriteAllText(duplicate.Pointer,"{\"Schema\":1,\"Schema\":1,\"BuildId\":\""+duplicate.Selection["BuildId"]!.GetValue<string>()+"\"}");
        Rejected(await duplicate.Validate());
        var malformed=new Fixture();File.WriteAllText(malformed.Manifest,"{");Rejected(await malformed.Validate());
        var oversized=new Fixture();File.WriteAllText(oversized.Manifest,new string(' ',65537));Rejected(await oversized.Validate());
    }

    private static async Task ChangedFiles()
    {
        foreach(string name in Fixture.Names)
        {
            var fixture=new Fixture();string file=Path.Combine(fixture.Package,name);
            byte[] original=File.ReadAllBytes(file);byte[] changed=(byte[])original.Clone();changed[0]^=1;
            File.WriteAllBytes(file,changed);Rejected(await fixture.Validate());
            File.Delete(file);Rejected(await fixture.Validate());
        }
        var extra=new Fixture();File.WriteAllText(Path.Combine(extra.Package,"ResourceCompatibility","unlisted.dll"),"Synthetic extra DLL");
        Rejected(await extra.Validate());
        var nested=new Fixture();Directory.CreateDirectory(Path.Combine(nested.Package,"ResourceCompatibility","nested"));
        Rejected(await nested.Validate());
        var copied=new Fixture();string outside=Path.Combine(copied.Client,"DNF100Launcher.exe");File.Copy(copied.Launcher,outside);
        Rejected(await copied.Validate(outside));
        File.Delete(copied.Pointer);Rejected(await copied.Validate());
        Check.True(!(await copied.Validate()).SourceBuild,"An arbitrary launcher hash cannot replace the fixed legacy pin");
        var deselected=new Fixture();deselected.Selection["BuildId"]=new string('0',32);deselected.Write();
        Rejected(await deselected.Validate());
    }

    private static async Task Reparse()
    {
        foreach(string entry in new[]{"pointer","directory","helper"})
        {
            var fixture=new Fixture();string path=entry switch
            {"pointer"=>fixture.Pointer,"directory"=>Path.Combine(fixture.Package,"ResourceCompatibility"),_=>Path.Combine(fixture.Package,Fixture.Names[2])};
            path=Path.GetFullPath(path);
            string backup=path+".owned-original";bool directory=entry=="directory";
            if(directory)Directory.Move(path,backup);
            else File.Move(path,backup);
            try
            {
                using var link=await TestReparseLink.Create(path,backup,fixture.Client,directory);
                var result=await fixture.Validate();
                Rejected(result);
                Check.True(result.Error!.Contains("Reparse",StringComparison.OrdinalIgnoreCase),result.Error);
            }
            finally
            {
                if(directory)Directory.Move(backup,path);
                else File.Move(backup,path);
            }
            Check.True((await fixture.Validate()).Accepted,"Removing the owned link restores the original valid package");
        }
    }
}
