using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using Microsoft.Win32.SafeHandles;

namespace DNF110.CloudLauncher;

// This client keeps per-attacker cumulative counters on each monster. Read only the
// current stage of the process launched by this launcher. No counters leave this window.
internal sealed class LiveDamage : IDisposable
{
    // Same 47.0.16.0 damage layout. Only these exact images have been checked.
    private const string Baseline = "E33229FD15B3E331AC95D8ADD33F40BD8AAEFA9392C4BFB5173E51DE164DE22B";
    private const string Previous = "8369DD5B5A0FB25D6F740A69540BF7E5D0168B097DCE4FBF8670537756249BD6";
    private const string Current = "B243A6FD8B49D3A05CD61E49C9274E00A015B3AF330E8304FB22D15565BCBB5F";
    private static bool Supports(string sha256) => sha256 is Baseline or Previous or Current;

    private readonly SafeProcessHandle handle;
    private readonly long image;

    [DllImport("kernel32.dll")]
    private static extern SafeProcessHandle OpenProcess(uint access, bool inherit, int pid);
    [DllImport("kernel32.dll")]
    private static extern bool ReadProcessMemory(SafeProcessHandle process, nint address,
        out long value, nuint size, out nuint bytes);

    private LiveDamage(SafeProcessHandle h, long module) => (handle, image) = (h, module);
    public void Dispose() => handle.Dispose();

    internal static LiveDamage? Open(Process game)
    {
        try
        {
            if (!Environment.Is64BitProcess || game.HasExited || game.MainModule is not { } module
                || !string.Equals(module.ModuleName, "DNF.exe", StringComparison.OrdinalIgnoreCase)) return null;
            using var file = File.OpenRead(module.FileName);
            if (!Supports(Convert.ToHexString(SHA256.HashData(file))) || game.HasExited) return null;
            var h = OpenProcess(0x10, false, game.Id); // PROCESS_VM_READ
            if (h.IsInvalid) { h.Dispose(); return null; }
            return new(h, module.BaseAddress.ToInt64());
        }
        catch (Exception e) when (e is Win32Exception or InvalidOperationException or IOException or UnauthorizedAccessException)
        { return null; }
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
        if (basis.Cleared || sample is null || basis.Members is null || basis.Alive is not { Length: > 0 }) return basis;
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
        if (!Supports(Baseline) || !Supports(Previous) || !Supports(Current) || Supports(new string('0', 64)))
            throw new InvalidOperationException("Live DPS version check failed.");
        var basis = new DpsView(1000, false, [new("A", 10, 100, 10)], [new(1, "A", 2), new(2, "B", 4)], [408]);
        var sample = new Dictionary<ushort, decimal> { [1] = 5, [2] = 35, [99] = 500 };
        var combat = Combine(basis with { Rows = [] }, sample, 1000);
        if (!combat.Live || combat.Rows.Length != 2 || combat.Rows[0].Damage != 35 || combat.Rows[1].Percent != 12.5m
            || Combine(basis with { Members = null }, sample, 1000).Live)
            throw new InvalidOperationException("Live DPS first hit or legacy fallback failed.");
        var first = Combine(basis, sample, 2000);
        sample[2] = 45;
        var second = Combine(basis, sample, 3000);
        if (!first.Live || first.Rows[0].Percent != 70 || second.Rows[0].Percent != 75
            || second.Rows[1].Damage != 15 || second.Rows[0].Dps != 15
            || Combine(basis with { Alive = [] }, sample, 3500).Rows[0].Damage != 10
            || Combine(basis with { Cleared = true }, sample, 4000).Live || Combine(basis, null, 4500) != basis)
            throw new InvalidOperationException("Live DPS reconciliation failed.");
    }
}
