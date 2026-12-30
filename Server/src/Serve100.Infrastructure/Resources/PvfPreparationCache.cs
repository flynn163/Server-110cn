using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace Serve100.Infrastructure.Resources;

/// <summary>Provider-owned, bounded memoization of pure resource preparation. Never stores player state.</summary>
internal sealed class PvfPreparationCache : IDisposable
{
    private static readonly byte[] Header="S9A1PREP2"u8.ToArray();
    private const int TrailerBytes=32;
    private static readonly JsonSerializerOptions Json=new() { MaxDepth=128 };
    private readonly object _gate=new();
    private readonly string _path,_identity;
    private readonly int _maxEntries;
    private readonly long _maxBytes;
    private Dictionary<string,byte[]> _entries=new(StringComparer.Ordinal);
    private readonly HashSet<string> _accessedCategories=new(StringComparer.Ordinal);
    private bool _loaded,_dirty,_disposed,_unusedEvictionExhausted;
    private long _bytes,_hits,_misses;
    private int _prunedEntries;
    private long _prunedBytes;
    private readonly HashSet<string> _skipped=new(StringComparer.Ordinal);
    internal string Skipped {get{lock(_gate)return string.Join(",",_skipped.Order());}}
    internal (int Entries,long Bytes) Pruned {get{lock(_gate)return(_prunedEntries,_prunedBytes);}}
    private void Skip(string category,string reason){lock(_gate){if(_skipped.Count<32)_skipped.Add(category+":"+reason);}}
    internal PvfPreparationCache(string directory,string identity,int maxEntries=1_572_864,long maxBytes=768L*1024*1024)
    {
        if(maxEntries<1||maxBytes<1)throw new ArgumentOutOfRangeException(nameof(maxEntries));
        _path=Path.Combine(directory,"pvf-prepared-v1.bin");_identity=identity;_maxEntries=maxEntries;_maxBytes=maxBytes;
    }
    internal (int Entries,long Bytes,long Hits,long Misses) Info
    {
        get{lock(_gate)return(_entries.Count,_bytes,Volatile.Read(ref _hits),Volatile.Read(ref _misses));}
    }
    private static string CategoryOf(string compositeKey)
    {
        int sep=compositeKey.IndexOf('\0');
        return sep>=0?compositeKey[..sep]:compositeKey;
    }
    private void RemoveCategoryEntriesLocked(string category,string? exceptKey=null)
    {
        string prefix=category+"\0";
        List<string>? stale=null;
        foreach(var row in _entries)
        {
            if(row.Key.StartsWith(prefix,StringComparison.Ordinal)&&!string.Equals(row.Key,exceptKey,StringComparison.Ordinal))
                (stale??=[]).Add(row.Key);
        }
        if(stale is null)return;
        foreach(string key in stale)
        {
            if(_entries.Remove(key,out var payload))
            {
                long c=Cost(key,payload);
                _bytes-=c;_prunedEntries++;_prunedBytes+=c;_dirty=true;
            }
        }
    }
    private void EvictUnusedCategoriesLocked(long neededBytes,bool needEntrySlot)
    {
        if(_unusedEvictionExhausted||_accessedCategories.Count==0||_entries.Count==0)return;
        List<string>? stale=null;
        long freed=0;
        int removed=0;
        bool reachedEnd=true;
        foreach(var row in _entries)
        {
            if(_accessedCategories.Contains(CategoryOf(row.Key)))continue;
            stale??=[];
            stale.Add(row.Key);
            freed+=Cost(row.Key,row.Value);
            removed++;
            if(neededBytes<=_maxBytes-(_bytes-freed)&&(!needEntrySlot||_entries.Count-removed<_maxEntries))
            {
                reachedEnd=false;
                break;
            }
        }
        if(reachedEnd)
            _unusedEvictionExhausted=true;
        if(stale is null)return;
        foreach(string key in stale)
        {
            if(_entries.Remove(key,out var payload))
            {
                long c=Cost(key,payload);
                _bytes-=c;_prunedEntries++;_prunedBytes+=c;_dirty=true;
            }
        }
    }
    private void PruneUnusedCategoriesLocked()
    {
        if(_accessedCategories.Count==0||_entries.Count==0)return;
        List<string>? stale=null;
        foreach(var row in _entries)
            if(!_accessedCategories.Contains(CategoryOf(row.Key)))
                (stale??=[]).Add(row.Key);
        if(stale is null)return;
        foreach(string key in stale)
        {
            if(_entries.Remove(key,out var payload))
            {
                long c=Cost(key,payload);
                _bytes-=c;_prunedEntries++;_prunedBytes+=c;_dirty=true;
            }
        }
    }
    internal T Cached<T>(string category,string key,Func<T> factory,bool replaceCategory=false) where T:class
    {
        string name=category+"\0"+key;byte[]? payload;
        if(Encoding.UTF8.GetByteCount(name)>1024) return factory();
        lock(_gate){ObjectDisposedException.ThrowIf(_disposed,this);Load();_accessedCategories.Add(category);_entries.TryGetValue(name,out payload);}
        if(payload is not null)
        {
            try
            {
                T value=JsonSerializer.Deserialize<T>(payload,Json)!;
                Interlocked.Increment(ref _hits);
                return value;
            }
            catch(Exception error) when(error is JsonException or NotSupportedException or ArgumentException)
            {lock(_gate){if(_entries.Remove(name))_bytes-=Cost(name,payload);_dirty=true;}}
        }
        Interlocked.Increment(ref _misses);
        // The factory owns rejection and must finish before anything is published.
        T result=factory();
        try{payload=JsonSerializer.SerializeToUtf8Bytes(result,Json);}
        catch(Exception error) when(error is JsonException or NotSupportedException or ArgumentException){Skip(category,error.GetType().Name);return result;}
        long cost=Cost(name,payload);
        lock(_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed,this);
            if(replaceCategory)
                RemoveCategoryEntriesLocked(category,name);
            if(!_entries.ContainsKey(name)&&payload.Length<=128*1024*1024&&cost<=_maxBytes)
            {
                if(_entries.Count>=_maxEntries||cost>_maxBytes-_bytes)
                    EvictUnusedCategoriesLocked(cost,_entries.Count>=_maxEntries);
                if(_entries.Count<_maxEntries&&cost<=_maxBytes-_bytes)
                {_entries.Add(name,payload);_bytes+=cost;_dirty=true;}
                else Skip(category,"admission-"+payload.Length);
            }
            else if(!_entries.ContainsKey(name))Skip(category,"admission-"+payload.Length);
        }
        return result;
    }
    private static long Cost(string key,byte[] bytes)=>Encoding.UTF8.GetByteCount(key)+bytes.Length+40L;
    internal void WarmUp(){lock(_gate){ObjectDisposedException.ThrowIf(_disposed,this);Load();}}
    private void Load()
    {
        if(_loaded)return;_loaded=true;
        try
        {
            const int ChunkBufferBytes=1024*1024;
            using var stream=new FileStream(_path,FileMode.Open,FileAccess.Read,FileShare.Read|FileShare.Delete,ChunkBufferBytes,FileOptions.SequentialScan);
            long fileLength=stream.Length;
            if(fileLength<Header.Length+TrailerBytes+8||fileLength>_maxBytes+4096||fileLength>int.MaxValue)return;
            int bodyLength=(int)(fileLength-TrailerBytes);
            int offset=0,bufPos=0,bufLen=0;
            byte[] readBuf=GC.AllocateUninitializedArray<byte>(Math.Min(ChunkBufferBytes,Math.Max(4096,bodyLength)));
            using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
            void ReadBody(Span<byte> target)
            {
                if(target.Length>bodyLength-offset)throw new InvalidDataException();
                int written=0;
                while(written<target.Length)
                {
                    int avail=bufLen-bufPos;
                    if(avail==0)
                    {
                        int remainBody=bodyLength-offset;
                        int toRead=Math.Min(readBuf.Length,remainBody);
                        int got=stream.Read(readBuf,0,toRead);
                        if(got<=0)throw new InvalidDataException();
                        hash.AppendData(readBuf.AsSpan(0,got));
                        bufPos=0;bufLen=got;avail=got;
                    }
                    int copy=Math.Min(avail,target.Length-written);
                    readBuf.AsSpan(bufPos,copy).CopyTo(target.Slice(written,copy));
                    bufPos+=copy;written+=copy;offset+=copy;
                }
            }
            int ReadInt()
            {
                Span<byte> buf=stackalloc byte[4];
                ReadBody(buf);
                return BinaryPrimitives.ReadInt32LittleEndian(buf);
            }
            Span<byte> headerBuf=stackalloc byte[Header.Length];
            ReadBody(headerBuf);
            if(!headerBuf.SequenceEqual(Header))return;
            int idLength=ReadInt();
            if(idLength<0||idLength>bodyLength-offset-4)throw new InvalidDataException();
            byte[] idBytes=idLength==0?[]:GC.AllocateUninitializedArray<byte>(idLength);
            if(idLength>0)ReadBody(idBytes);
            string storedIdentity=Encoding.UTF8.GetString(idBytes);
            if(storedIdentity!=_identity)return;
            int count=ReadInt();
            if(count<0||count>_maxEntries)return;
            var loaded=new Dictionary<string,byte[]>(count,StringComparer.Ordinal);
            long loadedBytes=0;
            byte[] keyBuf=new byte[1024];
            for(int i=0;i<count;i++)
            {
                int keyLength=ReadInt();
                if(keyLength<1||keyLength>1024||keyLength>bodyLength-offset-4)throw new InvalidDataException();
                ReadBody(keyBuf.AsSpan(0,keyLength));
                string key=Encoding.UTF8.GetString(keyBuf,0,keyLength);
                int length=ReadInt();
                if(length<0||length>128*1024*1024||length>bodyLength-offset)throw new InvalidDataException();
                byte[] payload=length==0?[]:GC.AllocateUninitializedArray<byte>(length);
                if(length>0)ReadBody(payload);
                long cost=Cost(key,payload);
                if(cost>_maxBytes-loadedBytes||!loaded.TryAdd(key,payload))throw new InvalidDataException();
                loadedBytes+=cost;
            }
            if(offset!=bodyLength)throw new InvalidDataException();
            Span<byte> actualDigest=stackalloc byte[TrailerBytes];
            Span<byte> expectedDigest=stackalloc byte[TrailerBytes];
            hash.GetHashAndReset(actualDigest);
            stream.ReadExactly(expectedDigest);
            if(!actualDigest.SequenceEqual(expectedDigest))throw new InvalidDataException();
            // Load runs under _gate before first admission. Publish the verified
            // index itself instead of allocating and hashing a second full table.
            _entries=loaded;
            _bytes=loadedBytes;
        }
        catch(Exception error) when(error is IOException or InvalidDataException or UnauthorizedAccessException or FormatException or ArgumentException)
        {_entries.Clear();_bytes=0;}
    }
    // Only successful complete startup invokes Flush. A fixed pending name bounds disk use;
    // FileShare.None prevents another provider from writing/deleting our pending snapshot.
    internal void Flush(bool pruneUnusedCategories=false)
    {
        lock(_gate)
        {
            if(_disposed)return;
            if(pruneUnusedCategories)PruneUnusedCategoriesLocked();
            if(!_dirty)return;
            string pending=_path+".pending";bool owned=false;FileStream? guard=null;
            try
            {
                const int ChunkBufferBytes=1024*1024;
                Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
                guard=new FileStream(_path+".lock",FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);
                using(var stream=new FileStream(pending,FileMode.Create,FileAccess.Write,FileShare.None,ChunkBufferBytes,FileOptions.SequentialScan))
                {
                    owned=true;
                    using var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                    byte[] writeBuf=GC.AllocateUninitializedArray<byte>(ChunkBufferBytes);
                    int writePos=0;
                    void Drain()
                    {
                        if(writePos==0)return;
                        var span=writeBuf.AsSpan(0,writePos);
                        hash.AppendData(span);
                        stream.Write(span);
                        writePos=0;
                    }
                    void WriteRaw(ReadOnlySpan<byte> data)
                    {
                        if(data.Length>=writeBuf.Length)
                        {
                            Drain();
                            hash.AppendData(data);
                            stream.Write(data);
                            return;
                        }
                        if(writePos+data.Length>writeBuf.Length)Drain();
                        data.CopyTo(writeBuf.AsSpan(writePos));
                        writePos+=data.Length;
                    }
                    void WriteInt(int value)
                    {
                        Span<byte> buf=stackalloc byte[4];
                        BinaryPrimitives.WriteInt32LittleEndian(buf,value);
                        WriteRaw(buf);
                    }
                    WriteRaw(Header);
                    byte[] idBytes=Encoding.UTF8.GetBytes(_identity);
                    WriteInt(idBytes.Length);WriteRaw(idBytes);
                    WriteInt(_entries.Count);
                    byte[] keyBuf=new byte[1024];
                    foreach(var row in _entries)
                    {
                        int keyLen=Encoding.UTF8.GetBytes(row.Key,keyBuf);
                        WriteInt(keyLen);WriteRaw(keyBuf.AsSpan(0,keyLen));
                        WriteInt(row.Value.Length);WriteRaw(row.Value);
                    }
                    Drain();
                    Span<byte> trailer=stackalloc byte[TrailerBytes];
                    hash.GetHashAndReset(trailer);
                    stream.Write(trailer);
                    stream.Flush(true);
                }
                File.Move(pending,_path,true);owned=false;_dirty=false;
            }
            catch(Exception error) when(error is IOException or UnauthorizedAccessException){ }
            finally{if(owned){try{File.Delete(pending);}catch(IOException){}catch(UnauthorizedAccessException){}}guard?.Dispose();}
        }
    }
    public void Dispose(){lock(_gate){_disposed=true;_entries.Clear();_bytes=0;}}
}
