using System.IO;
using System.Text.Json;
using DNF100.Updates;

namespace DNF100.CloudLauncher;

internal sealed record UpdateChange(UpdateFile File, bool HadOriginal);
internal sealed record UpdateJournal(int Schema, string Transaction, bool Committed, UpdateManifest Manifest, UpdateChange[] Changes);

// Only the directory lease owner may recover or replace resources. No game is started until this finishes.
internal sealed class UpdateTransaction(string clientRoot, string stateRoot, string expectedProfile = UpdateRules.Profile)
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    // The journal repeats every changed file and adds per-entry metadata, including omitted JSON defaults.
    private const int MaximumJournalBytes = 4 * UpdateRules.MaximumManifestBytes;
    private string Pending => Path.Combine(stateRoot, "pending.json");

    internal FileStream Acquire()
    {
        if (!Directory.Exists(clientRoot)) throw new DirectoryNotFoundException("请先选择完整客户端目录。");
        UpdateRules.RejectLinks(clientRoot, stateRoot);
        Directory.CreateDirectory(stateRoot);
        string lockPath = Path.Combine(stateRoot, "update.lock");
        UpdateRules.RejectLinks(clientRoot, lockPath);
        try { return new FileStream(lockPath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
        catch (IOException error) { throw new IOException("另一个登录器正在更新或启动此客户端，请稍候。", error); }
    }

    internal void CleanAbandonedDownloads()
    {
        foreach (string directory in Directory.EnumerateDirectories(stateRoot))
        {
            string id = Path.GetFileName(directory);
            if (!Guid.TryParseExact(id, "N", out _)) continue;
            UpdateRules.RejectLinks(clientRoot, directory);
            string marker = Path.Combine(directory, "download.json");
            UpdateRules.RejectLinks(clientRoot, marker);
            if (!File.Exists(marker) || new FileInfo(marker).Length > 256) continue;
            using var data = JsonDocument.Parse(File.ReadAllBytes(marker));
            var value = data.RootElement;
            if (!value.TryGetProperty("schema", out var schema) || schema.GetInt32() != 1 ||
                !value.TryGetProperty("owner", out var owner) || owner.GetString() != "DNF100.ClientUpdater" ||
                !value.TryGetProperty("transaction", out var identity) || identity.GetString() != id) continue;
            string backup = Path.Combine(directory, "backup");
            string staged = Path.Combine(directory, "staged");
            UpdateRules.RejectLinks(clientRoot, backup);
            UpdateRules.RejectLinks(clientRoot, staged);
            if (!Directory.Exists(backup) || !Directory.Exists(staged) || Directory.EnumerateFileSystemEntries(backup).Any()) continue;
            if (Directory.EnumerateFileSystemEntries(directory).Any(p => p != marker && p != backup && p != staged)) continue;
            string[] files = Directory.GetFiles(staged);
            if (Directory.EnumerateDirectories(staged).Any() || files.Any(p => !int.TryParse(Path.GetFileName(p), out _))) continue;
            foreach (string file in files) UpdateRules.RejectLinks(clientRoot, file);
            foreach (string file in files) File.Delete(file);
            File.Delete(marker);
            Directory.Delete(staged);
            Directory.Delete(backup);
            Directory.Delete(directory);
        }
    }

    internal void Recover()
    {
        UpdateRules.RejectLinks(clientRoot, Pending);
        if (!File.Exists(Pending)) return;
        if (new FileInfo(Pending).Length > MaximumJournalBytes)
            throw new InvalidDataException("更新恢复记录过大，请保留更新备份并联系管理员。");
        var journal = JsonSerializer.Deserialize<UpdateJournal>(File.ReadAllText(Pending), Json)
            ?? throw new InvalidDataException("更新恢复记录无效。");
        Validate(journal);
        if (!journal.Committed) Rollback(journal);
        File.Delete(Pending);
    }

    internal void Apply(UpdateJournal journal, Action guard, IProgress<UpdateProgress>? progress)
    {
        Validate(journal);
        guard();
        WriteJournal(journal);
        bool committed = false;
        try
        {
            for (int i = 0; i < journal.Changes.Length; i++)
            {
                var change = journal.Changes[i];
                string target = UpdateRules.ResolvePath(clientRoot, change.File.Path);
                string staged = Part(journal.Transaction, "staged", i);
                string backup = Part(journal.Transaction, "backup", i);
                UpdateRules.RejectLinks(clientRoot, target);
                UpdateRules.RejectLinks(clientRoot, staged);
                UpdateRules.RejectLinks(clientRoot, backup);
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                if (change.HadOriginal) File.Move(target, backup);
                else if (File.Exists(target)) throw new IOException("更新目标在下载期间发生变化：" + change.File.Path);
                File.Move(staged, target);
                progress?.Report(new("正在安装 " + change.File.Path, 95 + 5d * (i + 1) / journal.Changes.Length, false));
            }
            WriteJournal(journal with { Committed = true });
            committed = true;
            // Deleting the committed journal is optional cleanup; recovery must never roll it back.
            try { File.Delete(Pending); } catch (IOException) { }
        }
        catch (Exception installError) when (!committed)
        {
            try { Rollback(journal); File.Delete(Pending); }
            catch (Exception recoveryError)
            {
                throw new IOException("更新未完成且旧文件暂时无法恢复。请关闭占用文件的程序，再打开登录器自动恢复。备份：" + stateRoot,
                    new AggregateException(installError, recoveryError));
            }
            throw new IOException("更新安装失败，已恢复旧文件。" + installError.Message, installError);
        }
    }

    private void Validate(UpdateJournal journal)
    {
        if (journal.Schema != 1 || !Guid.TryParseExact(journal.Transaction, "N", out _) ||
            journal.Manifest is null || journal.Changes is null || journal.Changes.Length is < 1 or > 4096)
            throw new InvalidDataException("更新恢复记录不合法。");
        UpdateRules.Validate(journal.Manifest, expectedProfile);
        var files = journal.Manifest.Files.ToDictionary(f => f.Path, StringComparer.OrdinalIgnoreCase);
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var change in journal.Changes)
            if (change?.File is null || !seen.Add(change.File.Path) || !files.TryGetValue(change.File.Path, out var expected) || !UpdateRules.SameFile(change.File, expected))
                throw new InvalidDataException("恢复记录包含未发布的文件。");
    }

    private void Rollback(UpdateJournal journal)
    {
        for (int i = journal.Changes.Length - 1; i >= 0; i--)
        {
            var change = journal.Changes[i];
            string target = UpdateRules.ResolvePath(clientRoot, change.File.Path);
            string staged = Part(journal.Transaction, "staged", i);
            string backup = Part(journal.Transaction, "backup", i);
            UpdateRules.RejectLinks(clientRoot, target);
            UpdateRules.RejectLinks(clientRoot, staged);
            UpdateRules.RejectLinks(clientRoot, backup);
            if (File.Exists(backup))
            {
                // Copy preserves the old bytes until every rollback step and journal removal succeeds.
                string restore = Part(journal.Transaction, "backup", i) + ".restore";
                UpdateRules.RejectLinks(clientRoot, restore);
                File.Copy(backup, restore, true);
                File.Move(restore, target, true);
            }
            else if (!change.HadOriginal && !File.Exists(staged) && File.Exists(target))
            {
                using (var stream = File.OpenRead(target))
                    if (stream.Length != change.File.Size || !Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(stream))
                        .Equals(change.File.Sha256, StringComparison.OrdinalIgnoreCase))
                        throw new IOException("恢复时发现文件被其他程序修改，已保留现场：" + target);
                File.Delete(target);
            }
        }
    }

    internal string Part(string transaction, string kind, int index) =>
        UpdateRules.ResolvePath(stateRoot, transaction + "/" + kind + "/" + index);

    private void WriteJournal(UpdateJournal journal)
    {
        string temporary = Pending + ".new";
        UpdateRules.RejectLinks(clientRoot, Pending);
        UpdateRules.RejectLinks(clientRoot, temporary);
        using (var stream = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None))
        {
            JsonSerializer.Serialize(stream, journal, Json);
            if (stream.Length > MaximumJournalBytes)
                throw new InvalidDataException("更新恢复记录过大，已停止安装。");
            stream.Flush(flushToDisk: true);
        }
        File.Move(temporary, Pending, true);
    }
}
