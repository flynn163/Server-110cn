using System.Diagnostics;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using DNF100.Updates;

namespace DNF100.CloudLauncher;

internal static class LauncherSelfUpdateVerification
{
    internal static async Task RunAsync(Action<bool, string> check)
    {
        string root = Path.Combine(Path.GetTempPath(), "launcher-download-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        string target = Path.Combine(root, "launcher.exe");
        byte[] original = Encoding.UTF8.GetBytes("original remains untouched");
        File.WriteAllBytes(target, original);
        // Real Windows PE apphost, with version metadata, rather than an arbitrary accepted payload.
        byte[] executable = File.ReadAllBytes(Environment.ProcessPath!);
        var fv = FileVersionInfo.GetVersionInfo(Environment.ProcessPath!);
        string version = $"{fv.FileMajorPart}.{fv.FileMinorPart}.{fv.FileBuildPart}";
        var manifest = new LauncherUpdateManifest(1, LauncherUpdateRules.Profile, version, executable.Length,
            Convert.ToHexString(SHA256.HashData(executable)), "win-x64");
        var handler = new Handler(manifest, executable);
        using var http = new HttpClient(handler) { BaseAddress = new Uri("https://fixture.invalid/") };
        try
        {
            var updater = new LauncherSelfUpdater(http, target, new Version(0, 0, 0));
            var candidate = await updater.PrepareAsync(null, CancellationToken.None);
            check(candidate is not null && File.ReadAllBytes(candidate.Path).SequenceEqual(executable), "new version downloads a complete verified Windows executable");
            check(File.ReadAllBytes(target).SequenceEqual(original), "download never replaces running launcher");
            LauncherSelfUpdater.Discard(candidate!);
            check(!File.Exists(candidate!.Path), "discard removes only own staging candidate");
            int requests = handler.BlobRequests;
            var latest = new LauncherSelfUpdater(http, target, Version.Parse(version));
            check(await latest.PrepareAsync(null, CancellationToken.None) is null && requests == handler.BlobRequests, "same version does not download");
            var newer = new LauncherSelfUpdater(http, target, new Version(fv.FileMajorPart+1, 0, 0));
            check(await newer.PrepareAsync(null, CancellationToken.None) is null, "server older version never downgrades launcher");
            handler.Status = HttpStatusCode.NoContent;
            check(await updater.PrepareAsync(null, CancellationToken.None) is null, "unconfigured update endpoint permits existing launcher");
            handler.Status = HttpStatusCode.OK;
            async Task Reject(string name)
            {
                bool rejected = false;
                try { await updater.PrepareAsync(null, CancellationToken.None); }
                catch (Exception e) when (e is InvalidDataException or HttpRequestException) { rejected = true; }
                check(rejected && File.ReadAllBytes(target).SequenceEqual(original), name);
                check(!Directory.EnumerateFiles(root,"candidate.exe",SearchOption.AllDirectories).Any(), name + " leaves no staged executable");
            }
            var client110=new LauncherSelfUpdater(http,target,new Version(0,0,0),UpdateRules.Profile110);
            handler.Manifest=manifest with {Profile=UpdateRules.Profile110};
            await Reject("100 rejects a 110 launcher");
            var candidate110=await client110.PrepareAsync(null,CancellationToken.None);
            check(candidate110 is not null && File.ReadAllBytes(candidate110.Path).SequenceEqual(executable),
                "110 accepts the complete verified 110 launcher");
            LauncherSelfUpdater.Discard(candidate110!);
            handler.Manifest=manifest;
            bool mismatch=false;
            try { await client110.PrepareAsync(null,CancellationToken.None); }
            catch(InvalidDataException) { mismatch=true; }
            check(mismatch && File.ReadAllBytes(target).SequenceEqual(original),"110 rejects a 100 launcher");
            handler.Payload = executable[..^1]; await Reject("truncated payload rejected");
            handler.Payload = [..executable, 1]; await Reject("oversized payload rejected");
            handler.Payload = executable.ToArray(); handler.Payload[^1] ^= 1; await Reject("wrong SHA rejected");
            handler.Payload = executable;
            handler.Manifest = manifest with { Version = $"{fv.FileMajorPart+1}.0.0" };
            await Reject("PE version must match advertised version");
            handler.Manifest = manifest with { Architecture = "linux-x64" }; await Reject("wrong architecture manifest rejected");
            handler.Manifest = manifest;
            handler.RawManifest = new string(' ', 17000); await Reject("oversized manifest rejected before download");
            handler.RawManifest = null;
            using var cancel = new CancellationTokenSource(); cancel.Cancel();
            bool canceled = false;
            try { await updater.PrepareAsync(null,cancel.Token); } catch (OperationCanceledException) { canceled = true; }
            check(canceled && File.ReadAllBytes(target).SequenceEqual(original), "cancellation preserves original");
        }
        finally { Directory.Delete(root, true); }
    }

    private sealed class Handler(LauncherUpdateManifest manifest, byte[] payload) : HttpMessageHandler
    {
        internal LauncherUpdateManifest Manifest = manifest;
        internal byte[] Payload = payload;
        internal HttpStatusCode Status = HttpStatusCode.OK;
        internal string? RawManifest;
        internal int BlobRequests;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellation)
        {
            cancellation.ThrowIfCancellationRequested();
            if (request.RequestUri!.AbsolutePath.EndsWith("manifest.json"))
                return Task.FromResult(new HttpResponseMessage(Status) { Content = RawManifest is null ? JsonContent.Create(Manifest) : new StringContent(RawManifest) });
            BlobRequests++;
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(Payload) });
        }
    }
}
