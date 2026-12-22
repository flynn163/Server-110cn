using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using DNF100.Updates;
using Microsoft.Win32.SafeHandles;

namespace DNF110.CloudLauncher;

// This client keeps per-attacker cumulative counters on each monster. Read only the
// current stage of the process launched by this launcher. No counters leave this window.
internal sealed class LiveDamage : IDisposable
{
    // 已验证的旧版可以离线识别。后续正式服界面更新按当前发行清单校验。
    private const string Baseline = "E33229FD15B3E331AC95D8ADD33F40BD8AAEFA9392C4BFB5173E51DE164DE22B";
    private const string Previous = "8369DD5B5A0FB25D6F740A69540BF7E5D0168B097DCE4FBF8670537756249BD6";
    private const string Current = "B243A6FD8B49D3A05CD61E49C9274E00A015B3AF330E8304FB22D15565BCBB5F";
    private const string IspinsCounts = "1DCCD5B9C866BCEFD8A1DB855D02D57EB8EBE34D06BDB4353421806D0534DFEB";
    private const string CloisterCounts = "1027C97E80AA5E7BD46554E9D097BE67A35D8975BEE3DB7B48E7D61E18A6813A";
    private const string LegionSelector = "77BA695CA199D6171BAADBAA723424E6EED947425A9A1AE01F79CCA5EC1D9F9C";
    private static bool Supports(string sha256)
        => sha256 is Baseline or Previous or Current or IspinsCounts or CloisterCounts or LegionSelector;

    private static bool MatchesRelease(UpdateFile? published, string digest, long length, string? version)
        => version == "47.0.16.0" && published is not null && published.Size == length
            && published.Path.Equals("DNF.exe", StringComparison.OrdinalIgnoreCase)
            && published.Sha256.Equals(digest, StringComparison.OrdinalIgnoreCase);

    private readonly SafeProcessHandle handle;
    private readonly long image;

    [DllImport("kernel32.dll")]
    private static extern SafeProcessHandle OpenProcess(uint access, bool inherit, int pid);
    [DllImport("kernel32.dll")]
    private static extern bool ReadProcessMemory(SafeProcessHandle process, nint address,
        out long value, nuint size, out nuint bytes);

    private LiveDamage(SafeProcessHandle h, long module) => (handle, image) = (h, module);
    public void Dispose() => handle.Dispose();

    internal static async Task<(LiveDamage? Reader, string Status)> OpenAsync(
        Process game, Cloud110Client client, CancellationToken token)
    {
        try
        {
            if (!Environment.Is64BitProcess || game.HasExited || game.MainModule is not { } module
                || !string.Equals(module.ModuleName, "DNF.exe", StringComparison.OrdinalIgnoreCase)) return (null, "等待游戏");
            using var file = File.OpenRead(module.FileName);
            string digest = Convert.ToHexString(SHA256.HashData(file));
            if (!Supports(digest))
            {
                using var timeout = CancellationTokenSource.CreateLinkedTokenSource(token);
                timeout.CancelAfter(TimeSpan.FromSeconds(5));
                var released = await client.ReadDpsImageAsync(timeout.Token).ConfigureAwait(false);
                if (!MatchesRelease(released, digest, file.Length, module.FileVersionInfo.FileVersion))
                    return (null, "版本不匹配");
            }
            if (game.HasExited) return (null, "游戏已退出");
            var h = OpenProcess(0x10, false, game.Id); // PROCESS_VM_READ
            if (h.IsInvalid) { h.Dispose(); return (null, "无法读取"); }
            return (new LiveDamage(h, module.BaseAddress.ToInt64()), "");
        }
        catch (Exception e) when (e is HttpRequestException or JsonException or InvalidDataException or OperationCanceledException)
        { return (null, "等待校验"); }
        catch (Exception e) when (e is Win32Exception or InvalidOperationException or IOException or UnauthorizedAccessException)
        { return (null, "无法读取"); }
    }

    private long Read(long address, nuint size = 8)
    {
        if (address is < 0x10000 or > 0x7fffffffffff ||
            !ReadProcessMemory(handle, (nint)address, out long value, size, out var count) || count != size)
            throw new InvalidDataException();
        return size == 4 ? (uint)value : value;
    }

    private long Weak(long control)
    {
        long owner = Read(control);
        return owner > 0 && Read(owner + 8, 4) != 0 ? Read(control + 8) : 0;
    }

    private long Stage()
    {
        long me = Weak(image + 0xbd76828);
        if (me == 0) me = Weak(image + 0xbd76810);
        return me > 0x10000 ? Weak(me - 0x30 + 0x168) : 0;
    }

    private IEnumerable<long> Nodes(long list, int limit)
    {
        long head = Read(list), count = Read(list + 8);
        if (count < 0 || count > limit) throw new InvalidDataException();
        long node = head;
        for (int i = 0; i < count; i++)
        {
            node = Read(node);
            if (node == head) throw new InvalidDataException();
            yield return node;
        }
        if (Read(node) != head || Read(list + 8) != count) throw new InvalidDataException();
    }

    internal Dictionary<ushort, decimal>? Sample(DpsView basis)
    {
        if (basis.Cleared || basis.Members is not { Length: > 0 and <= 16 } members
            || basis.Alive is not { Length: > 0 and <= 256 } alive) return null;
        try
        {
            long stage = Stage();
            if (stage == 0) return null;
            var attackers = new Dictionary<long, ushort>();
            var targets = new HashSet<long>();
            foreach (long node in Nodes(stage + 0x1e0, 768))
            {
                uint key = (uint)Read(node + 16, 4);
                uint type = key >> 16;
                ushort id = (ushort)key;
                if (!(type == 0x111 && members.Any(m => m.Id == id) || type == 0x211 && alive.Contains(id))) continue;
                long actor = Weak(node + 0x20) - 0x30;
                if (actor <= 0 || Read(actor + 0x134, 4) != type || Read(actor + 0x13c, 4) != id) continue;
                if (type == 0x111) attackers[actor] = id;
                else targets.Add(actor);
            }
            if (attackers.Count == 0 || targets.Count == 0) return null;
            var totals = new Dictionary<ushort, decimal>();
            foreach (long monster in targets)
            {
                foreach (long node in Nodes(monster + 0x4690, 128))
                {
                    if (!attackers.TryGetValue(Read(node + 16), out ushort id)) continue;
                    long damage = Read(node + 24);
                    if (damage > 0) totals[id] = totals.GetValueOrDefault(id) + damage;
                }
            }
            return stage == Stage() ? totals : null;
        }
        catch (InvalidDataException) { return null; } // Object removed or stage changing.
    }

    // Each poll starts from the server's immutable kill totals. Never add successive samples.
    internal static DpsView Combine(DpsView basis, IReadOnlyDictionary<ushort, decimal>? sample, long elapsed)
    {
        if (basis.Cleared) return basis;
        if (sample is null || basis.Members is not { Length: > 0 } || basis.Alive is not { Length: > 0 })
            return basis with { Rows = [], Live = false };
        long ms = Math.Max(1, Math.Max(basis.ElapsedMs, elapsed));
        var rows = basis.Rows.ToList();
        foreach (var m in basis.Members)
        {
            var extra = sample.GetValueOrDefault(m.Id);
            if (extra <= 0) continue;
            int index = rows.FindIndex(row => row.Name == m.Name);
            if (index < 0) rows.Add(new(m.Name, extra, 0, 0, m.Job));
            else rows[index] = rows[index] with { Damage = rows[index].Damage + extra };
        }
        decimal total = rows.Sum(row => row.Damage);
        if (total <= 0) return basis;
        return basis with { Live = true, ElapsedMs = ms, Rows = rows.OrderByDescending(row => row.Damage)
            .Select(row => row with { Percent = Math.Round(row.Damage * 100 / total, 1),
                Dps = Math.Round(row.Damage * 1000 / ms) }).ToArray() };
    }

    internal static void Verify()
    {
        if (!Supports(Baseline) || !Supports(Previous) || !Supports(Current) || !Supports(IspinsCounts)
            || !Supports(CloisterCounts) || !Supports(LegionSelector)
            || Supports(LegionSelector[..^1] + "0") || Supports(new string('0', 64)))
            throw new InvalidOperationException("Live DPS version check failed.");
        string future = new('A', 64);
        var published = new UpdateFile("DNF.exe", 232853504, future);
        if (Supports(future) || !MatchesRelease(published, future, published.Size, "47.0.16.0")
            || MatchesRelease(null, future, published.Size, "47.0.16.0")
            || MatchesRelease(published, Baseline, published.Size, "47.0.16.0")
            || MatchesRelease(published, future, published.Size + 1, "47.0.16.0")
            || MatchesRelease(published, future, published.Size, "48.0.0.0")
            || MatchesRelease(published with { Path = "Script.pvf" }, future, published.Size, "47.0.16.0"))
            throw new InvalidOperationException("Live DPS release manifest check failed.");
        var basis = new DpsView(1000, false, [new("A", 10, 100, 10)], [new(1, "A", 2), new(2, "B", 4)], [408]);
        var sample = new Dictionary<ushort, decimal> { [1] = 5, [2] = 35, [99] = 500 };
        var combat = Combine(basis with { Rows = [] }, sample, 1000);
        if (!combat.Live || combat.Rows.Length != 2 || combat.Rows[0].Damage != 35 || combat.Rows[1].Percent != 12.5m
            || Combine(basis with { Members = null }, sample, 1000).Live)
            throw new InvalidOperationException("Live DPS first hit or missing member data failed.");
        var first = Combine(basis, sample, 2000);
        sample[2] = 45;
        var second = Combine(basis, sample, 3000);
        if (!first.Live || first.Rows[0].Percent != 70 || second.Rows[0].Percent != 75
            || second.Rows[1].Damage != 15 || second.Rows[0].Dps != 15
            || Combine(basis with { Alive = [] }, sample, 3500).Rows.Length != 0
            || Combine(basis with { Cleared = true }, sample, 4000).Live || Combine(basis, null, 4500).Rows.Length != 0)
            throw new InvalidOperationException("Live DPS reconciliation failed.");
    }
}
