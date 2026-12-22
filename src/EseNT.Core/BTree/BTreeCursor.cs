using System.Buffers.Binary;
using EseNT.Core.Diagnostics.Internal;
using EseNT.Core.Enums;
using EseNT.Core.Exceptions;
using EseNT.Core.Pages;

namespace EseNT.Core.BTree;

/// <summary>
/// Forward cursor over a B+tree: leftmost-leaf scan via the pgnoNext sibling chain, and seek by key.
/// Spec: btree.md 4.3 (descent: child = first internal node whose key is greater than the search key; the last node
/// is +infinity), 4.4 (leaf order and sibling chain), 4.5 (skip fNDDeleted), 4.2 (prefix), 4.6 (consistency checks).
/// A cursor is not thread safe (use one cursor per thread; many cursors over one <see cref="EseDatabase"/> are fine).
/// Every failure on malformed data is an <see cref="EseException"/>.
/// Reading a node allocates nothing: <see cref="Current"/> and <see cref="Data"/> point into the page, and <see cref="Key"/>
/// into a buffer the cursor reuses. All three are valid until the cursor moves.
/// </summary>
public sealed class BTreeCursor
{
    private readonly EseDatabase _db;
    private readonly uint _rootPgno;
    private readonly uint? _expectedObjid;
    private readonly bool? _expectLongValue;
    private readonly bool _uniqueKeys;
    private Page? _page;
    private int _nextItag;
    private int _itag;
    private int _dataOffset;
    private int _dataLength;
    private bool _hasCurrent;

    // The key (and, in a tree with duplicate keys, the data) of the last live node: the current node while positioned.
    private byte[] _key = [];
    private int _keyLength;
    private byte[] _lastData = [];
    private int _lastDataLength;
    private bool _hasLast;
    private long _hops;

    /// <summary>Creates a cursor over the tree whose root is <paramref name="rootPgno"/>.</summary>
    /// <param name="db">Database to read pages from.</param>
    /// <param name="rootPgno">Root page of the tree.</param>
    /// <param name="expectedObjid">When set, every page must carry this objidFDP (page.md 2.1 offset 0x18).</param>
    /// <param name="expectLongValue">When set, every page must (true) or must not (false) have fPageLongValue (0x80).</param>
    /// <param name="uniqueKeys">
    /// True (default) when live keys must strictly increase. False for a secondary index tree, whose leaf order is
    /// (key, data): equal keys are allowed when the data (the bookmark) increases (keys.md 2.7).
    /// </param>
    public BTreeCursor(EseDatabase db, uint rootPgno, uint? expectedObjid = null, bool? expectLongValue = null, bool uniqueKeys = true)
    {
        _uniqueKeys = uniqueKeys;
        _db = db;
        _rootPgno = rootPgno;
        _expectedObjid = expectedObjid;
        _expectLongValue = expectLongValue;
    }

    /// <summary>The node the cursor is positioned on. Valid only after a successful move or seek, and until the next one.</summary>
    public Node Current => _hasCurrent
        ? _page!.ReadNode(_itag, _page.CommonPrefix())
        : throw new InvalidOperationException("cursor is not positioned on a node");

    /// <summary>The whole key of the current node. Valid until the cursor moves.</summary>
    public ReadOnlySpan<byte> Key => _hasCurrent
        ? _key.AsSpan(0, _keyLength)
        : throw new InvalidOperationException("cursor is not positioned on a node");

    /// <summary>The data of the current node. Valid until the cursor moves.</summary>
    public ReadOnlySpan<byte> Data => _hasCurrent
        ? _page!.Data.Slice(_dataOffset, _dataLength)
        : throw new InvalidOperationException("cursor is not positioned on a node");

    /// <summary>True when the cursor is on a node (after a seek: false when no node at or after the key exists).</summary>
    public bool HasCurrent => _hasCurrent;

    /// <summary>Positions the cursor on the first live node of the tree. Returns false for an empty tree.</summary>
    public bool MoveFirst()
    {
        try
        {
            _hasLast = false;
            _hops = 0;
            Page leaf = Descend(default, leftmost: true);
            if (leaf.Header.PgnoPrev != 0)
            {
                throw new EseCorruptException($"leftmost leaf page {leaf.Pgno} has pgnoPrev {leaf.Header.PgnoPrev} (expected 0)");
            }

            SetPosition(leaf, leaf.Header.CtagReserved);
            return MoveNextCore();
        }
        catch (Exception ex) when (EseGuard.IsBackstop(ex))
        {
            throw EseGuard.Convert(_db.Diagnostics, ex);
        }
    }

    /// <summary>
    /// Positions the cursor on the first live node whose key is greater than or equal to <paramref name="key"/> and
    /// returns true if that node's key is exactly <paramref name="key"/>. Uses unique-tree key comparison.
    /// </summary>
    /// <param name="key">The key to find. It must not be this cursor's own <see cref="Key"/>.</param>
    public bool Seek(ReadOnlySpan<byte> key)
    {
        try
        {
            _hasLast = false;
            _hops = 0;
            Page leaf = Descend(key, leftmost: false);

            // When every node on this leaf is smaller, the position is after the last one and MoveNext continues on the next leaf.
            SetPosition(leaf, FirstNodeFrom(leaf, key, orEqual: true, leaf.Header.CtagReserved, leaf.Header.ItagMicFree));
            return MoveNext() && Key.SequenceEqual(key);
        }
        catch (Exception ex) when (EseGuard.IsBackstop(ex))
        {
            throw EseGuard.Convert(_db.Diagnostics, ex);
        }
    }

    /// <summary>Advances to the next live node in key order. Returns false at the end of the tree.</summary>
    public bool MoveNext()
    {
        try
        {
            return MoveNextCore();
        }
        catch (Exception ex) when (EseGuard.IsBackstop(ex))
        {
            throw EseGuard.Convert(_db.Diagnostics, ex);
        }
    }

    private static void Keep(ReadOnlySpan<byte> source, ref byte[] buffer, out int length)
    {
        if (buffer.Length < source.Length)
        {
            buffer = new byte[Math.Max(source.Length, 2 * buffer.Length)];
        }

        source.CopyTo(buffer);
        length = source.Length;
    }

    private bool MoveNextCore()
    {
        while (true)
        {
            if (_page is null)
            {
                _hasCurrent = false;
                return false;
            }

            if (_nextItag < _page.Header.ItagMicFree)
            {
                int itag = _nextItag++;
                Node node = _page.ReadNode(itag, _page.CommonPrefix());
                if (node.Flags.HasFlag(NodeFlags.Deleted))
                {
                    continue;
                }

                // Live keys of a unique tree strictly increase along the leaf chain. This bounds every walk: a sibling-chain
                // cycle must return to a smaller key and is detected here (btree.md 4.6).
                int order = _hasLast ? node.CompareKeyTo(_key.AsSpan(0, _keyLength)) : 1;
                if (order == 0 && !_uniqueKeys)
                {
                    order = node.Data.SequenceCompareTo(_lastData.AsSpan(0, _lastDataLength));
                }

                if (order <= 0)
                {
                    throw new EseCorruptException($"page {_page.Pgno} tag {itag}: key is not greater than the previous key (leaf order or sibling chain corrupt)");
                }

                if (_key.Length < node.KeyLength)
                {
                    _key = new byte[Math.Max(node.KeyLength, 2 * _key.Length)];
                }

                node.CopyKeyTo(_key);
                _keyLength = node.KeyLength;
                if (!_uniqueKeys)
                {
                    Keep(node.Data, ref _lastData, out _lastDataLength);
                }

                _hasLast = true;
                _itag = itag;
                _dataOffset = node.DataOffset;
                _dataLength = node.Data.Length;
                _hasCurrent = true;
                return true;
            }

            uint next = _page.Header.PgnoNext;
            uint prev = _page.Pgno;
            if (next == 0)
            {
                _page = null;
                _hasCurrent = false;
                return false;
            }

            if (++_hops > _db.PageCountBound)
            {
                throw new EseCorruptException($"leaf chain longer than the {_db.PageCountBound} pages of the file (cycle)");
            }

            Page page = ReadTreePage(next);
            if (!page.Header.Flags.HasFlag(PageFlags.Leaf))
            {
                throw new EseCorruptException($"leaf chain leads to page {next}, which is not a leaf");
            }

            if (page.Header.PgnoPrev != prev)
            {
                throw new EseCorruptException($"leaf chain broken: page {next} prev {page.Header.PgnoPrev} != {prev}");
            }

            _page = page;
            _nextItag = page.Header.CtagReserved;
        }
    }

    private Page ReadTreePage(uint pgno)
    {
        Page page = _db.ReadPage(pgno, _expectedObjid);
        page.ValidateLayout();
        if (page.Header.Flags.HasFlag(PageFlags.SpaceTree))
        {
            throw new EseCorruptException($"page {pgno} is a space-tree page inside a data tree");
        }

        if (_expectLongValue is bool lv && page.Header.Flags.HasFlag(PageFlags.LongValue) != lv)
        {
            throw new EseCorruptException($"page {pgno}: fPageLongValue is {!lv}, tree expects {lv}");
        }

        return page;
    }

    /// <summary>Descends from the root: to the leftmost leaf, or toward <paramref name="key"/>.</summary>
    private Page Descend(ReadOnlySpan<byte> key, bool leftmost)
    {
        Page page = ReadTreePage(_rootPgno);
        int depth = 0;
        while (!page.Header.Flags.HasFlag(PageFlags.Leaf))
        {
            depth++;
            if (depth > 64)
            {
                throw new EseCorruptException("tree deeper than 64 levels");
            }

            int count = page.NodeCount;
            if (count == 0)
            {
                throw new EseCorruptException($"internal page {page.Pgno} has no nodes");
            }

            ReadOnlySpan<byte> prefix = page.CommonPrefix();
            int first = page.Header.CtagReserved;

            // The last node's key is not compared: it is +infinity.
            int childItag = leftmost ? first : FirstNodeFrom(page, key, orEqual: false, first, first + count - 1);

            Node child = page.ReadNode(childItag, prefix);
            if (child.Data.Length != 4)
            {
                throw new EseCorruptException($"internal node on page {page.Pgno} has data length {child.Data.Length}");
            }

            uint childPgno = BinaryPrimitives.ReadUInt32LittleEndian(child.Data);
            if (childPgno == page.Pgno)
            {
                throw new EseCorruptException($"internal page {page.Pgno} points to itself");
            }

            page = ReadTreePage(childPgno);
        }

        return page;
    }

    /// <summary>
    /// Binary search over the nodes of a page (deleted ones included: they are in key order too): the tag of the first node
    /// in [<paramref name="low"/>, <paramref name="high"/>) whose key is greater than <paramref name="key"/>, or equal to it
    /// when <paramref name="orEqual"/>; <paramref name="high"/> when there is none.
    /// </summary>
    private static int FirstNodeFrom(Page page, ReadOnlySpan<byte> key, bool orEqual, int low, int high)
    {
        ReadOnlySpan<byte> prefix = page.CommonPrefix();
        while (low < high)
        {
            int middle = low + ((high - low) / 2);
            int order = page.ReadNode(middle, prefix).CompareKeyTo(key);
            if (order > 0 || (order == 0 && orEqual))
            {
                high = middle;
            }
            else
            {
                low = middle + 1;
            }
        }

        return low;
    }

    /// <summary>Sets the cursor so that the next MoveNext examines tag <paramref name="itag"/> on <paramref name="leaf"/>.</summary>
    private void SetPosition(Page leaf, int itag)
    {
        _page = leaf;
        _nextItag = itag;
        _hasCurrent = false;
    }
}