namespace PressPlay.Rendering;

/// <summary>Keeps recently used pictures within a memory budget. The least recently used go first.</summary>
public sealed class FrameCache<TKey>(long maxBytes) : IDisposable where TKey : notnull
{
    private readonly record struct Entry(TKey Key, PixelBuffer Buffer);

    private readonly object _gate = new();
    private readonly Dictionary<TKey, LinkedListNode<Entry>> _entries = new();
    private readonly LinkedList<Entry> _order = new();
    private long _bytes;

    public int Count
    {
        get { lock (_gate) return _entries.Count; }
    }

    /// <summary>A new reference to the picture, or null. The caller disposes it.</summary>
    public PixelBuffer? Get(TKey key)
    {
        lock (_gate)
        {
            if (!_entries.TryGetValue(key, out var node))
                return null;
            _order.Remove(node);
            _order.AddFirst(node);
            return node.Value.Buffer.AddReference();
        }
    }

    public bool Contains(TKey key)
    {
        lock (_gate)
            return _entries.ContainsKey(key);
    }

    /// <summary>Stores its own reference; the caller keeps theirs.</summary>
    public void Add(TKey key, PixelBuffer buffer)
    {
        if (buffer.ByteCount > maxBytes)
            return;
        lock (_gate)
        {
            if (_entries.ContainsKey(key))
                return;
            _entries[key] = _order.AddFirst(new Entry(key, buffer.AddReference()));
            _bytes += buffer.ByteCount;
            while (_bytes > maxBytes && _order.Last is { } oldest)
                Remove(oldest);
        }
    }

    public void RemoveWhere(Func<TKey, bool> condition)
    {
        lock (_gate)
            for (var node = _order.First; node is not null;)
            {
                var next = node.Next;
                if (condition(node.Value.Key))
                    Remove(node);
                node = next;
            }
    }

    private void Remove(LinkedListNode<Entry> node)
    {
        _order.Remove(node);
        _entries.Remove(node.Value.Key);
        _bytes -= node.Value.Buffer.ByteCount;
        node.Value.Buffer.Dispose();
    }

    public void Clear() => RemoveWhere(_ => true);

    public void Dispose() => Clear();
}
