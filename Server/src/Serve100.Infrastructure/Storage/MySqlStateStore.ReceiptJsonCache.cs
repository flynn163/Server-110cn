namespace Serve100.Infrastructure.Storage;

internal sealed partial class MySqlStateStore
{
    // A memo is usable only after its DB-maintained generation has been checked
    // in the caller's current transaction; it never caches that decision.
    internal sealed class ReceiptJsonMemoCache
    {
        private readonly int _byteLimit,_entryLimit;
        private readonly object _gate=new();
        private readonly Dictionary<long,LinkedListNode<ReceiptJson>> _entries=[];
        private readonly LinkedList<ReceiptJson> _lru=new();
        private readonly Dictionary<long,long> _lastUsed=[];
        private readonly TimeProvider _clock;
        // A destination channel can briefly overlap the old owner's lifetime.
        // These slots never keep a history alive. A collision or GC is a cold miss.
        private readonly WeakReference<ReceiptJson>?[] _oversized;
        private int _retainedBytes;
        internal ReceiptJsonMemoCache(int byteLimit,int entryLimit,TimeProvider? clock=null)
        {
            _clock=clock??TimeProvider.System;
            if(byteLimit<=0)throw new ArgumentOutOfRangeException(nameof(byteLimit));
            if(entryLimit<=0)throw new ArgumentOutOfRangeException(nameof(entryLimit));
            _byteLimit=byteLimit;_entryLimit=entryLimit;
            _oversized=new WeakReference<ReceiptJson>?[entryLimit];
        }
        internal int Count {get{lock(_gate)return _entries.Count;}}
        internal int RetainedBytes {get{lock(_gate)return _retainedBytes;}}
        internal ReceiptJson? Get(long characterId)
        {
            if(characterId<=0)return null;
            lock(_gate)
            {
                if(_entries.TryGetValue(characterId,out var node))
                {
                    _lastUsed[characterId]=_clock.GetTimestamp();
                    _lru.Remove(node);_lru.AddLast(node);return node.Value;
                }
                var slot=_oversized[characterId%_oversized.Length];
                return slot is not null && slot.TryGetTarget(out var candidate) && candidate.CharacterId==characterId
                    ?candidate:null;
            }
        }
        internal void Put(ReceiptJson memo)
        {
            ArgumentNullException.ThrowIfNull(memo);
            if(memo.CharacterId<=0)throw new ArgumentOutOfRangeException(nameof(memo));
            lock(_gate)
            {
                if(_entries.TryGetValue(memo.CharacterId,out var prior))Remove(prior);
                if(memo.RetainedBytes==0)
                {
                    ref var slot=ref _oversized[memo.CharacterId%_oversized.Length];
                    if(slot is null)slot=new(memo);
                    else slot.SetTarget(memo);
                    return;
                }
                if(memo.RetainedBytes<=0||memo.RetainedBytes>_byteLimit)return;
                while(_lru.First is {} oldest &&
                    (_entries.Count>=_entryLimit||_retainedBytes>_byteLimit-memo.RetainedBytes))Remove(oldest);
                _lastUsed[memo.CharacterId]=_clock.GetTimestamp();
                var node=_lru.AddLast(memo);_entries.Add(memo.CharacterId,node);_retainedBytes+=memo.RetainedBytes;
            }
        }
        internal void Remove(long characterId)
        {
            if(characterId<=0)return;
            lock(_gate)
            {
                if(_entries.TryGetValue(characterId,out var prior))Remove(prior);
                ref var slot=ref _oversized[characterId%_oversized.Length];
                if(slot is not null&&slot.TryGetTarget(out var candidate)&&candidate.CharacterId==characterId)
                    slot=null;
            }
        }
        internal int Trim(TimeSpan idle,int targetBytes)
        {
            ArgumentOutOfRangeException.ThrowIfNegative(targetBytes);
            lock(_gate)
            {
                int before=_retainedBytes;
                long now=_clock.GetTimestamp();
                while(_lru.First is {} oldest && (_retainedBytes>targetBytes ||
                    _clock.GetElapsedTime(_lastUsed[oldest.Value.CharacterId],now)>=idle))
                    Remove(oldest);
                return before-_retainedBytes;
            }
        }

        private void Remove(LinkedListNode<ReceiptJson> node)
        {
            _lastUsed.Remove(node.Value.CharacterId);
            _entries.Remove(node.Value.CharacterId);_lru.Remove(node);_retainedBytes-=node.Value.RetainedBytes;
        }
    }
}
