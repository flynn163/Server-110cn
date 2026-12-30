using System.Buffers.Binary;
using System.Text;

namespace Serve100.Infrastructure.Resources;

/// <summary>
/// Persistent text cache for one PVF identity.
///
/// The cache is an append-only length-prefixed file rather than one file per
/// PVF entry. A PVF contains tens of thousands of small text resources; a
/// directory with one file per entry makes the next startup spend more time in
/// filesystem metadata and antivirus scans than in PVF decoding. The existing
/// file is loaded as UTF-8 once and only requested records are decoded.
/// </summary>
internal sealed class PvfTextDiskCache : IDisposable
{
    private static readonly byte[] Header = "S9A1PVFTEXT2\0"u8.ToArray();
    private const int RecordHeaderBytes = 8;
    private const int MaximumFileBytes = 512 * 1024 * 1024;
    private const int MaximumRecordBytes = 8 * 1024 * 1024;
    private const int MaximumRecords = 1024 * 1024;
    private const int MaximumRecentCharacters = 8 * 1024 * 1024;
    private const int MaximumRecentEntries = 16 * 1024;

    private readonly record struct Record(int Offset, int ByteLength, string? Text = null);

    private readonly object _gate = new();
    private readonly string _path;
    private Dictionary<int, Record> _records = new();
    private byte[] _snapshot = [];
    private FileStream? _append;
    private int _recordCount;
    private int _recentCharacters;
    private int _recentEntries;
    private int _pendingWrites;
    private bool _loaded;
    private bool _canAppend;
    private bool _disposed;

    public PvfTextDiskCache(string cacheDirectory, string sourceSha256) =>
        _path = Path.Combine(cacheDirectory, "pvf-text-v2", sourceSha256.ToUpperInvariant() + ".bin");

    internal void WarmUp()
    {
        lock (_gate)
        {
            if (!_disposed) EnsureLoaded();
        }
    }

    public bool TryRead(int index, int maximumCharacters, out string text)
    {
        lock (_gate)
        {
            text = "";
            if (index < 0 || maximumCharacters < 0 || _disposed) return false;
            EnsureLoaded();
            if (!_records.TryGetValue(index, out var record)) return false;
            if (record.Text is { } written)
            {
                if (written.Length > maximumCharacters) return false;
                text = written;
                return true;
            }
            if (record.Offset < 0) return false;
            var bytes = _snapshot.AsSpan(record.Offset, record.ByteLength);
            if (bytes.Length > maximumCharacters && Encoding.UTF8.GetCharCount(bytes) > maximumCharacters)
                return false;
            text = Encoding.UTF8.GetString(bytes);
            return true;
        }
    }

    public void TryWrite(int index, string text, int maximumCharacters)
    {
        if (index < 0 || text.Length > maximumCharacters || text.Length > MaximumRecordBytes) return;
        lock (_gate)
        {
            if (_disposed) return;
            try
            {
                EnsureLoaded();
                if (!_canAppend || _recordCount >= MaximumRecords || _records.ContainsKey(index)) return;
                int byteLength = Encoding.UTF8.GetByteCount(text);
                long position = _append?.Position ?? Math.Max(_snapshot.Length, Header.Length);
                if (byteLength > MaximumRecordBytes || position + RecordHeaderBytes + byteLength > MaximumFileBytes)
                    return;
                if (!EnsureAppendStream())
                {
                    _canAppend = false;
                    return;
                }
                byte[] bytes = GC.AllocateUninitializedArray<byte>(byteLength);
                Encoding.UTF8.GetBytes(text.AsSpan(), bytes);
                Span<byte> record = stackalloc byte[RecordHeaderBytes];
                BinaryPrimitives.WriteInt32LittleEndian(record, index);
                BinaryPrimitives.WriteInt32LittleEndian(record[4..], byteLength);
                _append!.Write(record);
                _append.Write(bytes);
                _recordCount++;
                // Retain a bounded set of writes until the next open. The provider
                // already keeps a bounded LRU of recently used decoded text.
                string? retained = null;
                if (_recentEntries < MaximumRecentEntries && text.Length <= MaximumRecentCharacters - _recentCharacters)
                {
                    _recentEntries++;
                    _recentCharacters += text.Length;
                    retained = text;
                }
                _records.Add(index, new(-1, 0, retained));
                // Flush in bounded batches. Flushing every tiny PVF entry
                // turns one sequential cache file into thousands of small
                // kernel writes and defeats the single-file layout.
                if (++_pendingWrites >= 256)
                {
                    _append.Flush(flushToDisk: false);
                    _pendingWrites = 0;
                }
            }
            catch (IOException) { _canAppend = false; }
            catch (UnauthorizedAccessException) { _canAppend = false; }
        }
    }

    private void EnsureLoaded()
    {
        if (_loaded) return;
        _loaded = true;
        try
        {
            if (!File.Exists(_path))
            {
                _canAppend = true;
                return;
            }
            using var stream = new FileStream(_path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite,
                64 * 1024, FileOptions.SequentialScan);
            long length = stream.Length;
            if (length == 0)
            {
                _canAppend = true;
                return;
            }
            if (length < Header.Length || length > MaximumFileBytes) return;
            byte[] snapshot = GC.AllocateUninitializedArray<byte>((int)length);
            stream.ReadExactly(snapshot);
            if (!snapshot.AsSpan(0, Header.Length).SequenceEqual(Header)) return;
            _snapshot = snapshot;
            int offset = Header.Length;
            while (snapshot.Length - offset >= RecordHeaderBytes && _recordCount < MaximumRecords)
            {
                var record = snapshot.AsSpan(offset, RecordHeaderBytes);
                int index = BinaryPrimitives.ReadInt32LittleEndian(record);
                int byteLength = BinaryPrimitives.ReadInt32LittleEndian(record[4..]);
                int body = offset + RecordHeaderBytes;
                if (index < 0 || byteLength < 0 || byteLength > MaximumRecordBytes ||
                    snapshot.Length - body < byteLength) break;
                _records[index] = new(body, byteLength);
                _recordCount++;
                offset = body + byteLength;
            }
            // Never append behind an incomplete record that could consume the new bytes.
            _canAppend = offset == snapshot.Length;
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private bool EnsureAppendStream()
    {
        if (_append is not null) return true;
        string? parent = Path.GetDirectoryName(_path);
        if (!string.IsNullOrEmpty(parent)) Directory.CreateDirectory(parent);
        _append = new FileStream(_path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.Read,
            64 * 1024, FileOptions.SequentialScan);
        if (_append.Length != _snapshot.Length)
        {
            _append.Dispose();
            _append = null;
            return false;
        }
        if (_snapshot.Length == 0)
        {
            _append.Write(Header);
            _append.Flush(flushToDisk: false);
        }
        else _append.Position = _snapshot.Length;
        return true;
    }

    public void Dispose() => ReleaseSnapshot();

    internal long ReleaseSnapshot()
    {
        lock (_gate)
        {
            if (_disposed) return 0;
            _disposed = true;
            long bytes = _snapshot.LongLength;
            try { _append?.Dispose(); } catch (IOException) { }
            _append = null;
            _snapshot = [];
            _records = new();
            return bytes;
        }
    }
}
