using System.IO;
using System.Text.Json;

namespace DNF110.CloudLauncher;

/// <summary>
/// 110CN 客户端目录检测与 ACE 组件移出/还原工具：
///   - 仅检测客户端目录是否存在 DNF.exe 与 Script.pvf，绝不校验、备份或替换 DNF.exe；
///   - 检测并可选移出 ACE 反作弊组件（AntiCheatExpert、ACE-Helper.exe、TCLS/ACE-Helper.exe）；
///   - 移出的 ACE 组件无损备份至 &lt;客户端目录&gt;/.dnf110-backup/ace/，支持随时一键还原。
/// </summary>
public static class Client110Preparation
{
    public const string BackupFolderName = ".dnf110-backup";
    public static readonly string[] AceRelativePaths =
    [
        "AntiCheatExpert",
        "ACE-Helper.exe",
        @"TCLS\ACE-Helper.exe"
    ];

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    public sealed record ClientStatus(
        bool DirectoryExists,
        bool HasDnfExe,
        bool HasScriptPvf,
        string[] PresentAceComponents,
        bool HasAceBackup)
    {
        public bool IsReady => DirectoryExists && HasDnfExe && HasScriptPvf && PresentAceComponents.Length == 0;

        public string Summary
        {
            get
            {
                if (!DirectoryExists) return "未选择有效的 110CN 客户端目录";
                if (!HasDnfExe) return "目录中缺少 DNF.exe";
                if (!HasScriptPvf) return "目录中缺少 Script.pvf";
                if (PresentAceComponents.Length > 0) return $"检测到 {PresentAceComponents.Length} 项 ACE 组件残留，请先一键移出";
                return "客户端已就绪，可直接登录游戏";
            }
        }
    }

    private sealed record BackupManifest(int Schema, DateTimeOffset CreatedUtc, string[] MovedAceComponents);

    public static ClientStatus Inspect(string? clientDirectory)
    {
        if (string.IsNullOrWhiteSpace(clientDirectory) || !Directory.Exists(clientDirectory))
            return new ClientStatus(false, false, false, [], false);

        string root = Path.GetFullPath(clientDirectory);
        bool hasDnf = File.Exists(Path.Combine(root, "DNF.exe"));
        bool hasPvf = File.Exists(Path.Combine(root, "Script.pvf"));
        var presentAce = AceRelativePaths
            .Where(rel => PathExists(Path.Combine(root, rel)))
            .ToArray();
        bool hasAceBackup = File.Exists(Path.Combine(root, BackupFolderName, "backup-manifest.json"));

        return new ClientStatus(true, hasDnf, hasPvf, presentAce, hasAceBackup);
    }

    public static string RemoveAce(string clientDirectory)
    {
        if (string.IsNullOrWhiteSpace(clientDirectory) || !Directory.Exists(clientDirectory))
            throw new DirectoryNotFoundException("请先选择有效的 110CN 客户端目录。");
        if (TclsSharedMemoryLauncher.IsClientRunning(clientDirectory))
            throw new IOException("请先关闭正在运行的 DNF.exe 再移出 ACE 组件。");

        string root = Path.GetFullPath(clientDirectory);
        string backupRoot = Path.Combine(root, BackupFolderName);
        string manifestPath = Path.Combine(backupRoot, "backup-manifest.json");
        Directory.CreateDirectory(backupRoot);

        var actions = AceRelativePaths.Where(rel => PathExists(Path.Combine(root, rel))).ToArray();
        if (actions.Length == 0) return "未发现 ACE 残留组件，客户端已就绪";
        var existing = File.Exists(manifestPath) ? ReadBackup(manifestPath) : [];
        var manifest = new BackupManifest(2, DateTimeOffset.UtcNow, existing.Concat(actions).ToArray());
        string temporary = manifestPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            File.WriteAllText(temporary, JsonSerializer.Serialize(manifest, Json));
            MoveComponents(root, Path.Combine(backupRoot, "ace"), actions,
                () => File.Move(temporary, manifestPath, overwrite: true));
        }
        finally { if (File.Exists(temporary)) File.Delete(temporary); }
        return "已移出 ACE 组件（" + string.Join("、", actions) + "），原文件已备份至 .dnf110-backup";
    }

    public static string RestoreAce(string clientDirectory)
    {
        if (string.IsNullOrWhiteSpace(clientDirectory) || !Directory.Exists(clientDirectory))
            throw new DirectoryNotFoundException("请先选择有效的 110CN 客户端目录。");
        if (TclsSharedMemoryLauncher.IsClientRunning(clientDirectory))
            throw new IOException("请先关闭正在运行的 DNF.exe 再还原 ACE 备份。");

        string root = Path.GetFullPath(clientDirectory);
        string backupRoot = Path.Combine(root, BackupFolderName);
        string manifestPath = Path.Combine(backupRoot, "backup-manifest.json");
        if (!File.Exists(manifestPath))
            return "未找到 ACE 备份记录，无需还原";

        var restored = ReadBackup(manifestPath);
        // Older launchers may also have stored unrelated backups in this directory.
        MoveComponents(Path.Combine(backupRoot, "ace"), root, restored, () => File.Delete(manifestPath));
        return "已无损还原 ACE 组件：" + string.Join("、", restored);
    }

    private static string[] ReadBackup(string path)
    {
        var manifest = JsonSerializer.Deserialize<BackupManifest>(File.ReadAllText(path), Json);
        if (manifest is not { Schema: 2, MovedAceComponents: { Length: > 0 } entries }
            || entries.Distinct(StringComparer.OrdinalIgnoreCase).Count() != entries.Length
            || entries.Any(rel => !AceRelativePaths.Contains(rel, StringComparer.OrdinalIgnoreCase)))
            throw new InvalidDataException("备份清单不完整或版本不匹配，已保留原文件。");
        foreach (string rel in entries)
            if (!PathExists(Path.Combine(Path.GetDirectoryName(path)!, "ace", rel)))
                throw new IOException("缺少备份文件，已保留原文件和清单：" + rel);
        return entries;
    }

    private static void MoveComponents(string source, string destination, string[] entries, Action commit)
    {
        foreach (string rel in entries)
            if (PathExists(Path.Combine(destination, rel)))
                throw new IOException("目标已存在，请先核对并保留现有文件：" + rel);

        int moved = 0;
        try
        {
            foreach (string rel in entries)
            {
                string target = Path.Combine(destination, rel);
                Directory.CreateDirectory(Path.GetDirectoryName(target)!);
                MovePath(Path.Combine(source, rel), target);
                moved++;
            }
            commit();
        }
        catch (Exception error)
        {
            List<Exception> failures = [error];
            while (moved > 0)
            {
                string rel = entries[--moved];
                try { MovePath(Path.Combine(destination, rel), Path.Combine(source, rel)); }
                catch (Exception rollback) { failures.Add(rollback); }
            }
            if (failures.Count > 1)
                throw new IOException("组件移动未完成，部分文件未能移回。请保留客户端和备份目录。", new AggregateException(failures));
            throw;
        }
    }

    private static bool PathExists(string path) => File.Exists(path) || Directory.Exists(path);

    private static void MovePath(string src, string dst)
    {
        if (Directory.Exists(src)) Directory.Move(src, dst);
        else File.Move(src, dst);
    }
}
