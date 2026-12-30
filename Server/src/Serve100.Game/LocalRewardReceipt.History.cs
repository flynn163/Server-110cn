using System.Buffers;
using System.IO.Compression;
using System.Runtime.InteropServices;

namespace Serve100.Game;

public sealed partial record LocalRewardReceipt
{
    // The wire and storage contract is still two strings. Only validated historical
    // combat payloads use private, lossless, immutable blocks. A record copy can
    // replace either field without invalidating the other one.
    private object InputStorage { get; init; } = Input;
    private object ResultStorage { get; init; } = Result;
    [System.Text.Json.Serialization.JsonPropertyOrder(-2)]
    public string Input { get => Text(InputStorage); init => InputStorage = value; }
    [System.Text.Json.Serialization.JsonPropertyOrder(-1)]
    public string Result { get => Text(ResultStorage); init => ResultStorage = value; }
    internal bool HasPayload => InputStorage is not null && ResultStorage is not null;
    private static string Text(object value) => value is Slice part ? part.Read() : (string)value;

    public bool Equals(LocalRewardReceipt? other) => ReferenceEquals(this,other) ||
        other is not null && Key == other.Key && Revision == other.Revision &&
        Grants == other.Grants && PlannedGrants == other.PlannedGrants &&
        NoAssetGrants == other.NoAssetGrants && SpecialGrants == other.SpecialGrants &&
        Input == other.Input && Result == other.Result;
    public override int GetHashCode() => HashCode.Combine(Key,Revision,Grants,PlannedGrants,
        NoAssetGrants,SpecialGrants,Input,Result);

    private sealed record Slice(byte[] Data,int Bytes,int Offset,int Length)
    {
        public string Read()
        {
            var buffer = ArrayPool<byte>.Shared.Rent(Bytes);
            try
            {
                if (!BrotliDecoder.TryDecompress(Data,buffer.AsSpan(0,Bytes),out int written) || written!=Bytes)
                    throw new InvalidDataException("Incomplete historical receipt payload");
                return new string(MemoryMarshal.Cast<byte,char>(buffer.AsSpan(Offset,Length)));
            }
            finally { ArrayPool<byte>.Shared.Return(buffer,clearArray:true); }
        }
    }

    // Used by the storage reader before publishing its immutable dictionary.
    // Charge for both slices, the block and uncompressed fields not handled here.
    public sealed class HistoryBatch
    {
        private const int Limit = 64 * 1024;
        private readonly byte[] source = new byte[Limit];
        private readonly byte[] output = new byte[Limit];
        private readonly List<LocalRewardReceipt> pending = new(64);
        private int length;
        public long ChargedBytes { get; private set; }

        public void Add(LocalRewardReceipt row, Action<LocalRewardReceipt> publish, int sourceBytes=0)
        {
            // Account for dictionary nodes, row, key and grants. Special grants
            // have nested detail. Charge their full source record conservatively.
            ChargedBytes+=320L+2L*row.Key.Length+96L*row.Grants.Length;
            if (!row.SpecialGrants.IsDefaultOrEmpty) ChargedBytes+=sourceBytes>0 ? sourceBytes*4L+512 : int.MaxValue;
            long size=2L*(row.Input.Length+(long)row.Result.Length);
            if (size is < 512 or > Limit || !(row.Key.StartsWith("dungeon-death:",StringComparison.Ordinal)
                || row.Key.StartsWith("dungeon-passive-death:",StringComparison.Ordinal)
                || row.Key.StartsWith("dungeon-pickup:",StringComparison.Ordinal)))
            {
                ChargedBytes+=size+64;
                publish(row);
                return;
            }
            string input=row.Input,result=row.Result;
            if (length+size>Limit || pending.Count==64) Flush(publish);
            MemoryMarshal.AsBytes(input.AsSpan()).CopyTo(source.AsSpan(length));
            length+=2*input.Length;
            MemoryMarshal.AsBytes(result.AsSpan()).CopyTo(source.AsSpan(length));
            length+=2*result.Length;
            pending.Add(row);
        }

        public void Flush(Action<LocalRewardReceipt> publish)
        {
            if (pending.Count==0) return;
            if (BrotliEncoder.TryCompress(source.AsSpan(0,length),output,out int written,quality:1,window:16)
                && written+128*pending.Count+64<length)
            {
                byte[] data=output.AsSpan(0,written).ToArray();
                int pos=0;
                foreach (var row in pending)
                {
                    int first=2*row.Input.Length,second=2*row.Result.Length;
                    publish(row with { InputStorage=new Slice(data,length,pos,first),
                        ResultStorage=new Slice(data,length,pos+first,second) });
                    pos+=first+second;
                }
                ChargedBytes+=written+96*pending.Count+64;
            }
            else
            {
                ChargedBytes+=length+64*pending.Count;
                foreach (var row in pending) publish(row);
            }
            pending.Clear();
            length=0;
        }
    }
}
