using System.Buffers.Binary;
using System.Collections.Frozen;
using System.Collections.Immutable;
using System.Globalization;
using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Serve100.Game;
using Serve100.Infrastructure.Resources.NativePvf100;

namespace Serve100.Infrastructure.Resources;

public sealed record ResourceIndex(string SourcePath, IReadOnlyDictionary<long,string> Entries);

/// <summary>Read-only adapter with a fixed archive identity and bounded shared resource loads.</summary>
public sealed class PvfResourceProvider : IResourceProvider
{
    private const string ArchiveIdentityVersion = "archive-v1";
    private const string PreparedIdentityVersion = "prep-v2";
    private readonly object _gate = new();
    private readonly string _path;
    private readonly string? _clientProfilePath;
    private readonly bool _stableSource;
    private readonly string? _sourceSha256;
    private readonly (long Bytes, long LastWriteUtcTicks)? _verifiedSourceMetadata;
    private readonly string? _archiveIdentity;
    private readonly string? _preparedIdentity;
    private readonly string? _stringPoolCachePath;
    private readonly string? _indexCachePath;
    private readonly PvfTextDiskCache? _textDiskCache;
    private PvfPreparationCache? _preparationCache;
    private readonly ResourceCacheSettings _settings;
    private readonly ResourceBudgetPolicy _budgetPolicy;
    private readonly ResourceLoadObserver? _observer;
    private readonly ResourceReadCache<int, string> _texts;
    private readonly ResourceReadCache<(int Entry,string Category),ResourceIndex> _indices;
    internal ResourceReadCacheInfo IndexCacheInfo=>_indices.Info;
    private readonly ResourceReadCache<int,string> _commerceTexts;
    private readonly ResourceReadCache<int,string> _fateAbilityText=new(4*1024*1024,1,1,static text=>text.Length,4*1024*1024);
    internal ResourceReadCacheInfo CommerceTextCacheInfo=>_commerceTexts.Info;
    private PvfArchive? _archive;
    private Lazy<PvfArchive>? _opening;
    private int _readers;
    private bool _closing;
    private bool _disposed;

    public PvfResourceProvider(string path, string? clientProfilePath = null, string? cacheDirectory = null, string? sourceSha256 = null, bool stableSource = false, ResourceBudgetPolicy? budgetPolicy = null)
        : this(path, clientProfilePath, ResourceCacheSettings.Default, null, cacheDirectory, sourceSha256, stableSource, budgetPolicy, null) { }

    public PvfResourceProvider(string path, string? clientProfilePath, string? cacheDirectory, string? sourceSha256, bool stableSource, ResourceBudgetPolicy? budgetPolicy, (long Bytes, long LastWriteUtcTicks)? verifiedSourceMetadata)
        : this(path, clientProfilePath, ResourceCacheSettings.Default, null, cacheDirectory, sourceSha256, stableSource, budgetPolicy, verifiedSourceMetadata) { }

    internal PvfResourceProvider(string path, string? clientProfilePath, ResourceCacheSettings settings,
        ResourceLoadObserver? observer = null, string? cacheDirectory = null, string? sourceSha256 = null, bool stableSource = false, ResourceBudgetPolicy? budgetPolicy = null,
        (long Bytes, long LastWriteUtcTicks)? verifiedSourceMetadata = null)
    {
        _path = path;
        _stableSource=stableSource;_sourceSha256=sourceSha256;
        _verifiedSourceMetadata = verifiedSourceMetadata;
        _clientProfilePath = clientProfilePath;
        _budgetPolicy = budgetPolicy ?? ResourceBudgetPolicy.Default100;
        if(!string.IsNullOrWhiteSpace(cacheDirectory)&&!string.IsNullOrWhiteSpace(sourceSha256))
        {
            string Fingerprint(string? file)=>file is not null&&File.Exists(file)
                ?Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(file))):"<MISSING>";
            string archiveIdentity=Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(string.Join("\n",
                ArchiveIdentityVersion,sourceSha256.ToUpperInvariant(),Fingerprint(clientProfilePath),
                Fingerprint(Path.Combine(Path.GetDirectoryName(Path.GetFullPath(path))!,"sk.dat"))))));
            string preparedIdentity=Convert.ToHexString(SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(string.Join("\n",
                PreparedIdentityVersion,archiveIdentity,CultureInfo.CurrentCulture.Name))));
            _archiveIdentity=archiveIdentity;
            _preparedIdentity=preparedIdentity;
            _textDiskCache=new(cacheDirectory,archiveIdentity);
            _preparationCache=new(cacheDirectory,preparedIdentity);
            if(_budgetPolicy.IsClient110)
                _stringPoolCachePath=Path.Combine(cacheDirectory,archiveIdentity,"strw.v1.bin");
            _indexCachePath=Path.Combine(cacheDirectory,archiveIdentity,"index.v1.bin");
        }
        _settings = settings;
        _observer = observer;
        long indexBudget = _budgetPolicy.IsClient110 ? 128L * 1024 * 1024 : 64L * 1024 * 1024;
        _indices = new(indexBudget, 64, 4, static value => value.Entries.Sum(row => 48L + row.Value.Length * 2L));
        int commerceTextLimit = _budgetPolicy.MaxCommerceTextBytes;
        _commerceTexts = new(commerceTextLimit, 1, 1, static text => text.Length, commerceTextLimit);
        long textBudget = _budgetPolicy.IsClient110 ? Math.Max(settings.TextCharacters, Math.Max(32L * 1024 * 1024, _budgetPolicy.MaxScriptBytes)) : settings.TextCharacters;
        int textEntries = _budgetPolicy.IsClient110 ? Math.Max(settings.TextEntries, 32768) : settings.TextEntries;
        long maxTextItem = _budgetPolicy.IsClient110 ? Math.Max(settings.MaximumTextCharacters, _budgetPolicy.MaxScriptBytes) : settings.MaximumTextCharacters;
        _texts = new(textBudget, textEntries, settings.TextLoads, static text => text.Length, maxTextItem);
    }

    internal string? ArchiveIdentity => _archiveIdentity;
    internal string? PreparedIdentity => _preparedIdentity;
    internal string? StringPoolCachePath => _stringPoolCachePath;
    internal string? IndexCachePath => _indexCachePath;

    internal static string KeyHash(IEnumerable<uint> ids)
    {
        uint[] sorted = ids.Distinct().Order().ToArray();
        byte[] bytes = new byte[sorted.Length * 4];
        for (int i = 0; i < sorted.Length; i++)
            BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(i * 4, 4), sorted[i]);
        Span<byte> digest = stackalloc byte[32];
        SHA256.HashData(bytes, digest);
        return Convert.ToHexString(digest[..16]);
    }

    private readonly System.Collections.Concurrent.ConcurrentDictionary<string,string> _rawSha256Cache=new(StringComparer.OrdinalIgnoreCase);
    internal T Cached<T>(string category,string key,Func<T> factory,bool replaceCategory=false) where T:class
    {
        if(_preparedIdentity is null)return factory();
        using var read=Acquire();SourceCurrent(read.Archive);
        var cache=Volatile.Read(ref _preparationCache);
        T value=cache is null?factory():cache.Cached(category,key,factory,replaceCategory);
        SourceCurrent(read.Archive);return value;
    }
    public void FlushPreparationCache(bool pruneUnusedCategories = false)
    {
        var cache=Volatile.Read(ref _preparationCache);
        if(cache is null)return;
        using var read=Acquire();SourceCurrent(read.Archive);cache.Flush(pruneUnusedCategories);SourceCurrent(read.Archive);
    }
    // Only call after the last startup flush. The typed catalogs and the bounded
    // live LRUs remain valid. Late misses read the same source under a provider lease.
    internal (long TextBytes, long PreparedBytes) ReleaseStartupCaches()
    {
        // Cached() may already be in a factory. Detach, don't dispose the managed
        // dictionary beneath an active reader. No file handles survive a cache operation.
        var cache=Interlocked.Exchange(ref _preparationCache,null);
        long prepared=cache?.Info.Bytes??0;
        long text=_textDiskCache?.ReleaseSnapshot()??0;
        return (text,prepared);
    }
    public string PreparationCacheSkipped=>_preparationCache?.Skipped??"";
    public (int Entries,long Bytes,long Hits,long Misses) PreparationCacheInfo=>_preparationCache?.Info??default;
    public (int Entries,long Bytes) PreparationCachePruned=>_preparationCache?.Pruned??default;
    // Opening a stable provider has already hashed the exact file held by its
    // read-only archive handle. A caller-supplied digest alone is no witness.
    internal string? VerifiedSourceSha256
    {
        get
        {
            if(!_stableSource||string.IsNullOrWhiteSpace(_sourceSha256))return null;
            using var read=Acquire();SourceCurrent(read.Archive);return _sourceSha256;
        }
    }

    internal ResourceProviderCacheInfo CacheInfo
    {
        get
        {
            PvfArchive? archive;
            int readers;
            bool closing, closed;
            lock (_gate) { archive = _archive; readers = _readers; closing = _closing; closed = _disposed; }
            return new(_texts.Info, archive?.ChunkCacheInfo ?? default, readers, closing, closed);
        }
    }

    public (double Archive,double ParsedCache,double TextCache) StartupMilliseconds {get;private set;}
    private PvfArchive OpenArchive()
    {
        _observer?.Opening?.Invoke();
        var archive = new PvfArchive(_settings, _observer?.Chunk, _stableSource, _stringPoolCachePath, _indexCachePath);
        try
        {
            double archiveMs=0,parsedMs=0,textMs=0;
            static double Measure(Action work){var timer=System.Diagnostics.Stopwatch.StartNew();work();return timer.Elapsed.TotalMilliseconds;}
            // All three jobs have one provider owner and finish before publication.
            // Parallel.Invoke joins every job on success or failure; nothing outlives opening.
            try
            {
                Parallel.Invoke(new ParallelOptions {MaxDegreeOfParallelism=3},
                    ()=>archiveMs=Measure(()=>archive.Load(_path,_clientProfilePath)),
                    ()=>parsedMs=Measure(()=>_preparationCache?.WarmUp()),
                    ()=>textMs=Measure(()=>_textDiskCache?.WarmUp()));
            }
            catch(AggregateException error) when(error.InnerExceptions.Count==1)
            {System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error.InnerExceptions[0]).Throw();throw;}
            StartupMilliseconds=(archiveMs,parsedMs,textMs);
            if(_stableSource&&!string.IsNullOrWhiteSpace(_sourceSha256))
            {
                bool metadataMatches = _verifiedSourceMetadata is { } verified
                    && verified.Bytes == archive.SourceFileLength
                    && verified.LastWriteUtcTicks == archive.SourceLastWriteUtcTicks;
                if(!metadataMatches)
                {
                    // Bind cached facts to the bytes protected by the read-only handle,
                    // including a change between preflight hashing and archive opening.
                    using var input=File.OpenRead(_path);
                    if(!Convert.ToHexString(SHA256.HashData(input)).Equals(_sourceSha256,StringComparison.OrdinalIgnoreCase))
                        throw new IOException("PVF changed between integrity check and archive opening");
                }
            }
            lock (_gate) _archive = archive;
            return archive;
        }
        catch { archive.Dispose(); throw; }
    }

    // A lease covers metadata lookup, raw copying, decoding and a cached hit alike.
    // Dispose first closes admission, then waits for leases before releasing the handle.
    private ReadLease Acquire()
    {
        Lazy<PvfArchive> opening;
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_closing, this);
            _readers++;
            opening = _opening ??= new(OpenArchive, LazyThreadSafetyMode.ExecutionAndPublication);
        }
        try { return new(this, opening.Value); }
        catch
        {
            lock (_gate) { if (ReferenceEquals(_opening, opening)) _opening = null; }
            Release();
            throw;
        }
    }

    private void Release()
    {
        lock (_gate) { _readers--; Monitor.PulseAll(_gate); }
    }

    private sealed class ReadLease(PvfResourceProvider owner, PvfArchive archive) : IDisposable
    {
        public PvfArchive Archive { get; } = archive;
        public void Dispose() => owner.Release();
    }

    public ResourceBudgetPolicy BudgetPolicy => _budgetPolicy;

    private void Budget(int maximumBytes)
    {
        int limit = Math.Max(_budgetPolicy.MaxListBytes, _budgetPolicy.MaxScriptBytes);
        if (maximumBytes < 0 || maximumBytes > limit) throw new ArgumentOutOfRangeException(nameof(maximumBytes));
    }

    private int EffectiveScriptBudget(int maximumBytes)
    {
        Budget(maximumBytes);
        return _budgetPolicy.IsClient110 && maximumBytes == ResourceBudgetPolicy.Default100MaxScriptBytes
            ? _budgetPolicy.MaxScriptBytes
            : maximumBytes;
    }

    private int EffectiveListBudget(int maximumBytes)
    {
        Budget(maximumBytes);
        return _budgetPolicy.IsClient110 && maximumBytes == ResourceBudgetPolicy.Default100MaxListBytes
            ? _budgetPolicy.MaxListBytes
            : maximumBytes;
    }

    private int EffectiveTextCharacterBudget()
    {
        long limit = _settings.MaximumTextCharacters;
        if (_budgetPolicy.IsClient110)
            limit = Math.Max(limit, _budgetPolicy.MaxScriptBytes);
        return checked((int)Math.Min(int.MaxValue, limit));
    }

    private static void SourceCurrent(PvfArchive archive)
    {
        if (!archive.IsSourceCurrent()) throw new IOException("PVF changed while open; restart the resource provider");
    }

    private static int Entry(PvfArchive archive, string resourcePath, int maximumBytes)
    {
        SourceCurrent(archive);
        int index = archive.Find(resourcePath.Replace('\\', '/'));
        if (index < 0) throw new FileNotFoundException("PVF resource not found", resourcePath);
        var entry = archive.Items[index];
        if (entry.DataSize < 0 || entry.DataSize > maximumBytes) throw new InvalidDataException("PVF file exceeds read budget");
        return index;
    }

    private static byte[] Raw(PvfArchive archive, int index)
    {
        byte[] bytes = archive.ReadRaw(index);
        if (bytes.Length != archive.Items[index].DataSize) throw new InvalidDataException("PVF entry boundaries invalid");
        SourceCurrent(archive);
        return bytes;
    }

    private string Text(PvfArchive archive, int index, int maximumCharacters)
    {
        string result = _texts.Get(index, () =>
        {
            if (_textDiskCache?.TryRead(index, maximumCharacters, out var cached) == true)
                return cached;
            _observer?.Text?.Invoke(index);
            string text = archive.DecodeText(Raw(archive, index), archive.Items[index].DataType);
            SourceCurrent(archive);
            _textDiskCache?.TryWrite(index, text, maximumCharacters);
            return text;
        });
        SourceCurrent(archive);
        return result;
    }

    /// <summary>把 PVF 文本里的本地化引用（&lt;table::key&gt;）解析成显示名；非引用原样返回。</summary>
    public string LocalizedText(string value)
    {
        using var read = Acquire();
        return Serve100.Infrastructure.Resources.NativePvf100.NativePvf100.LocalizedStrings.Resolve(read.Archive,value);
    }
    public ResourceProbe Probe(string resourcePath)=>Cached("probe-v2",resourcePath,()=>ProbeCore(resourcePath));
    internal string ReadRawSha256Cached(string resourcePath)
        =>_rawSha256Cache.GetOrAdd(resourcePath,ReadRawSha256);
    internal string ReadRawSha256(string resourcePath)
    {
        using var read = Acquire();
        var archive = read.Archive;
        byte[] bytes = Raw(archive, Entry(archive, resourcePath, _budgetPolicy.MaxListBytes));
        return Convert.ToHexString(SHA256.HashData(bytes));
    }
    private ResourceProbe ProbeCore(string resourcePath)
    {
        using var read = Acquire();
        var archive = read.Archive;
        byte[] bytes = Raw(archive, Entry(archive, resourcePath, _budgetPolicy.MaxListBytes));
        return new(archive.Format, archive.FileCount, resourcePath, bytes.Length, Convert.ToHexString(SHA256.HashData(bytes)));
    }
    public byte[] Read(string resourcePath, int maximumBytes)
    {
        int limit = EffectiveScriptBudget(maximumBytes);
        using var read = Acquire();
        return Raw(read.Archive, Entry(read.Archive, resourcePath, limit));
    }
    public string ReadText(string resourcePath,int maximumBytes)
    {
        int limit = EffectiveScriptBudget(maximumBytes);
        using var read = Acquire();
        return Text(read.Archive, Entry(read.Archive, resourcePath, limit), limit);
    }
    internal ImmutableDictionary<string,int> ReadRequiredNativeConstants(string resourcePath,IEnumerable<string> names)
    {
        using var read=Acquire();var archive=read.Archive;
        int index=Entry(archive,resourcePath,_budgetPolicy.MaxScriptBytes);
        if(archive.Items[index].DataType!=1)throw new InvalidDataException("Native constants require script tokens");
        var result=DecodeRequiredNativeConstants(Raw(archive,index),archive.ResolveString,names);
        SourceCurrent(archive);return result;
    }
    internal static ImmutableDictionary<string,int> DecodeRequiredNativeConstants(byte[] raw,Func<int,string> resolve,IEnumerable<string> names)
    {
        if(raw.Length%5!=0)throw new InvalidDataException("Truncated native create-variable tokens");
        var required=names.ToHashSet(StringComparer.Ordinal);
        var result=ImmutableDictionary.CreateBuilder<string,int>(StringComparer.Ordinal);
        for(int at=0;at<raw.Length;at+=5)
        {
            if(raw[at]!=6)continue;
            string name=resolve(BinaryPrimitives.ReadInt32LittleEndian(raw.AsSpan(at+1)));
            if(!required.Contains(name))continue;
            if(at+10>raw.Length||raw[at+5]!=10
                ||!int.TryParse(resolve(BinaryPrimitives.ReadInt32LittleEndian(raw.AsSpan(at+6))),NumberStyles.AllowLeadingSign,
                    CultureInfo.InvariantCulture,out int value)||!result.TryAdd(name,value))
                throw new InvalidDataException("Required native create-variable is missing, repeated or not an integer");
        }
        if(result.Count!=required.Count)throw new InvalidDataException("Required native create-variable set is incomplete");
        return result.ToImmutable();
    }
    internal byte ReadSkillCommandRegistrationOrder(string resourcePath,int maximumBytes)
    {
        int limit=EffectiveScriptBudget(maximumBytes);
        using var read=Acquire();var archive=read.Archive;
        int index=Entry(archive,resourcePath,limit);
        byte[] raw=Raw(archive,index);
        if(archive.Items[index].DataType==1 && raw.Length%5==0)
            return DecodeSkillCommandRegistrationOrder(raw,archive.ResolveString);
        return ClassifySkillCommandText(Text(archive,index,limit));
    }
    internal static byte DecodeSkillCommandRegistrationOrder(byte[] raw,Func<int,string> resolve)
    {
        if(raw.Length%5!=0)return 2;
        bool inCommand=false,hasKey=false,hasHold=false;
        for(int at=0;at<raw.Length;at+=5)
        {
            byte token=raw[at];
            int value=BinaryPrimitives.ReadInt32LittleEndian(raw.AsSpan(at+1));
            if(token==3)
            {
                string tag=resolve(value);
                if(string.Equals(tag,"[command]",StringComparison.OrdinalIgnoreCase))inCommand=true;
                else if(inCommand)break;
                continue;
            }
            if(!inCommand)continue;
            if(token==5)hasKey=true;
            else if(token==7)
            {
                string op=resolve(value);
                if(op.IndexOfAny([',','!','~'])>=0)return 2;
                if(op.IndexOf('&')>=0)hasHold=true;
            }
        }
        return !hasKey ? (byte)2 : hasHold ? (byte)1 : (byte)0;
    }
    internal static byte ClassifySkillCommandText(string text)
    {
        var blocks=LocalGameplayResourceText.Blocks(text,"command");
        if(blocks.Length==0)return 2;
        string body=blocks[0].Trim();
        if(body.Length==0||body.Contains("{5=``}",StringComparison.Ordinal))return 2;
        if(body.IndexOfAny([',','!','~'])>=0)return 2;
        if(body.IndexOf('&')>=0)return 1;
        return 0;
    }
    internal string ReadDungeonMapText(string resourcePath,int maximumBytes)
    {
        int limit = EffectiveScriptBudget(maximumBytes);
        // The caller resolves this path through the map index; newer maps also live under n_map/.
        using var read=Acquire();var archive=read.Archive;
        int index=Entry(archive,resourcePath,limit);
        string text=archive.DecodeDungeonMapTextBounded(Raw(archive,index),archive.Items[index].DataType,EffectiveTextCharacterBudget());
        SourceCurrent(archive);return text;
    }
    internal string ReadNpcVisibilityText(string resourcePath)
    {
        using var read=Acquire();var archive=read.Archive;
        int index=Entry(archive,resourcePath,_budgetPolicy.MaxScriptBytes);
        string text=archive.DecodeNpcVisibilityTextBounded(Raw(archive,index),archive.Items[index].DataType,
            EffectiveTextCharacterBudget());
        SourceCurrent(archive);return text;
    }
    internal ImmutableArray<long> ReadExperienceThresholds(int maximumBytes)
    {
        int limit = EffectiveScriptBudget(maximumBytes);
        using var read=Acquire();var archive=read.Archive;
        int index=Entry(archive,"character/exptable.tbl",limit);
        byte[] raw=Raw(archive,index);
        var rows=archive.Items[index].DataType==1
            ? PvfArchive.DecodeExperienceThresholds(raw)
            : LocalProgressionCatalog.ParseThresholds(archive.DecodeText(raw,archive.Items[index].DataType));
        SourceCurrent(archive);
        return rows;
    }
    // The matching100 commerce directory and equipment index exceed the ordinary
    // caller budget. Only startup catalog owners use these exact, bounded paths.
    // Public Read/ReadText/ReadIndex retain their1MiB admission contract under Default100.
    internal string ReadCommerceText(string resourcePath)
    {
        string path=resourcePath.Replace('\\','/');
        if(!path.Equals("etc/(r)cerashop.etc",StringComparison.OrdinalIgnoreCase))return ReadText(path,_budgetPolicy.MaxScriptBytes);
        using var read=Acquire();var archive=read.Archive;
        int limit=_budgetPolicy.MaxCommerceTextBytes;
        int index=Entry(archive,path,limit);
        string text=_commerceTexts.Get(index,()=>
        {
            _observer?.Text?.Invoke(index);
            string result=archive.DecodeTextBounded(Raw(archive,index),archive.Items[index].DataType,limit);
            SourceCurrent(archive);return result;
        });
        SourceCurrent(archive);
        return text;
    }
    internal string ReadAuctionItemInfo()
    {
        using var read=Acquire();var archive=read.Archive;
        int limit=_budgetPolicy.MaxCommerceTextBytes;
        int index=Entry(archive,"etc/iteminfo.dat",limit);
        var text=archive.DecodeTextBounded(Raw(archive,index),archive.Items[index].DataType,limit);
        SourceCurrent(archive);return text;
    }
    public ResourceIndex ReadCommerceIndex(string category)
        =>ReadIndexCore(category,_budgetPolicy.GetCommerceIndexBudget(category));
    internal uint[] ScanScriptSectionTagTemplateIds(string category, IReadOnlySet<string> lowerTargetTags)
    {
        ResourceIndex index;
        try { index = ReadCommerceIndex(category); }
        catch (FileNotFoundException) { return []; }
        using var read = Acquire();
        var archive = read.Archive;
        SourceCurrent(archive);
        var targets = new List<(uint TemplateId, int ItemIndex)>(index.Entries.Count);
        foreach (var pair in index.Entries)
        {
            if (pair.Key is <= 0 or >= uint.MaxValue || string.IsNullOrWhiteSpace(pair.Value))
                continue;
            int itemIndex = archive.Find(pair.Value.Replace('\\', '/'));
            if (itemIndex >= 0)
                targets.Add(((uint)pair.Key, itemIndex));
        }
        uint[] matched = archive.ScanScriptSectionTagMatches(targets, lowerTargetTags);
        SourceCurrent(archive);
        return matched;
    }
    internal IReadOnlyList<LocalItemRequirementToken> ReadWeaponRequirementTokens(string path)
    {
        using var read=Acquire();var archive=read.Archive;
        int index=Entry(archive,path,_budgetPolicy.MaxScriptBytes);
        if(archive.Items[index].DataType!=1)throw new InvalidDataException("Weapon qualification requires native script tokens");
        byte[] raw=Raw(archive,index);
        var tokens=DecodeWeaponRequirementTokens(raw,archive.ResolveString);
        SourceCurrent(archive);return tokens;
    }
    internal static IReadOnlyList<LocalItemRequirementToken> DecodeWeaponRequirementTokens(byte[] raw,Func<int,string> resolve)
    {
        if(raw.Length%5!=0)throw new InvalidDataException("Truncated weapon qualification tokens");
        var tokens=new LocalItemRequirementToken[raw.Length/5];
        for(int at=0;at<raw.Length;at+=5)
        {
            byte type=raw[at];int value=BinaryPrimitives.ReadInt32LittleEndian(raw.AsSpan(at+1));
            tokens[at/5]=new(type,value,type is 3 or 6?resolve(value):null);
        }
        return tokens;
    }
    private const string FateAbilityPath="live/event/chn/2021/0914_decisionsuntodestiny2/etc/decisionsuntodestinyability.co";
    internal string ReadFateAbilityText()
    {
        using var read=Acquire();var archive=read.Archive;
        int fileLimit=Math.Max(2*1024*1024,_budgetPolicy.MaxScriptBytes);
        int textLimit=Math.Max(4*1024*1024,_budgetPolicy.MaxScriptBytes);
        int index=Entry(archive,FateAbilityPath,fileLimit);
        string text=_fateAbilityText.Get(index,()=>
        {
            _observer?.Text?.Invoke(index);
            string result=archive.DecodeTextBounded(Raw(archive,index),archive.Items[index].DataType,textLimit);
            SourceCurrent(archive);return result;
        });
        SourceCurrent(archive);return text;
    }
    internal ResourceProbe ProbeFateAbility()
    {
        using var read=Acquire();var archive=read.Archive;
        int fileLimit=Math.Max(2*1024*1024,_budgetPolicy.MaxScriptBytes);
        byte[] bytes=Raw(archive,Entry(archive,FateAbilityPath,fileLimit));
        return new(archive.Format,archive.FileCount,FateAbilityPath,bytes.Length,Convert.ToHexString(SHA256.HashData(bytes)));
    }
    internal ResourceIndex ReadFatePortalIndex()
    {
        const string path="list/passiveobject.lst";
        int[] objectIds=[490020148,109055638,72231];
        using var read=Acquire();var archive=read.Archive;
        int index=Entry(archive,path,_budgetPolicy.MaxListBytes);
        if(archive.Items[index].DataType!=1)throw new InvalidDataException("Activity portal index must use native path tokens");
        byte[] raw=Raw(archive,index);
        if(raw.Length%5!=0)throw new InvalidDataException("Truncated activity portal index");
        var selected=ImmutableDictionary.CreateBuilder<long,string>();
        for(int at=0;at+10<=raw.Length;at+=5)
        {
            if(raw[at]!=0 || raw[at+5] is not (6 or 8))continue;
            int id=BinaryPrimitives.ReadInt32LittleEndian(raw.AsSpan(at+1));
            if(objectIds.Contains(id))
            {
                string entry=archive.ResolveString(BinaryPrimitives.ReadInt32LittleEndian(raw.AsSpan(at+6)));
                if(entry.Length==0 || !selected.TryAdd(id,IndexPath("passiveobject",true,entry)))throw new InvalidDataException("Activity portal index is empty or ambiguous");
            }
            at+=5;
        }
        if(selected.Count!=objectIds.Length)throw new InvalidDataException("Activity passive object is absent from native index");
        SourceCurrent(archive);return new(path,selected.ToImmutable());
    }
    internal ResourceIndex ReadIndependentDropIndex()
    {
        const string path="etc/independentdrop.lst";
        int limit=_budgetPolicy.MaxListBytes;
        using var read=Acquire();var archive=read.Archive;
        int index=Entry(archive,path,limit);
        IReadOnlyDictionary<long,string> entries;
        if(archive.Items[index].DataType==1)entries=DecodeIndependentDropIndex(Raw(archive,index),archive.ResolveString);
        else
        {
            string text=Text(archive,index,limit);var rows=new Dictionary<long,string>();int consumed=0;
            foreach(Match row in Regex.Matches(text,@"\G\s*(\d+)\s+`([^`]+)`",RegexOptions.CultureInvariant,TimeSpan.FromSeconds(1)))
            {
                if(!int.TryParse(row.Groups[1].Value,NumberStyles.None,CultureInfo.InvariantCulture,out int id)
                    ||rows.Count>=4096||!rows.TryAdd(id,IndependentDropPath(row.Groups[2].Value)))
                    throw new InvalidDataException("Independent-drop external index identity is invalid");
                consumed=row.Index+row.Length;
            }
            if(!string.IsNullOrWhiteSpace(text[consumed..]))throw new InvalidDataException("Independent-drop external index has trailing data");
            entries=rows.ToFrozenDictionary();
        }
        SourceCurrent(archive);return new(path,entries); // Empty is valid for this version.
    }
    internal static IReadOnlyDictionary<long,string> DecodeIndependentDropIndex(byte[] raw,Func<int,string> resolve)
    {
        if(raw.Length%10!=0||raw.Length/10>4096)throw new InvalidDataException("Independent-drop external index is truncated or exceeds capacity");
        var rows=new Dictionary<long,string>();
        for(int at=0;at<raw.Length;at+=10)
        {
            int id=BinaryPrimitives.ReadInt32LittleEndian(raw.AsSpan(at+1));
            if(raw[at]!=0||raw[at+5] is not (6 or 8)||id<0)
                throw new InvalidDataException("Independent-drop external index token is invalid");
            string path=IndependentDropPath(resolve(BinaryPrimitives.ReadInt32LittleEndian(raw.AsSpan(at+6))));
            if(!rows.TryAdd(id,path))throw new InvalidDataException("Independent-drop external index repeats an identity");
        }
        return rows.ToFrozenDictionary();
    }
    private static string IndependentDropPath(string value)
    {
        string path=value.Replace('\\','/');
        if(!path.StartsWith("etc/",StringComparison.OrdinalIgnoreCase))path="etc/"+path;
        if(!path.StartsWith("etc/independentdrop/",StringComparison.OrdinalIgnoreCase)
            ||path.Split('/').Any(part=>part.Length==0||part is "." or ".."||part.Contains(':')))
            throw new InvalidDataException("Independent-drop external path is outside its resource directory");
        return path;
    }
    public ResourceIndex ReadIndex(string category,int maximumBytes)
    {
        int limit = EffectiveListBudget(maximumBytes);
        return ReadIndexCore(category,limit);
    }
    private ResourceIndex ReadIndexCore(string category,int maximumBytes)
    {
        if(string.IsNullOrEmpty(category) || category.Any(c=>!char.IsAsciiLetterOrDigit(c) && c is not ('_' or '-')))
            throw new ArgumentException("PVF index category must be a single resource name",nameof(category));
        using var read = Acquire();
        var archive = read.Archive;
        {
            bool fullPaths=archive.Find($"list/{category}.lst")>=0;
            string sourcePath=fullPaths?$"list/{category}.lst":$"{category}/{category}.lst";
            int index = Entry(archive, sourcePath, maximumBytes);
            var result=_indices.Get((index,category),()=>ReadIndexEntries(archive,index,category,sourcePath,fullPaths,maximumBytes));
            SourceCurrent(archive);return result;
        }
    }
    private ResourceIndex ReadIndexEntries(PvfArchive archive,int index,string category,string sourcePath,bool fullPaths,int maximumBytes)
    {
            int dataType=archive.Items[index].DataType;
            // Native startup indexes are lookup snapshots, not persistent mutable trees.
            // Build once and freeze; large PVF indexes have triggered a runtime failure
            // in ImmutableDictionary.Builder on the target Windows environment.
            var entries=new Dictionary<long,string>();
            if(dataType==1)
            {
                byte[] raw = Raw(archive, index);
                // fae508c ResourceCatalog.ParseNativeList: these are raw path
                // references, never localized strings produced by DecodeText.
                if(raw.Length%5!=0)throw new InvalidDataException("Truncated native PVF list token");
                for(int at=0;at+10<=raw.Length;at+=5)
                {
                    if(raw[at]!=0 || raw[at+5] is not (6 or 8))continue;
                    long id=BinaryPrimitives.ReadInt32LittleEndian(raw.AsSpan(at+1));
                    if(id<0 && category.Equals("monster",StringComparison.OrdinalIgnoreCase))id=unchecked((uint)id);
                    string entry=archive.ResolveString(BinaryPrimitives.ReadInt32LittleEndian(raw.AsSpan(at+6)));
                    if(entry.Length==0)throw new InvalidDataException("Native PVF list contains an empty path");
                    entries.TryAdd(id,IndexPath(archive,category,fullPaths,entry));
                    at+=5;
                }
            }
            else
            {
                foreach(Match row in Regex.Matches(Text(archive,index,maximumBytes),"(-?\\d+)\\s+`([^`]+)`"))
                {
                    long id=long.Parse(row.Groups[1].Value,CultureInfo.InvariantCulture);
                    if(id<0 && category.Equals("monster",StringComparison.OrdinalIgnoreCase))id=unchecked((uint)id);
                    entries.TryAdd(id,IndexPath(archive,category,fullPaths,row.Groups[2].Value));
                }
            }
            if(entries.Count==0)throw new InvalidDataException("PVF list has no index entries: "+sourcePath);
            SourceCurrent(archive);
            return new(sourcePath,entries.ToFrozenDictionary());
    }
    private static string IndexPath(PvfArchive archive,string category,bool fullPaths,string path)
    {
        string entry=path.Replace('\\','/');
        if(entry.StartsWith(category+"/",StringComparison.OrdinalIgnoreCase))return entry;
        if(!fullPaths)return category+"/"+entry;
        string prefixed=category+"/"+entry;
        return archive.Find(entry)<0 && archive.Find(prefixed)>=0?prefixed:entry;
    }
    private static string IndexPath(string category,bool fullPaths,string path)
    {
        string entry=path.Replace('\\','/');
        return fullPaths || entry.StartsWith(category+"/",StringComparison.OrdinalIgnoreCase)?entry:category+"/"+entry;
    }
    public void Dispose()
    {
        lock (_gate)
        {
            if (_closing)
            {
                while (!_disposed) Monitor.Wait(_gate);
                return;
            }
            _closing = true;
        }
        try
        {
            _indices.Dispose();
            _texts.Dispose();
            _commerceTexts.Dispose();
            _fateAbilityText.Dispose();
            _textDiskCache?.Dispose();
            PvfArchive? archive;
            lock (_gate) archive = _archive;
            archive?.DrainChunkReads();
            lock (_gate) { while (_readers != 0) Monitor.Wait(_gate); archive = _archive; }
            _preparationCache?.Dispose();
            archive?.Dispose();
        }
        finally { lock (_gate) { _disposed = true; Monitor.PulseAll(_gate); } }
    }
}
