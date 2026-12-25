using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using DNF100.CloudLauncher;
using DNF100.Updates;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

internal static class ClientUpdateVerification
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    internal static async Task RunAsync(Action<bool, string> check)
    {
        string parent = Path.Combine(Path.GetTempPath(), "dnf100-update-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(parent);
        try
        {
            byte[] pvf = Encoding.UTF8.GetBytes("synthetic PVF new contents");
            byte[] dll = Encoding.UTF8.GetBytes("synthetic DLL new contents");
            UpdateFile Entry(string name, byte[] bytes) => new(name, bytes.Length, Convert.ToHexString(SHA256.HashData(bytes)));
            var manifest = new UpdateManifest(1, UpdateRules.Profile, "test-1", [Entry("Script.pvf", pvf), Entry("patch.dll", dll)]);
            var handler = new UpdateHandler(manifest, new() { [manifest.Files[0].Sha256] = pvf, [manifest.Files[1].Sha256] = dll });
            using var http = new HttpClient(handler) { BaseAddress = new Uri("https://fixture.invalid/"), Timeout = Timeout.InfiniteTimeSpan };
            string root = Path.Combine(parent, "client");
            Directory.CreateDirectory(root);
            await File.WriteAllTextAsync(Path.Combine(root, "Script.pvf"), "old PVF");
            await File.WriteAllTextAsync(Path.Combine(root, "keep.ini"), "player settings");
            var updater = new ClientUpdater(http, root, () => { });
            using (var lease = updater.Acquire())
            {
                bool exclusive = false;
                try { using var second = updater.Acquire(); }
                catch (IOException) { exclusive = true; }
                check(exclusive, "client update lock excludes a second launcher");
                await updater.UpdateAsync(null, CancellationToken.None);
            }
            check(File.ReadAllBytes(Path.Combine(root, "Script.pvf")).SequenceEqual(pvf) &&
                File.ReadAllBytes(Path.Combine(root, "patch.dll")).SequenceEqual(dll), "verified PVF and DLL installed together");
            check(File.ReadAllText(Path.Combine(root, "keep.ini")) == "player settings", "unlisted player settings preserved");
            check(Directory.EnumerateFiles(Path.Combine(root, ".dnf100-updates"), "*", SearchOption.AllDirectories)
                .Any(p => p.EndsWith("/backup/0".Replace('/', Path.DirectorySeparatorChar)) && File.ReadAllText(p) == "old PVF"), "previous PVF retained in transaction backup");
            int downloads = handler.BlobRequests;
            using (updater.Acquire()) await updater.UpdateAsync(null, CancellationToken.None);
            check(handler.BlobRequests == downloads, "unchanged files need no downloads");

            async Task<bool> RejectAsync(UpdateManifest candidate, byte[]? bad = null)
            {
                handler.Manifest = candidate;
                handler.BadBytes = bad;
                try { using var lease = updater.Acquire(); await updater.UpdateAsync(null, CancellationToken.None); return false; }
                catch (InvalidDataException) { return true; }
                finally { handler.Manifest = manifest; handler.BadBytes = null; }
            }
            foreach (string path in new[] { "../escape.dll", "C:/escape.dll", "dir\\bad.dll", "NUL.dll", "patch.dll:stream", "patch.dll.", "DNF.exe", "DNF100CloudLauncher.exe", "config/local.json" })
                check(await RejectAsync(manifest with { Files = [Entry(path, pvf)] }), "update path rejected: " + path);
            check(await RejectAsync(manifest with { Files = [Entry("patch.dll", pvf), Entry("PATCH.DLL", dll)] }), "case-insensitive duplicate rejected");
            check(await RejectAsync(manifest with { Files = [Entry("ClientTools/Launcher/helper.dll", dll)] }), "unpaired tool update rejected");
            foreach (bool directIncluded in new[] { false, true })
            {
                string[] toolPaths = ["Launcher/DNF100Launcher.exe", "ResourceCompatibility/DNF100ResourceLauncher.exe",
                    "ResourceCompatibility/DNF100ResourceLauncher.dll", "ResourceCompatibility/DNF100ResourceLauncher.deps.json",
                    "ResourceCompatibility/DNF100ResourceLauncher.runtimeconfig.json"];
                if (directIncluded) toolPaths = [..toolPaths, "Launcher/DNF100DirectTransport.dll"];
                string toolHash = Convert.ToHexString(SHA256.HashData(dll));
                byte[] toolDescriptor = JsonSerializer.SerializeToUtf8Bytes(new
                    {schema = 1, files = toolPaths.Select(path => new {path, sha256 = toolHash})});
                var toolFiles = toolPaths.Select(path => Entry("ClientTools/" + path, dll)).ToList();
                toolFiles.Add(Entry("ClientTools/cloud-tools.json", toolDescriptor));
                var toolManifest = new UpdateManifest(1, UpdateRules.Profile, "direct-tools", toolFiles.ToArray());
                var toolHandler = new UpdateHandler(toolManifest, new()
                    {[toolHash] = dll, [toolFiles[^1].Sha256] = toolDescriptor});
                using var toolHttp = new HttpClient(toolHandler) {BaseAddress = http.BaseAddress};
                string toolsRoot = Path.Combine(parent, "paired-tools-" + directIncluded);
                Directory.CreateDirectory(toolsRoot);
                var toolUpdater = new ClientUpdater(toolHttp, toolsRoot, () => { });
                bool rejected = false;
                try { using var lease = toolUpdater.Acquire(); await toolUpdater.UpdateAsync(null, CancellationToken.None); }
                catch (InvalidDataException) { rejected = true; }
                check(directIncluded ? !rejected && File.ReadAllBytes(Path.Combine(toolsRoot, "ClientTools/Launcher/DNF100DirectTransport.dll")).SequenceEqual(dll)
                    : rejected && !File.Exists(Path.Combine(toolsRoot, "ClientTools/Launcher/DNF100Launcher.exe")),
                    directIncluded ? "complete direct tools install atomically with their authenticated manifest"
                        : "tool updates missing direct transport reject before replacing the launcher");
            }
            byte[] next = Encoding.UTF8.GetBytes("different PVF next contents");
            var nextManifest = manifest with { Version = "test-2", Files = [Entry("Script.pvf", next), Entry("other.dll", dll)] };
            handler.Blobs[nextManifest.Files[0].Sha256] = next;
            check(await RejectAsync(nextManifest, Encoding.UTF8.GetBytes("corrupt")), "corrupt download blocked before touching installed files");
            check(File.ReadAllBytes(Path.Combine(root, "Script.pvf")).SequenceEqual(pvf), "hash failure preserves original PVF");
            check(await RejectAsync(nextManifest, Enumerable.Repeat((byte)'x', next.Length).ToArray()), "same-length wrong SHA256 is rejected");

            handler.Manifest = nextManifest;
            bool installFailed = false;
            var collide = new InlineProgress(value =>
            {
                if (value.Message.StartsWith("资源下载已校验")) Directory.CreateDirectory(Path.Combine(root, "other.dll"));
            });
            try { using var lease = updater.Acquire(); await updater.UpdateAsync(collide, CancellationToken.None); }
            catch (IOException) { installFailed = true; }
            check(installFailed && File.ReadAllBytes(Path.Combine(root, "Script.pvf")).SequenceEqual(pvf), "mid-install failure rolls back earlier replaced PVF");
            Directory.Delete(Path.Combine(root, "other.dll"));
            using (var locked = new FileStream(Path.Combine(root, "Script.pvf"), FileMode.Open, FileAccess.Read, FileShare.None))
            {
                bool failed = false;
                try { using var lease = updater.Acquire(); await updater.UpdateAsync(null, CancellationToken.None); }
                catch (IOException) { failed = true; }
                check(failed, "locked game resource prevents update");
            }
            using (var cancelled = new CancellationTokenSource())
            {
                cancelled.Cancel();
                bool refused = false;
                try { using var lease = updater.Acquire(); await updater.UpdateAsync(null, cancelled.Token); }
                catch (OperationCanceledException) { refused = true; }
                check(refused && File.ReadAllBytes(Path.Combine(root, "Script.pvf")).SequenceEqual(pvf), "cancelled update keeps installed files");
            }
            var busyUpdater = new ClientUpdater(http, root, () => throw new InvalidOperationException("fixture game active"));
            bool busy = false;
            try { using var lease = busyUpdater.Acquire(); await busyUpdater.UpdateAsync(null, CancellationToken.None); }
            catch (InvalidOperationException) { busy = true; }
            check(busy, "game-active guard blocks update");
            handler.Status = HttpStatusCode.ServiceUnavailable;
            bool unavailable = false;
            try { using var lease = updater.Acquire(); await updater.UpdateAsync(null, CancellationToken.None); }
            catch (HttpRequestException) { unavailable = true; }
            check(unavailable, "update service failure is not reported as current");
            handler.Status = HttpStatusCode.NoContent;
            string abandonedId = Guid.NewGuid().ToString("N");
            string abandoned = Path.Combine(root, ".dnf100-updates", abandonedId);
            Directory.CreateDirectory(Path.Combine(abandoned, "staged"));
            Directory.CreateDirectory(Path.Combine(abandoned, "backup"));
            await File.WriteAllTextAsync(Path.Combine(abandoned, "download.json"), JsonSerializer.Serialize(new
                { schema = 1, owner = "DNF100.ClientUpdater", transaction = abandonedId }));
            await File.WriteAllBytesAsync(Path.Combine(abandoned, "staged", "0"), next);
            using (updater.Acquire())
                check((await updater.UpdateAsync(null, CancellationToken.None)).Contains("未启用"), "legacy gateway reports updates unavailable explicitly");
            check(!Directory.Exists(abandoned), "abandoned partial download reclaimed on restart without deleting rollback backups");
            handler.Status = HttpStatusCode.OK;

            // Independent recovery fixtures model a process killed after moving the original or the new file.
            foreach (bool promoted in new[] { false, true })
            {
                string id = Guid.NewGuid().ToString("N");
                string state = Path.Combine(root, ".dnf100-updates");
                string transaction = Path.Combine(state, id);
                Directory.CreateDirectory(Path.Combine(transaction, "backup"));
                Directory.CreateDirectory(Path.Combine(transaction, "staged"));
                File.Move(Path.Combine(root, "Script.pvf"), Path.Combine(transaction, "backup", "0"));
                await File.WriteAllBytesAsync(promoted ? Path.Combine(root, "Script.pvf") : Path.Combine(transaction, "staged", "0"), next);
                await File.WriteAllTextAsync(Path.Combine(state, "pending.json"), JsonSerializer.Serialize(new
                {
                    schema = 1, transaction = id, committed = false, manifest = nextManifest,
                    changes = new[] { new { file = nextManifest.Files[0], hadOriginal = true } }
                }, Json));
                handler.Status = HttpStatusCode.NoContent;
                using (updater.Acquire()) await updater.UpdateAsync(null, CancellationToken.None);
                check(File.ReadAllBytes(Path.Combine(root, "Script.pvf")).SequenceEqual(pvf), "restart recovers interrupted replacement promoted=" + promoted);
            }
            handler.Status = HttpStatusCode.OK;
            using (updater.Acquire()) await updater.UpdateAsync(null, CancellationToken.None);
            check(File.ReadAllBytes(Path.Combine(root, "Script.pvf")).SequenceEqual(next), "successful retry after interruption");
            VerifyLargeJournal(root, check);

            foreach (string address in new[] { "http://other.invalid/", "http://user@fixture.invalid/", "http://fixture.invalid/elsewhere/", "http://fixture.invalid/?x=1" })
            {
                bool rejected = false;
                try { ClientUpdater.ValidateDownloadAddress(address, http.BaseAddress!); }
                catch (InvalidDataException) { rejected = true; }
                check(rejected, "HTTP download origin rejected: " + address);
            }

            var builder = WebApplication.CreateSlimBuilder();
            builder.Logging.ClearProviders();
            builder.WebHost.ConfigureKestrel(k => k.Listen(IPAddress.Loopback, 0));
            await using var server = builder.Build();
            bool redirect = false;
            bool receivedCredential = false;
            server.MapGet("/api/v1/updates/files/{hash}", (HttpContext context, string hash) =>
            {
                receivedCredential |= context.Request.Headers.ContainsKey("Authorization") || context.Request.Headers.ContainsKey("Cookie");
                return redirect ? Results.Redirect("http://other.invalid/") : Results.Bytes(handler.Blobs[hash]);
            });
            using var testDeadline = new CancellationTokenSource(TimeSpan.FromSeconds(15));
            await server.StartAsync(testDeadline.Token);
            try
            {
                string address = server.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.Single();
                handler.Manifest = manifest with { DownloadBaseUrl = address + "/" };
                using var trusted = new HttpClient(handler, false) { BaseAddress = new Uri("https://127.0.0.1/") };
                trusted.DefaultRequestHeaders.Authorization = new("Bearer", "synthetic-private-token");
                string httpRoot = Path.Combine(parent, "http-client");
                Directory.CreateDirectory(httpRoot);
                var httpUpdater = new ClientUpdater(trusted, httpRoot, () => { });
                using (httpUpdater.Acquire()) await httpUpdater.UpdateAsync(null, testDeadline.Token);
                check(File.ReadAllBytes(Path.Combine(httpRoot, "Script.pvf")).SequenceEqual(pvf) && !receivedCredential,
                    "real HTTP resource download verifies trusted hash and sends no account credentials");
                redirect = true;
                File.Delete(Path.Combine(httpRoot, "Script.pvf"));
                bool blockedRedirect = false;
                try { using var lease = httpUpdater.Acquire(); await httpUpdater.UpdateAsync(null, testDeadline.Token); }
                catch (HttpRequestException) { blockedRedirect = true; }
                check(blockedRedirect && !File.Exists(Path.Combine(httpRoot, "Script.pvf")), "HTTP redirects blocked without installing a partial update");
            }
            finally { await server.StopAsync(testDeadline.Token); }
        }
        finally { Directory.Delete(parent, true); }
    }

    private sealed class InlineProgress(Action<UpdateProgress> report) : IProgress<UpdateProgress>
    {
        public void Report(UpdateProgress value) => report(value);
    }

    private static void VerifyLargeJournal(string root, Action<bool, string> check)
    {
        var files = Enumerable.Range(0, 4096).Select(i =>
            new UpdateFile($"ImagePacks2/{new string('x', 115)}{i:D4}.npk", 1, new string('A', 64))).ToArray();
        var manifest = new UpdateManifest(1, UpdateRules.Profile110, "1.0.1", files);
        UpdateRules.Validate(manifest, UpdateRules.Profile110);
        var pending = new UpdateJournal(1, Guid.NewGuid().ToString("N"), true, manifest,
            files.Select(file => new UpdateChange(file, true)).ToArray());
        string state = Path.Combine(root, ".dnf110-updates");
        var transaction = new UpdateTransaction(root, state, UpdateRules.Profile110);
        using var lease = transaction.Acquire();
        string path = Path.Combine(state, "pending.json");
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(pending, Json);
        check(JsonSerializer.SerializeToUtf8Bytes(manifest, Json).Length <= UpdateRules.MaximumManifestBytes
            && bytes.Length > 2 * UpdateRules.MaximumManifestBytes, "full-size manifest expands in the recovery journal");
        File.WriteAllBytes(path, bytes);
        transaction.Recover();
        check(!File.Exists(path), "restart accepts a large committed 110 journal and removes its marker");
        using (var oversized = File.Create(path)) oversized.SetLength(4L * UpdateRules.MaximumManifestBytes + 1);
        try
        {
            transaction.Recover();
            throw new InvalidOperationException("Oversized journal accepted.");
        }
        catch (InvalidDataException) { check(File.Exists(path), "oversized journal retained for investigation"); }
    }

    private sealed class UpdateHandler(UpdateManifest manifest, Dictionary<string, byte[]> blobs) : HttpMessageHandler
    {
        internal UpdateManifest Manifest = manifest;
        internal Dictionary<string, byte[]> Blobs = blobs;
        internal HttpStatusCode Status = HttpStatusCode.OK;
        internal byte[]? BadBytes;
        internal int BlobRequests;
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (request.RequestUri!.AbsolutePath.EndsWith("manifest.json"))
                return Task.FromResult(new HttpResponseMessage(Status) { Content = new StringContent(JsonSerializer.Serialize(Manifest, Json)) });
            BlobRequests++;
            string hash = request.RequestUri.Segments[^1];
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(BadBytes ?? Blobs[hash]) });
        }
    }
}
