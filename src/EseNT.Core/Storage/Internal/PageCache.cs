using EseNT.Core.Pages;

namespace EseNT.Core.Storage.Internal;

/// <summary>
/// Bounded LRU cache of checksum-verified pages (immutable after insertion). Thread safe (one lock; held only for the
/// dictionary/list update, never while reading the file).
/// </summary>
internal sealed class PageCache
{
    private readonly object _lock = new();
    private readonly Dictionary<uint, LinkedListNode<Page>> _map = new();
    private readonly LinkedList<Page> _lru = new();
    private readonly int _capacity;

    public PageCache(long budgetBytes, int pageSize)
    {
        long n = budgetBytes <= 0 ? 0 : budgetBytes / pageSize;
        _capacity = (int)Math.Min(n, 1 << 24);
    }

    public bool TryGet(uint pgno, out Page page)
    {
        if (_capacity == 0)
        {
            page = null!;
            return false;
        }

        lock (_lock)
        {
            if (_map.TryGetValue(pgno, out var node))
            {
                _lru.Remove(node);
                _lru.AddFirst(node);
                page = node.Value;
                return true;
            }
        }

        page = null!;
        return false;
    }

    public void Add(Page page)
    {
        if (_capacity == 0)
        {
            return;
        }

        lock (_lock)
        {
            if (_map.ContainsKey(page.Pgno))
            {
                return;
            }

            _map[page.Pgno] = _lru.AddFirst(page);
            while (_map.Count > _capacity)
            {
                var last = _lru.Last!;
                _lru.RemoveLast();
                _map.Remove(last.Value.Pgno);
            }
        }
    }
}