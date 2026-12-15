using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using DNF100.Updates;

namespace DNF100.CloudLauncher;

internal sealed record PreparedLauncherUpdate(string Path, string Version, string Sha256);

internal sealed class LauncherSelfUpdater(HttpClient http, string executablePath, Version currentVersion, string profile = LauncherUpdateRules.Profile)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
    };

    internal async Task<PreparedLauncherUpdate?> PrepareAsync(IProgress<UpdateProgress>? progress, CancellationToken cancellation)
    {
        if (http.BaseAddress?.Scheme != Uri.UriSchemeHttps)
            throw new InvalidOperationException("登录器更新需要可信 HTTPS 连接。");
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        timeout.CancelAfter(TimeSpan.FromMinutes(15));
        var token = timeout.Token;
        progress?.Report(new("正在检查登录器版本…"));
        using var manifestTimeout = CancellationTokenSource.CreateLinkedTokenSource(token);
        manifestTimeout.CancelAfter(TimeSpan.FromSeconds(30));
        using var response = await http.GetAsync("api/v1/launcher/manifest.json", HttpCompletionOption.ResponseHeadersRead, manifestTimeout.Token);
        if (response.StatusCode is HttpStatusCode.NoContent or HttpStatusCode.NotFound) return null;
        response.EnsureSuccessStatusCode();
        if (response.Content.Headers.ContentLength > LauncherUpdateRules.MaximumManifestBytes)
            throw new InvalidDataException("登录器更新清单过大。");
        await using var manifestStream = await response.Content.ReadAsStreamAsync(manifestTimeout.Token);
        using var memory = new MemoryStream();
        byte[] buffer = new byte[65536];
        int read;
        while ((read = await manifestStream.ReadAsync(buffer, manifestTimeout.Token)) != 0)
        {
            if (memory.Length + read > LauncherUpdateRules.MaximumManifestBytes)
                throw new InvalidDataException("登录器更新清单过大。");
            memory.Write(buffer, 0, read);
        }
        LauncherUpdateManifest manifest;
        try { manifest = JsonSerializer.Deserialize<LauncherUpdateManifest>(memory.ToArray(), Json)
                ?? throw new InvalidDataException("登录器更新清单为空。"); }
        catch (JsonException error) { throw new InvalidDataException("登录器更新清单无效。", error); }
        LauncherUpdateRules.Validate(manifest,profile);
        var version = Version.Parse(manifest.Version);
        var current = new Version(currentVersion.Major, currentVersion.Minor, Math.Max(0, currentVersion.Build));
        if (version <= current) return null;
        string target = System.IO.Path.GetFullPath(executablePath);
        string parent = System.IO.Path.GetDirectoryName(target)!;
        if (!File.Exists(target)) throw new IOException("无法确认当前登录器路径。");
        string state = System.IO.Path.Combine(parent, ".dnf100-launcher-updates");
        string transaction = System.IO.Path.Combine(state, Guid.NewGuid().ToString("N"));
        UpdateRules.RejectLinks(parent, target);
        UpdateRules.RejectLinks(parent, transaction);
        if (new DriveInfo(System.IO.Path.GetPathRoot(parent)!).AvailableFreeSpace < manifest.Size * 3 + 16*1024*1024)
            throw new IOException("登录器所在磁盘空间不足，无法保存下载和恢复文件。");
        Directory.CreateDirectory(transaction);
        string part = System.IO.Path.Combine(transaction, "download.part");
        var candidate = new PreparedLauncherUpdate(System.IO.Path.Combine(transaction, "candidate.exe"), manifest.Version, manifest.Sha256);
        bool completed = false;
        try
        {
            progress?.Report(new($"发现登录器 {manifest.Version}，正在下载…", 0));
            using var download = await http.GetAsync("api/v1/launcher/files/" + manifest.Sha256, HttpCompletionOption.ResponseHeadersRead, token);
            download.EnsureSuccessStatusCode();
            if (download.Content.Headers.ContentLength is long advertised && advertised != manifest.Size)
                throw new InvalidDataException("登录器下载大小不匹配。");
            await using (var input = await download.Content.ReadAsStreamAsync(token))
            await using (var output = new FileStream(part, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, true))
            using (var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
            {
                long length = 0;
                while ((read = await input.ReadAsync(buffer, token)) != 0)
                {
                    length += read;
                    if (length > manifest.Size) throw new InvalidDataException("登录器下载超出清单大小。");
                    hash.AppendData(buffer, 0, read);
                    await output.WriteAsync(buffer.AsMemory(0,read), token);
                    progress?.Report(new($"正在下载登录器 {manifest.Version}…", 90.0 * length / manifest.Size));
                }
                if (length != manifest.Size || !Convert.ToHexString(hash.GetHashAndReset()).Equals(manifest.Sha256,StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("登录器下载校验失败，原版本已保留。");
                output.Flush(true);
            }
            token.ThrowIfCancellationRequested();
            ValidateExecutable(part, version);
            File.Move(part, candidate.Path);
            completed = true;
            return candidate;
        }
        finally { if (!completed) Discard(candidate); }
    }

    internal static void ValidateExecutable(string path, Version version)
    {
        using var input = new BinaryReader(File.OpenRead(path));
        if (input.BaseStream.Length < 64 || input.ReadUInt16() != 0x5a4d)
            throw new InvalidDataException("下载内容不是 Windows 登录器。");
        input.BaseStream.Position = 0x3c;
        int offset = input.ReadInt32();
        if (offset < 64 || offset > input.BaseStream.Length-6)
            throw new InvalidDataException("登录器文件头无效。");
        input.BaseStream.Position = offset;
        if (input.ReadUInt32() != 0x4550 || input.ReadUInt16() != 0x8664)
            throw new InvalidDataException("登录器架构不匹配，需要 Windows x64。");
        var info = FileVersionInfo.GetVersionInfo(path);
        if (new Version(info.FileMajorPart,info.FileMinorPart,info.FileBuildPart) != version)
            throw new InvalidDataException("登录器文件版本与发布清单不一致。");
    }

    internal static void Discard(PreparedLauncherUpdate candidate)
    {
        string directory = System.IO.Path.GetDirectoryName(System.IO.Path.GetFullPath(candidate.Path))!;
        if (System.IO.Path.GetFileName(candidate.Path) != "candidate.exe" ||
            !Guid.TryParseExact(System.IO.Path.GetFileName(directory),"N",out _) ||
            System.IO.Path.GetFileName(System.IO.Path.GetDirectoryName(directory)) != ".dnf100-launcher-updates")
            throw new InvalidDataException("登录器暂存路径无效。");
        string parent = Directory.GetParent(directory)!.Parent!.FullName;
        foreach (string file in new[] {candidate.Path,System.IO.Path.Combine(directory,"download.part")})
        {
            UpdateRules.RejectLinks(parent, file);
            if (File.Exists(file)) File.Delete(file);
        }
        if (Directory.Exists(directory) && !Directory.EnumerateFileSystemEntries(directory).Any()) Directory.Delete(directory);
    }
}
