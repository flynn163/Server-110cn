using System.Buffers.Binary;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Serve100.Infrastructure.Resources;
using Serve100.Infrastructure.Resources.NativePvf100;

namespace Serve100.Tests;

internal static class Client110ResourcesTests
{
    internal static IEnumerable<(string, Func<Task>)> Cases(bool full)
    {
        if (full && Environment.GetEnvironmentVariable("DNF110_PVF_PATH") is { Length: > 0 } pvf
            && Environment.GetEnvironmentVariable("DNF110_PROFILE_PATH") is { Length: > 0 } profile)
            yield return ("110CN C160 sewing boxes retain all avatar choices after historical gift prewarm",
                () => SewingBoxPrewarm(pvf, profile));
        yield return ("110CN resource budget policy preserves 100-cap defaults and enables 110CN limits via ForVersion", ResourceBudgetPolicyDefaultsAndVersionResolution);
        yield return ("110CN SegmentedSkEnvelope reads accurately across encrypted prefixes and segment boundaries with bounded prefix cache", SegmentedSkEnvelopeMultiSegmentBoundaryReads);
        yield return ("110CN SegmentedSkEnvelope validates key lengths, truncation, bounds and disposal strictly", SegmentedSkEnvelopeErrorAndBoundaryValidation);
        yield return ("110CN SegmentedSkEnvelope TryReadNkpiHeader and external sk.dat sidecar decoding work end-to-end", SegmentedSkEnvelopeTryReadNkpiHeaderAndSidecarRoundtrip);
    }

    private static Task SewingBoxPrewarm(string pvf, string profile)
    {
        var policy = ResourceBudgetPolicy.Client110;
        using var provider = new PvfResourceProvider(pvf, profile, budgetPolicy: policy);
        var gifts = new LocalPvfGiftBoxCatalog(provider);
        // Warm the earlier cash avatar sets first, leaving the three later sewing boxes for C160.
        var roots = provider.ReadCommerceIndex("stackable").Entries
            .Where(row => row.Key is >= 490705000 and < 490712800
                && row.Value.StartsWith("stackable/cash/", StringComparison.OrdinalIgnoreCase))
            .Where(row =>
            {
                var text = provider.ReadText(row.Value, policy.MaxScriptBytes);
                return text.Contains("装扮", StringComparison.Ordinal) && text.Contains("[booster selection]", StringComparison.Ordinal);
            })
            .Select(row => (uint)row.Key).Order().ToArray();
        gifts.Prepare(roots);
        Check.True(gifts.SpecialProducts.Count() > ResourceBudgetPolicy.Default100.MaxGiftSpecialVariants);
        Check.True(!gifts.UnavailableReasons.Values.Any(reason => reason.Contains("variant budget", StringComparison.Ordinal)));

        foreach (var (id, expected) in new[] { (490712809u, 384), (490712819u, 35), (490712862u, 512) })
        {
            gifts.Prepare([id]);
            var box = gifts.Get(id);
            Check.True(box is not null, $"C160 {id} missing: {gifts.UnavailableReasons.GetValueOrDefault(id)}");
            Check.Equal((ushort)160, box!.RequestOpcode);
            var choices = box.Categories.SelectMany(category => category.Rewards).ToArray();
            Check.Equal(expected, choices.Length);
            Check.True(choices.All(reward => reward.SpecialProduct?.Template.Kind == Serve100.Game.LocalSpecialItemKind.Avatar));
            gifts.Prepare([id]);
            Check.True(ReferenceEquals(box, gifts.Get(id)));
        }
        Check.True(gifts.SpecialProducts.Count() <= policy.MaxGiftSpecialVariants);
        return Task.CompletedTask;
    }

    private static Task ResourceBudgetPolicyDefaultsAndVersionResolution()
    {
        var p100 = ResourceBudgetPolicy.Default100;
        Check.Equal("client100", p100.ProfileName);
        Check.Equal(1024 * 1024, p100.MaxListBytes);
        Check.Equal(1024 * 1024, p100.MaxScriptBytes);
        Check.Equal("character/character.lst", p100.ProbeScriptPath);
        Check.Equal((byte)15, p100.MaxJobId);
        Check.Equal((ushort)100, p100.MaxLevel);
        Check.Equal("map/common/(r)gate_seria.map", p100.SeriaGateMapFallbackPath);
        Check.True(!p100.IsClient110, "Default100 must not report IsClient110");
        Check.Equal(4 * 1024 * 1024, p100.GetCommerceIndexBudget("equipment"));
        Check.Equal(1024 * 1024, p100.GetCommerceIndexBudget("stackable"));
        Check.Equal(2 * 1024 * 1024, p100.MaxCommerceTextBytes);
        Check.Equal(32768, p100.MaxGiftSpecialVariants);
        Check.True(p100.IsSupportedJob(0) && p100.IsSupportedJob(15), "100-cap supports jobs 0..15");
        Check.True(!p100.IsSupportedJob(16), "100-cap rejects Archer job 16");
        Check.True(!p100.IsSupportedLevel(0) && p100.IsSupportedLevel(1) && p100.IsSupportedLevel(100) && !p100.IsSupportedLevel(101), "100-cap supports levels 1..100");

        var p110 = ResourceBudgetPolicy.Client110;
        Check.Equal("client110", p110.ProfileName);
        Check.Equal(8 * 1024 * 1024, p110.MaxListBytes);
        Check.True(p110.MaxListBytes > 1_171_600 && p110.MaxListBytes > 2_792_310, "110CN MaxListBytes must accommodate stackable.lst and equipment.lst");
        Check.Equal(4 * 1024 * 1024, p110.MaxScriptBytes);
        Check.True(p110.MaxScriptBytes > 1_345_365, "110CN MaxScriptBytes must accommodate large etc/iteminfo.dat and cerashop scripts");
        Check.Equal("list/character.lst", p110.ProbeScriptPath);
        Check.Equal((byte)16, p110.MaxJobId);
        Check.Equal((ushort)110, p110.MaxLevel);
        Check.Equal("map/common/gate_seria_0.map", p110.SeriaGateMapFallbackPath);
        Check.True(p110.IsClient110, "Client110 must report IsClient110");
        Check.Equal(8 * 1024 * 1024, p110.GetCommerceIndexBudget("equipment"));
        Check.Equal(8 * 1024 * 1024, p110.GetCommerceIndexBudget("stackable"));
        Check.Equal(4 * 1024 * 1024, p110.MaxCommerceTextBytes);
        Check.Equal(65536, p110.MaxGiftSpecialVariants);
        Check.True(p110.IsSupportedJob(16) && !p110.IsSupportedJob(17), "110CN supports Archer job 16 only up to MaxJobId");
        Check.True(!p110.IsSupportedLevel(0) && p110.IsSupportedLevel(110) && !p110.IsSupportedLevel(111), "110CN supports levels 1..110");

        foreach (string? token in new string?[] { null, "", "   ", "100", " 100 ", "100cn", "client100", "DEFAULT", "default100" })
        {
            Check.Equal(p100, ResourceBudgetPolicy.ForVersion(token));
            Check.True(ResourceBudgetPolicy.TryForVersion(token, out var resolved) && resolved == p100, $"TryForVersion({token ?? "<null>"}) -> Default100");
        }

        foreach (string token in new[] { "110", " 110 ", "110cn", "110CN", "client110", "Client110" })
        {
            Check.Equal(p110, ResourceBudgetPolicy.ForVersion(token));
            Check.True(ResourceBudgetPolicy.TryForVersion(token, out var resolved) && resolved == p110, $"TryForVersion({token}) -> Client110");
        }

        foreach (string invalid in new[] { "95", "115", "120", "unknown" })
        {
            Check.True(!ResourceBudgetPolicy.TryForVersion(invalid, out var unresolved) && unresolved is null, $"TryForVersion({invalid}) must fail");
            Check.Throws<ArgumentException>(() => ResourceBudgetPolicy.ForVersion(invalid));
        }

        Check.Throws<ArgumentException>(() => p100.GetCommerceIndexBudget(" "));
        return Task.CompletedTask;
    }

    private static Task SegmentedSkEnvelopeMultiSegmentBoundaryReads()
    {
        string tempDir = CreateTempDirectory();
        try
        {
            // Case A: Compact 3-segment container (segmentSize=4096, prefix=256, short last segment = 1500B).
            VerifyMultiSegmentContainer(tempDir, "compact3seg.pvf", segmentCount: 3, segmentSize: 4096, encryptedPrefixSize: 256, lastSegmentLength: 1500, seed: 0x11001);

            // Case B: Default 10 KiB (0x2800) encrypted prefix across 3 segments (20 KiB segments -> ~52 KiB file).
            VerifyMultiSegmentContainer(
                tempDir,
                "prefix10k3seg.pvf",
                segmentCount: 3,
                segmentSize: SegmentedSkEnvelope.DefaultEncryptedPrefixSize * 2,
                encryptedPrefixSize: SegmentedSkEnvelope.DefaultEncryptedPrefixSize,
                lastSegmentLength: SegmentedSkEnvelope.DefaultEncryptedPrefixSize + 0x0923,
                seed: 0x11002);
        }
        finally
        {
            CleanupTempDirectory(tempDir);
        }

        return Task.CompletedTask;
    }

    private static Task SegmentedSkEnvelopeErrorAndBoundaryValidation()
    {
        string tempDir = CreateTempDirectory();
        try
        {
            const int segmentSize = 4096;
            const int prefixSize = 256;
            byte[][] validKeys = CreateDeterministicKeys(3, seed: 0x22001);
            byte[] plain = CreateDeterministicBytes(segmentSize * 2 + 1000, seed: 0x22002);
            byte[] encrypted = EncryptSegmented(plain, validKeys, segmentSize, prefixSize);
            string validPath = Path.Combine(tempDir, "valid.pvf");
            File.WriteAllBytes(validPath, encrypted);

            // Invalid constructor arguments and key lengths.
            Check.Throws<ArgumentException>(() => { using var _ = new SegmentedSkEnvelope("", validKeys, segmentSize, prefixSize); });
            Check.Throws<ArgumentNullException>(() => { using var _ = new SegmentedSkEnvelope(validPath, null!, segmentSize, prefixSize); });
            Check.Throws<ArgumentException>(() => { using var _ = new SegmentedSkEnvelope(validPath, Array.Empty<byte[]>(), segmentSize, prefixSize); });
            Check.Throws<ArgumentException>(() => { using var _ = new SegmentedSkEnvelope(validPath, [validKeys[0], null!, validKeys[2]], segmentSize, prefixSize); });
            Check.Throws<ArgumentException>(() => { using var _ = new SegmentedSkEnvelope(validPath, [new byte[16], validKeys[1], validKeys[2]], segmentSize, prefixSize); });
            Check.Throws<ArgumentException>(() => { using var _ = new SegmentedSkEnvelope(validPath, [validKeys[0], new byte[31], validKeys[2]], segmentSize, prefixSize); });
            Check.Throws<ArgumentException>(() => { using var _ = new SegmentedSkEnvelope(validPath, [validKeys[0], validKeys[1], new byte[33]], segmentSize, prefixSize); });

            // Invalid segment / prefix geometry.
            Check.Throws<ArgumentOutOfRangeException>(() => { using var _ = new SegmentedSkEnvelope(validPath, validKeys, segmentSize: 0, prefixSize); });
            Check.Throws<ArgumentOutOfRangeException>(() => { using var _ = new SegmentedSkEnvelope(validPath, validKeys, segmentSize, encryptedPrefixSize: 0); });
            Check.Throws<ArgumentOutOfRangeException>(() => { using var _ = new SegmentedSkEnvelope(validPath, validKeys, segmentSize, encryptedPrefixSize: segmentSize + 16); });
            Check.Throws<ArgumentOutOfRangeException>(() => { using var _ = new SegmentedSkEnvelope(validPath, validKeys, segmentSize, encryptedPrefixSize: 250); });

            // Empty file, truncated final encrypted prefix, oversized file, and mismatched key count.
            string emptyPath = Path.Combine(tempDir, "empty.pvf");
            File.WriteAllBytes(emptyPath, Array.Empty<byte>());
            Check.Throws<InvalidDataException>(() => { using var _ = new SegmentedSkEnvelope(emptyPath, [validKeys[0]], segmentSize, prefixSize); });

            string truncatedPath = Path.Combine(tempDir, "truncated.pvf");
            File.WriteAllBytes(truncatedPath, encrypted.AsSpan(0, segmentSize * 2 + prefixSize - 1).ToArray());
            Check.Throws<InvalidDataException>(() => { using var _ = new SegmentedSkEnvelope(truncatedPath, validKeys, segmentSize, prefixSize); });

            string oversizedPath = Path.Combine(tempDir, "oversized.pvf");
            File.WriteAllBytes(oversizedPath, new byte[segmentSize * 3 + 1]);
            Check.Throws<InvalidDataException>(() => { using var _ = new SegmentedSkEnvelope(oversizedPath, validKeys, segmentSize, prefixSize); });

            byte[][] tooManyKeys = CreateDeterministicKeys(4, seed: 0x22003);
            Check.Throws<InvalidDataException>(() => { using var _ = new SegmentedSkEnvelope(validPath, tooManyKeys, segmentSize, prefixSize); });

            // Out-of-bounds reads and post-Dispose access.
            var envelope = new SegmentedSkEnvelope(validPath, validKeys, segmentSize, prefixSize);
            try
            {
                Check.Throws<ArgumentOutOfRangeException>(() => envelope.ReadBytes(-1, 1));
                Check.Throws<ArgumentOutOfRangeException>(() => envelope.ReadBytes(0, -1));
                Check.Throws<ArgumentOutOfRangeException>(() => envelope.ReadBytes(envelope.Length, 1));
                Check.Throws<ArgumentOutOfRangeException>(() => envelope.ReadBytes(envelope.Length - 4, 5));
                Check.Throws<ArgumentOutOfRangeException>(() => envelope.ReadBytes(long.MaxValue, 1));

                Check.Throws<ArgumentOutOfRangeException>(() => envelope.ReadExactly(-1, new byte[4]));
                Check.Throws<ArgumentOutOfRangeException>(() => envelope.ReadExactly(envelope.Length - 2, new byte[3]));
                Check.Throws<ArgumentOutOfRangeException>(() => envelope.ReadExactly(long.MaxValue, new byte[1]));
            }
            finally
            {
                envelope.Dispose();
            }

            // Dispose is idempotent; any read after Dispose throws ObjectDisposedException.
            envelope.Dispose();
            Check.Throws<ObjectDisposedException>(() => envelope.ReadBytes(0, 1));
            Check.Throws<ObjectDisposedException>(() => envelope.ReadExactly(0, new byte[1]));
        }
        finally
        {
            CleanupTempDirectory(tempDir);
        }

        return Task.CompletedTask;
    }

    private static Task SegmentedSkEnvelopeTryReadNkpiHeaderAndSidecarRoundtrip()
    {
        string tempDir = CreateTempDirectory();
        try
        {
            const int segmentSize = 4096;
            const int prefixSize = 256;
            const int totalLength = segmentSize * 2 + 1500;

            // Construct a valid synthetic client100_sk_nkpi container whose NameSection starts at offset 240
            // (inside segment 0's encrypted prefix) and crosses the 256-byte prefix boundary into plaintext.
            byte[] plainNkpi = BuildSyntheticClient100Nkpi(
                totalLength,
                out int expectedNameSize,
                out long expectedStringAOffset,
                out byte[] expectedEncStrA,
                out long expectedStringWOffset,
                out byte[] expectedEncStrW,
                out int expectedBodySize);

            byte[][] segKeys3 = CreateDeterministicKeys(3, seed: 0x33001);
            byte[] encryptedNkpi = EncryptSegmented(plainNkpi, segKeys3, segmentSize, prefixSize);
            string pvfPath = Path.Combine(tempDir, "synthetic_110.pvf");
            File.WriteAllBytes(pvfPath, encryptedNkpi);

            // Generate an ephemeral runtime-only RSA-1024 keypair and random masterKey to exercise sk.dat decoding.
            using var rsa = RSA.Create(1024);
            byte[] masterKey = CreateDeterministicBytes(32, seed: 0x33002);
            string profilePath = Path.Combine(tempDir, "ephemeral_profile.json");
            File.WriteAllText(profilePath, JsonSerializer.Serialize(new
            {
                rsaPem = rsa.ExportRSAPrivateKeyPem(),
                masterKey = Convert.ToHexString(masterKey)
            }));

            // 1) Test 9-key table (288B = 256B CBC-wrapped + 32B tail) to verify exact 256-byte CBC alignment behavior.
            byte[][] segKeys9 = CreateDeterministicKeys(9, seed: 0x33003);
            byte[] sidecar9 = BuildSyntheticSidecar(rsa, masterKey, segKeys9, rsaPlainChunkSize: 96);
            byte[][] decodedKeys9 = SegmentedSkEnvelope.DecodeSegmentKeys(sidecar9, profilePath);
            Check.Equal(9, decodedKeys9.Length);
            for (int i = 0; i < 9; i++)
                Check.Bytes(segKeys9[i], decodedKeys9[i]);

            // 2) Open the 3-segment NKPI via OpenWithSidecar and parse its header via TryReadNkpiHeader.
            byte[] sidecar3 = BuildSyntheticSidecar(rsa, masterKey, segKeys3, rsaPlainChunkSize: 96);
            string sidecarPath = Path.Combine(tempDir, "sk.dat");
            File.WriteAllBytes(sidecarPath, sidecar3);

            using (var envelope = SegmentedSkEnvelope.OpenWithSidecar(pvfPath, sidecarPath, profilePath, segmentSize, prefixSize))
            {
                Check.Equal((long)totalLength, envelope.Length);
                Check.Equal(3, envelope.SegmentCount);
                Check.Equal(3 * prefixSize, envelope.CachedEncryptedPrefixBytes);

                Check.True(SegmentedSkEnvelope.TryReadNkpiHeader(envelope, out var header), "TryReadNkpiHeader must succeed on valid synthetic client100_sk_nkpi");
                Check.Equal("iNfO", header.HeaderKey);
                Check.True(header.IsClient100Family, "Header must identify client100/110 iNfO family");
                Check.Equal(SegmentedSkEnvelope.NkpiMagicSignature, header.Magic);
                Check.Equal(2, header.FileCount);
                Check.Equal(1, header.GroupCount);
                Check.Equal(144, header.HashSize);
                Check.Equal(expectedNameSize, header.NameSize);
                Check.Equal(expectedBodySize, header.BodySize);
                Check.Equal(48L, header.FileTableOffset);
                Check.Equal(96L, header.HashOffset);
                Check.Equal(240L, header.NameOffset);
                Check.Equal(240L + expectedNameSize, header.GroupOffset);
                Check.Equal(240L + expectedNameSize + 8L, header.BodyOffset);
                Check.Equal(expectedStringAOffset, header.StringAOffset);
                Check.Equal(expectedEncStrA.Length, header.StringASize);
                Check.Equal(expectedStringWOffset, header.StringWOffset);
                Check.Equal(expectedEncStrW.Length, header.StringWSize);

                // Verify the payload bytes at StringAOffset / StringWOffset match the encrypted pools bit-for-bit.
                Check.Bytes(expectedEncStrA, envelope.ReadBytes(header.StringAOffset, header.StringASize));
                Check.Bytes(expectedEncStrW, envelope.ReadBytes(header.StringWOffset, header.StringWSize));
            }

            // 3) Wrong keys must fail NKPI header recognition cleanly without throwing.
            byte[][] wrongKeys = CreateDeterministicKeys(3, seed: 0x33099);
            using (var badEnvelope = new SegmentedSkEnvelope(pvfPath, wrongKeys, segmentSize, prefixSize))
            {
                Check.True(!SegmentedSkEnvelope.TryReadNkpiHeader(badEnvelope, out var badHeader), "TryReadNkpiHeader must return false when decrypted with wrong keys");
                Check.Equal(default(NkpiArchiveHeader), badHeader);
            }

            // 4) Non-empty invalid sidecar / profile inputs must fail explicitly.
            Check.Throws<InvalidDataException>(() => SegmentedSkEnvelope.DecodeSegmentKeys(sidecar3, ""));
            Check.Throws<InvalidDataException>(() => SegmentedSkEnvelope.DecodeSegmentKeys([1, 2, 3], profilePath));
        }
        finally
        {
            CleanupTempDirectory(tempDir);
        }

        return Task.CompletedTask;
    }

    private static void VerifyMultiSegmentContainer(
        string tempDir,
        string fileName,
        int segmentCount,
        int segmentSize,
        int encryptedPrefixSize,
        int lastSegmentLength,
        int seed)
    {
        int totalLength = (segmentCount - 1) * segmentSize + lastSegmentLength;
        byte[] plain = CreateDeterministicBytes(totalLength, seed);
        byte[][] keys = CreateDeterministicKeys(segmentCount, seed + 100);
        byte[] encrypted = EncryptSegmented(plain, keys, segmentSize, encryptedPrefixSize);

        // Verify on-disk layout actually encrypts each prefix and leaves each segment tail in plaintext.
        for (int s = 0; s < segmentCount; s++)
        {
            int segStart = s * segmentSize;
            Check.True(!encrypted.AsSpan(segStart, encryptedPrefixSize).SequenceEqual(plain.AsSpan(segStart, encryptedPrefixSize)),
                $"Segment {s} prefix on disk must be ciphertext");
            int tailStart = segStart + encryptedPrefixSize;
            int tailLen = Math.Min(segmentSize, totalLength - segStart) - encryptedPrefixSize;
            Check.True(encrypted.AsSpan(tailStart, tailLen).SequenceEqual(plain.AsSpan(tailStart, tailLen)),
                $"Segment {s} plaintext tail on disk must remain unencrypted");
        }

        string pvfPath = Path.Combine(tempDir, fileName);
        File.WriteAllBytes(pvfPath, encrypted);

        using var envelope = new SegmentedSkEnvelope(pvfPath, keys, segmentSize, encryptedPrefixSize);
        Check.Equal((long)totalLength, envelope.Length);
        Check.Equal(segmentCount, envelope.SegmentCount);
        Check.Equal(segmentSize, envelope.SegmentSize);
        Check.Equal(encryptedPrefixSize, envelope.EncryptedPrefixSize);
        Check.Equal(segmentCount * encryptedPrefixSize, envelope.CachedEncryptedPrefixBytes);
        Check.True(envelope.CachedEncryptedPrefixBytes < envelope.Length, "Resident prefix cache must stay strictly smaller than full container length");

        // Targeted boundary reads: inside prefix, inside plaintext, across prefix edge, across segment edges, full file, zero length.
        (long Offset, int Length)[] probes =
        [
            (0, 0),
            (totalLength, 0),
            (0, 32),
            (encryptedPrefixSize - 37, 74),                                       // cross segment 0 prefix -> plain
            (encryptedPrefixSize + 19, 128),                                      // pure segment 0 plain
            (segmentSize - 41, 82),                                               // cross segment 0 plain -> segment 1 prefix
            (segmentSize - 23, encryptedPrefixSize + 64),                         // segment 0 plain -> full segment 1 prefix -> segment 1 plain
            (segmentSize + encryptedPrefixSize - 1, 2),                           // exact 2-byte seam at segment 1 prefix end
            ((long)(segmentCount - 1) * segmentSize - 15, encryptedPrefixSize + 30), // cross into final segment prefix and tail
            (totalLength - 31, 31),                                               // final bytes of short last segment
            (17, totalLength - 34),                                               // span all 3 segments end-to-end
            (0, totalLength)                                                      // entire file
        ];

        foreach (var (offset, length) in probes)
        {
            byte[] expected = plain.AsSpan((int)offset, length).ToArray();
            Check.Bytes(expected, envelope.ReadBytes(offset, length));

            byte[] spanTarget = new byte[length];
            envelope.ReadExactly(offset, spanTarget);
            Check.Bytes(expected, spanTarget);
        }

        // Prime-step sliding scan across the entire container to catch any off-by-one boundary error.
        const int step = 193;
        byte[] scratch = new byte[step];
        for (int pos = 0; pos < totalLength; pos += step)
        {
            int len = Math.Min(step, totalLength - pos);
            Span<byte> slice = scratch.AsSpan(0, len);
            envelope.ReadExactly(pos, slice);
            Check.True(slice.SequenceEqual(plain.AsSpan(pos, len)), $"Sliding read mismatch at offset {pos}, len {len}");
        }
    }

    private static byte[] BuildSyntheticClient100Nkpi(
        int totalPlainLength,
        out int nameSize,
        out long stringAOffset,
        out byte[] encStrA,
        out long stringWOffset,
        out byte[] encStrW,
        out int bodySize)
    {
        const int headerSize = 48;
        const int fileCount = 2;
        const int fileItemSize = 24;
        const int hashSize = 144;
        const int groupCount = 1;
        const int groupItemSize = 8;

        encStrA = PvfArchive.DecryptPString("stAs", ZlibCompress(Encoding.ASCII.GetBytes("probe.txt\0synthetic\0")));
        encStrW = PvfArchive.DecryptPString("stWs", ZlibCompress(Encoding.Unicode.GetBytes("list/character.lst\0list/equipment.lst\0")));

        using var nameStream = new MemoryStream();
        nameStream.Write(new byte[8]); // 8-byte NameSection prefix
        WritePoolRecord(nameStream, 0xE7ADF7EAu, encStrA);
        WritePoolRecord(nameStream, 0xB8DEA7ACu, encStrW);
        byte[] nameSection = nameStream.ToArray();
        nameSize = nameSection.Length;

        long nameOffset = headerSize + fileCount * fileItemSize + hashSize; // 48 + 48 + 144 = 240
        stringAOffset = nameOffset + 8 + 8;                                 // 256 (exact prefix/plain boundary!)
        stringWOffset = stringAOffset + encStrA.Length + 8;

        int fixedPrefixBytes = checked((int)(nameOffset + nameSize + groupCount * groupItemSize));
        bodySize = totalPlainLength - fixedPrefixBytes;
        Check.True(bodySize > 0, "Synthetic NKPI container must have positive body size");

        byte[] headerPlain = new byte[headerSize];
        BinaryPrimitives.WriteUInt32LittleEndian(headerPlain.AsSpan(0, 4), SegmentedSkEnvelope.NkpiMagicSignature);
        BinaryPrimitives.WriteInt32LittleEndian(headerPlain.AsSpan(24, 4), fileCount);
        BinaryPrimitives.WriteInt32LittleEndian(headerPlain.AsSpan(32, 4), bodySize);
        BinaryPrimitives.WriteInt32LittleEndian(headerPlain.AsSpan(36, 4), groupCount);
        BinaryPrimitives.WriteInt32LittleEndian(headerPlain.AsSpan(40, 4), hashSize);
        BinaryPrimitives.WriteInt32LittleEndian(headerPlain.AsSpan(44, 4), nameSize);
        byte[] encHeader = PvfArchive.DecryptProtectedCore("iNfO", headerPlain, 0x269EC3u);

        byte[] groupPlain = new byte[groupItemSize];
        BinaryPrimitives.WriteInt32LittleEndian(groupPlain.AsSpan(0, 4), bodySize);
        byte[] encGroup = PvfArchive.DecryptProtectedCore("Gidx", groupPlain, 0x269EC3u);

        byte[] full = new byte[totalPlainLength];
        int cursor = 0;
        encHeader.CopyTo(full, cursor); cursor += headerSize;
        cursor += fileCount * fileItemSize; // zeroed synthetic file table
        cursor += hashSize;                 // zeroed synthetic hash table
        nameSection.CopyTo(full, cursor); cursor += nameSize;
        encGroup.CopyTo(full, cursor); cursor += groupItemSize;
        CreateDeterministicBytes(bodySize, seed: 0x44001).CopyTo(full, cursor);
        return full;
    }

    private static void WritePoolRecord(Stream stream, uint xorConst, byte[] encryptedPayload)
    {
        Span<byte> meta = stackalloc byte[8];
        BinaryPrimitives.WriteUInt32LittleEndian(meta.Slice(0, 4), unchecked((uint)encryptedPayload.Length) ^ xorConst);
        BinaryPrimitives.WriteUInt32LittleEndian(meta.Slice(4, 4), 0u);
        stream.Write(meta);
        stream.Write(encryptedPayload);
    }

    private static byte[] ZlibCompress(byte[] data)
    {
        using var output = new MemoryStream();
        using (var zlib = new ZLibStream(output, CompressionLevel.Fastest, leaveOpen: true))
        {
            zlib.Write(data, 0, data.Length);
        }
        return output.ToArray();
    }

    private static byte[] BuildSyntheticSidecar(RSA rsa, byte[] masterKey, IReadOnlyList<byte[]> segmentKeys, int rsaPlainChunkSize)
    {
        byte[] raw = new byte[segmentKeys.Count * SegmentedSkEnvelope.AesKeySizeBytes];
        for (int i = 0; i < segmentKeys.Count; i++)
            segmentKeys[i].CopyTo(raw, i * SegmentedSkEnvelope.AesKeySizeBytes);

        int cbcLength = raw.Length / 256 * 256;
        if (cbcLength > 0)
        {
            using var aes = Aes.Create();
            aes.Key = masterKey;
            byte[] zeroIv = new byte[SegmentedSkEnvelope.AesBlockSizeBytes];
            aes.EncryptCbc(raw.AsSpan(0, cbcLength), zeroIv, PaddingMode.None).CopyTo(raw, 0);
        }

        using var sidecar = new MemoryStream();
        for (int offset = 0; offset < raw.Length; offset += rsaPlainChunkSize)
        {
            int len = Math.Min(rsaPlainChunkSize, raw.Length - offset);
            byte[] cipherBlock = rsa.Encrypt(raw.AsSpan(offset, len).ToArray(), RSAEncryptionPadding.Pkcs1);
            sidecar.Write(cipherBlock, 0, cipherBlock.Length);
        }
        return sidecar.ToArray();
    }

    private static byte[] EncryptSegmented(byte[] plain, IReadOnlyList<byte[]> keys, int segmentSize, int encryptedPrefixSize)
    {
        byte[] result = (byte[])plain.Clone();
        byte[] zeroIv = new byte[SegmentedSkEnvelope.AesBlockSizeBytes];
        using var aes = Aes.Create();
        for (int i = 0; i < keys.Count; i++)
        {
            int offset = i * segmentSize;
            aes.Key = keys[i];
            byte[] cipher = aes.EncryptCbc(result.AsSpan(offset, encryptedPrefixSize), zeroIv, PaddingMode.None);
            cipher.CopyTo(result, offset);
        }
        return result;
    }

    private static byte[][] CreateDeterministicKeys(int count, int seed)
    {
        var rng = new Random(seed);
        var keys = new byte[count][];
        for (int i = 0; i < count; i++)
        {
            keys[i] = new byte[SegmentedSkEnvelope.AesKeySizeBytes];
            rng.NextBytes(keys[i]);
        }
        return keys;
    }

    private static byte[] CreateDeterministicBytes(int length, int seed)
    {
        var rng = new Random(seed);
        byte[] data = new byte[length];
        rng.NextBytes(data);
        return data;
    }

    private static string CreateTempDirectory()
    {
        string baseDir = string.IsNullOrWhiteSpace(Program.Work) ? Path.GetTempPath() : Program.Work;
        string dir = Path.Combine(baseDir, "client110-resources-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static void CleanupTempDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
                Directory.Delete(path, recursive: true);
        }
        catch
        {
        }
    }
}
