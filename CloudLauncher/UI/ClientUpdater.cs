using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using DNF100.Updates;

namespace DNF100.CloudLauncher;

public sealed record UpdateProgress(string Message, double? Percent = null, bool CanCancel = true);

internal sealed class ClientUpdater(HttpClient http, string clientDirectory, Action ensureIdle,
    string expectedProfile = UpdateRules.Profile, string stateFolderName = ".dnf100-updates")
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly string root = Path.GetFullPath(clientDirectory);
    private string State => Path.Combine(root, stateFolderName);
    private bool leased;

    internal IDisposable Acquire()
    {
        ensureIdle();
        if (leased) throw new IOException("此客户端正在更新或启动，请稍候。");
        var stream = new UpdateTransaction(root, State, expectedProfile).Acquire();
        leased = true;
        return new Lease(stream, () => leased = false);
    }

    internal async Task<string> UpdateAsync(IProgress<UpdateProgress>? progress, CancellationToken cancellation)
    {
        if (!leased) throw new InvalidOperationException("更新需要先持有客户端目录锁。");
        ensureIdle();
        var transaction = new UpdateTransaction(root, State, expectedProfile);
        progress?.Report(new("正在检查上次更新状态…", null, false));
        transaction.Recover();
        transaction.CleanAbandonedDownloads();
        cancellation.ThrowIfCancellationRequested();
        progress?.Report(new("正在检查客户端更新…"));
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        deadline.CancelAfter(TimeSpan.FromMinutes(60));
        CancellationToken token = deadline.Token;
        using var requestDeadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        requestDeadline.CancelAfter(TimeSpan.FromMinutes(3)); // Server may verify a large release before returning its first manifest.
        using var response = await http.GetAsync("api/v1/updates/manifest.json", HttpCompletionOption.ResponseHeadersRead, requestDeadline.Token).ConfigureAwait(false);
        if (response.StatusCode is HttpStatusCode.NoContent or HttpStatusCode.NotFound)
            return "服务器尚未启用客户端自动更新";
        response.EnsureSuccessStatusCode();
        byte[] manifestBytes = await ReadManifestAsync(response, requestDeadline.Token).ConfigureAwait(false);
        var manifest = JsonSerializer.Deserialize<UpdateManifest>(manifestBytes, Json)
            ?? throw new InvalidDataException("客户端更新清单为空。");
        UpdateRules.Validate(manifest, expectedProfile);
        using var downloads = CreateDownloadClient(manifest);
        var changes = new List<UpdateChange>();
        foreach (var file in manifest.Files)
        {
            token.ThrowIfCancellationRequested();
            string target = UpdateRules.ResolvePath(root, file.Path);
            UpdateRules.RejectLinks(root, target);
            if (Directory.Exists(target)) throw new IOException("更新文件路径已被目录占用：" + file.Path);
            progress?.Report(new("正在校验 " + file.Path));
            if (!await MatchesAsync(target, file, token).ConfigureAwait(false))
                changes.Add(new(file, File.Exists(target)));
        }
        if (changes.Count == 0) return "客户端资源已是最新版本：" + manifest.Version;
        string id = Guid.NewGuid().ToString("N");
        string transactionRoot = UpdateRules.ResolvePath(State, id);
        UpdateRules.RejectLinks(root, transactionRoot);
        var selectedDeltas = new Dictionary<int, UpdateDelta>();
        for (int i = 0; i < changes.Count; i++)
        {
            var file = changes[i].File;
            foreach (var delta in file.Deltas ?? [])
                if (await MatchesAsync(UpdateRules.ResolvePath(root, file.Path), new(file.Path, delta.BaseSize, delta.BaseSha256), token).ConfigureAwait(false))
                { selectedDeltas.Add(i, delta); break; }
        }
        long total = changes.Select((c, i) => selectedDeltas.TryGetValue(i, out var delta) ? delta.Size : c.File.Size).Sum();
        long stagedBytes = changes.Sum(c => c.File.Size);
        long largestPatch = selectedDeltas.Values.Select(d => d.Size).DefaultIfEmpty(0).Max();
        long largestOriginal = changes.Where(c => c.HadOriginal).Select(c => new FileInfo(UpdateRules.ResolvePath(root, c.File.Path)).Length).DefaultIfEmpty(0).Max();
        var drive = new DriveInfo(Path.GetPathRoot(root)!);
        long needed = stagedBytes + largestOriginal + largestPatch + 16 * 1024 * 1024;
        if (drive.AvailableFreeSpace < needed)
            throw new IOException($"客户端磁盘空间不足，需要至少 {needed / 1048576d:F1} MB 下载及恢复空间。");
        Directory.CreateDirectory(Path.Combine(transactionRoot, "staged"));
        Directory.CreateDirectory(Path.Combine(transactionRoot, "backup"));
        string markerPath = Path.Combine(transactionRoot, "download.json");
        using (var marker = new FileStream(markerPath + ".new", FileMode.CreateNew, FileAccess.Write, FileShare.None))
        {
            JsonSerializer.Serialize(marker, new { schema = 1, owner = "DNF100.ClientUpdater", transaction = id });
            marker.Flush(true);
        }
        File.Move(markerPath + ".new", markerPath);
        bool applying = false;
        try
        {
            long downloaded = 0;
            int deltaApplied = 0;
            for (int i = 0; i < changes.Count; i++)
            {
                var file = changes[i].File;
                string path = transaction.Part(id, "staged", i);
                UpdateRules.RejectLinks(root, path);
                bool reconstructed = false;
                if (selectedDeltas.TryGetValue(i, out var delta))
                {
                    // Numeric staged names are reclaimed by the existing abandoned-download recovery.
                    string patchPath = transaction.Part(id, "staged", changes.Count + i);
                    UpdateRules.RejectLinks(root, patchPath);
                    try
                    {
                        await DownloadAsync(downloads ?? http, new(file.Path + " 差分", delta.Size, delta.Sha256), patchPath, downloaded, total, progress, token).ConfigureAwait(false);
                        downloaded += delta.Size;
                        progress?.Report(new("正在重建并校验 " + file.Path + "…"));
                        await DeltaPatch.ApplyAsync(UpdateRules.ResolvePath(root, file.Path), patchPath, path, file, delta, token).ConfigureAwait(false);
                        reconstructed = true;
                        deltaApplied++;
                    }
                    catch (Exception error) when (error is IOException or HttpRequestException or InvalidDataException or OperationCanceledException)
                    {
                        token.ThrowIfCancellationRequested();
                        if (File.Exists(path)) File.Delete(path);
                        total += file.Size;
                        progress?.Report(new("差分更新未完成，正在下载完整 " + file.Path + "…"));
                    }
                    finally { if (File.Exists(patchPath)) File.Delete(patchPath); }
                }
                if (!reconstructed)
                {
                    await DownloadAsync(downloads ?? http, file, path, downloaded, total, progress, token).ConfigureAwait(false);
                    downloaded += file.Size;
                }
            }
            await VerifyPairedToolsAsync(manifest, changes, transaction, id, token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            ensureIdle();
            progress?.Report(new("资源下载已校验，正在安装；请勿关闭登录器…", 95, false));
            applying = true;
            transaction.Apply(new(1, id, false, manifest, changes.ToArray()), ensureIdle, progress);
            progress?.Report(new("客户端更新完成：" + manifest.Version, 100, false));
            return deltaApplied > 0
                ? $"客户端更新完成：{manifest.Version}（{changes.Count} 个文件，其中 {deltaApplied} 项差分更新）"
                : $"客户端更新完成：{manifest.Version}（{changes.Count} 个文件）";
        }
        finally
        {
            // Failed downloads have never changed the client. Applied transactions retain their rollback copy.
            if (!applying)
            {
                UpdateRules.RejectLinks(root, transactionRoot);
                foreach (string path in Directory.EnumerateFileSystemEntries(transactionRoot, "*", SearchOption.AllDirectories))
                    UpdateRules.RejectLinks(root, path);
                Directory.Delete(transactionRoot, true);
            }
        }
    }

    private static async Task<byte[]> ReadManifestAsync(HttpResponseMessage response, CancellationToken token)
    {
        if (response.Content.Headers.ContentLength > UpdateRules.MaximumManifestBytes)
            throw new InvalidDataException("客户端更新清单过大。");
        await using var input = await response.Content.ReadAsStreamAsync(token).ConfigureAwait(false);
        using var output = new MemoryStream();
        byte[] buffer = new byte[16 * 1024];
        int count;
        while ((count = await input.ReadAsync(buffer, token).ConfigureAwait(false)) != 0)
        {
            if (output.Length + count > UpdateRules.MaximumManifestBytes) throw new InvalidDataException("客户端更新清单过大。");
            output.Write(buffer, 0, count);
        }
        return output.ToArray();
    }

    private static async Task<bool> MatchesAsync(string path, UpdateFile file, CancellationToken token)
    {
        if (!File.Exists(path)) return false;
        await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 128 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
        return stream.Length == file.Size && Convert.ToHexString(await SHA256.HashDataAsync(stream, token).ConfigureAwait(false))
            .Equals(file.Sha256, StringComparison.OrdinalIgnoreCase);
    }

    internal static Uri ValidateDownloadAddress(string value, Uri gateway)
    {
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri) || uri.Scheme != Uri.UriSchemeHttp ||
            !uri.Host.Equals(gateway.Host, StringComparison.OrdinalIgnoreCase) || uri.UserInfo.Length != 0 ||
            uri.AbsolutePath != "/" || uri.Query.Length != 0 || uri.Fragment.Length != 0)
            throw new InvalidDataException("更新下载地址必须是同一服务器的 HTTP 资源端口。");
        return uri;
    }

    private HttpClient? CreateDownloadClient(UpdateManifest manifest)
    {
        if (manifest.DownloadBaseUrl is null) return null; // Older gateways and isolated fixtures.
        var address = ValidateDownloadAddress(manifest.DownloadBaseUrl, http.BaseAddress!);
        return new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false, UseProxy = false })
        { BaseAddress = address, Timeout = Timeout.InfiniteTimeSpan };
    }

    private static async Task DownloadAsync(HttpClient transport, UpdateFile file, string path, long completed, long total, IProgress<UpdateProgress>? progress, CancellationToken token)
    {
        using var idle = CancellationTokenSource.CreateLinkedTokenSource(token);
        idle.CancelAfter(TimeSpan.FromMinutes(3)); // Initial server-side blob verification precedes response headers.
        using var response = await transport.GetAsync("api/v1/updates/files/" + file.Sha256.ToUpperInvariant(), HttpCompletionOption.ResponseHeadersRead, idle.Token).ConfigureAwait(false);
        response.EnsureSuccessStatusCode();
        idle.CancelAfter(TimeSpan.FromSeconds(30));
        if (response.Content.Headers.ContentLength is long length && length != file.Size)
            throw new InvalidDataException("下载文件大小不匹配：" + file.Path);
        await using var input = await response.Content.ReadAsStreamAsync(idle.Token).ConfigureAwait(false);
        await using var output = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 128 * 1024, FileOptions.Asynchronous | FileOptions.SequentialScan);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        byte[] buffer = new byte[128 * 1024];
        long received = 0;
        long lastReport = 0;
        int count;
        while ((count = await input.ReadAsync(buffer, idle.Token).ConfigureAwait(false)) != 0)
        {
            received += count;
            if (received > file.Size) throw new InvalidDataException("下载数据超过清单大小：" + file.Path);
            hash.AppendData(buffer, 0, count);
            await output.WriteAsync(buffer.AsMemory(0, count), idle.Token).ConfigureAwait(false);
            idle.CancelAfter(TimeSpan.FromSeconds(30));
            long now = Environment.TickCount64;
            if (now - lastReport >= 150 || received == file.Size)
            {
                double percent = 95d * (completed + received) / total;
                progress?.Report(new($"正在下载 {file.Path} · {(completed + received) / 1048576d:F1}/{total / 1048576d:F1} MB", percent));
                lastReport = now;
            }
        }
        if (received != file.Size || !Convert.ToHexString(hash.GetHashAndReset()).Equals(file.Sha256, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("下载校验失败，未替换客户端文件：" + file.Path);
        await output.FlushAsync(token).ConfigureAwait(false);
        output.Flush(flushToDisk: true);
    }

    private async Task VerifyPairedToolsAsync(UpdateManifest manifest, List<UpdateChange> changes, UpdateTransaction transaction, string id, CancellationToken token)
    {
        var tools = manifest.Files.Where(f => f.Path.StartsWith("ClientTools/", StringComparison.OrdinalIgnoreCase)).ToDictionary(f => f.Path, StringComparer.OrdinalIgnoreCase);
        if (tools.Count == 0) return;
        int index = changes.FindIndex(c => c.File.Path.Equals("ClientTools/cloud-tools.json", StringComparison.OrdinalIgnoreCase));
        string path = index >= 0 ? transaction.Part(id, "staged", index) : Path.Combine(root, "ClientTools", "cloud-tools.json");
        if (new FileInfo(path).Length > UpdateRules.MaximumManifestBytes) throw new InvalidDataException("配套组件清单过大。");
        using var document = JsonDocument.Parse(await File.ReadAllBytesAsync(path, token).ConfigureAwait(false));
        if (document.RootElement.GetProperty("schema").GetInt32() != 1) throw new InvalidDataException("配套组件清单不匹配。");
        var found = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var file in document.RootElement.GetProperty("files").EnumerateArray())
        {
            string relative = "ClientTools/" + file.GetProperty("path").GetString();
            if (!found.Add(relative) || !tools.TryGetValue(relative, out var published) ||
                !published.Sha256.Equals(file.GetProperty("sha256").GetString(), StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("更新包没有提供完整、成对的启动组件。");
        }
        if (found.Count + 1 != tools.Count || !new[]
        {
            "ClientTools/Launcher/DNF100Launcher.exe", "ClientTools/Launcher/DNF100DirectTransport.dll", "ClientTools/ResourceCompatibility/DNF100ResourceLauncher.exe",
            "ClientTools/ResourceCompatibility/DNF100ResourceLauncher.dll", "ClientTools/ResourceCompatibility/DNF100ResourceLauncher.deps.json",
            "ClientTools/ResourceCompatibility/DNF100ResourceLauncher.runtimeconfig.json"
        }.All(found.Contains)) throw new InvalidDataException("更新包缺少成对启动组件。");
    }

    private sealed class Lease(FileStream stream, Action released) : IDisposable
    {
        private bool disposed;
        public void Dispose() { if (disposed) return; stream.Dispose(); released(); disposed = true; }
    }
}
