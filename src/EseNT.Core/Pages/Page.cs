using System.Buffers.Binary;
using EseNT.Core.Enums;
using EseNT.Core.Exceptions;

namespace EseNT.Core.Pages;

/// <summary>
/// One database page: its header (decoded when the page is created) and access to its tags and nodes (decoded on request).
/// Spec: page.md 2.1-2.3 (PGHDR, PGHDR2, TAG), 3.1 (flags), 4.1-4.2 (offsets and tag masks), btree.md 2.1, 2.3 (prefix).
/// </summary>
public sealed class Page
{
    private readonly byte[] _data;
    private long _prefix = -1;

    /// <summary>Creates a page over an already checksum-verified buffer of one page.</summary>
    internal Page(uint pgno, int pageSize, byte[] data)
    {
        Pgno = pgno;
        CbPage = pageSize;
        _data = data;
        Small = pageSize <= 0x2000;
        Header = Small ? new PageHeader(data) : new PageHeader2(data);
        HeaderSize = Small ? PageHeader.Size : PageHeader2.Size;
    }

    /// <summary>Page number (page.md 4.1).</summary>
    public uint Pgno { get; }

    /// <summary>Page size in bytes.</summary>
    internal int CbPage { get; }

    /// <summary>Page size in bytes.</summary>
    public uint PageSize => (uint)CbPage;

    /// <summary>Raw page bytes.</summary>
    public ReadOnlySpan<byte> Data => _data;

    /// <summary>Small pages are 2K..8K (page.md 1: cbPage &lt;= 0x2000).</summary>
    public bool Small { get; }

    /// <summary>The page header: a <see cref="PageHeader"/> (PGHDR) on a small page, a <see cref="PageHeader2"/> (PGHDR2) on a large one.</summary>
    public PageHeader Header { get; }

    /// <summary>PGHDR size 40 for small pages, PGHDR2 size 80 for large pages (page.md 2.1-2.2).</summary>
    public int HeaderSize { get; }

    /// <summary>Number of node tags (itagMicFree - ctagReserved, never negative).</summary>
    public int NodeCount => Math.Max(0, Header.ItagMicFree - Header.CtagReserved);

    /// <summary>
    /// Structural checks every walked page must pass: itagMicFree not below ctagReserved, and the tag array (4 bytes per tag)
    /// not reaching into the header (page.md 4.2). Throws <see cref="EseCorruptException"/>.
    /// </summary>
    internal void ValidateLayout()
    {
        int mic = Header.ItagMicFree;
        if (mic < Header.CtagReserved)
        {
            throw new EseCorruptException($"page {Pgno}: itagMicFree {mic} < ctagReserved {Header.CtagReserved}");
        }

        if (HeaderSize + (Tag.Size * mic) > CbPage)
        {
            throw new EseCorruptException($"page {Pgno}: {mic} tags do not fit in a page of {CbPage} bytes");
        }
    }

    /// <summary>Tag <paramref name="itag"/> (page.md 2.3, 4.2: the entry is at cbPage - 4 * (itag + 1)).</summary>
    public Tag GetTag(int itag)
    {
        long offset = CbPage - ((long)Tag.Size * (itag + 1L));
        if (offset < 0 || offset + Tag.Size > CbPage)
        {
            throw new EseCorruptException($"page {Pgno}: tag {itag} outside page");
        }

        return new Tag(_data.AsSpan((int)offset, Tag.Size), Small, _data.AsSpan(HeaderSize));
    }

    /// <summary>
    /// The common key prefix of this page (btree.md 4.2). Non-root pages: tag 0 raw bytes. Space-tree root: tag 0 after
    /// the 16-byte SPLIT_BUFFER. Other roots: none.
    /// </summary>
    public ReadOnlySpan<byte> CommonPrefix()
    {
        // Found once per page: start in the high half, length in the low half. Pages are shared between threads; two that
        // race compute the same value.
        long where = Volatile.Read(ref _prefix);
        if (where < 0)
        {
            where = FindCommonPrefix();
            Volatile.Write(ref _prefix, where);
        }

        return _data.AsSpan((int)(where >> 32), (int)(where & 0xFFFF_FFFF));
    }

    private long FindCommonPrefix()
    {
        if (Header.ItagMicFree == 0)
        {
            return 0;
        }

        Tag tag = GetTag(0);
        if (tag.Cb == 0)
        {
            return 0;
        }

        int start = HeaderSize + tag.Ib;
        int length = tag.Cb;
        if (start + length > CbPage)
        {
            throw new EseCorruptException($"page {Pgno}: tag 0 outside page");
        }

        if (Header.Flags.HasFlag(PageFlags.Root))
        {
            if (!Header.Flags.HasFlag(PageFlags.SpaceTree) || length <= 16)
            {
                return 0;
            }

            start += 16;
            length -= 16;
        }

        return ((long)start << 32) | (uint)length;
    }

    /// <summary>
    /// Reads node <paramref name="itag"/>: flags, prefix and suffix of the key, and data (btree.md 4.1). The caller supplies
    /// the page's common prefix. Nothing is copied: the node points into the page and into <paramref name="commonPrefix"/>.
    /// </summary>
    public Node ReadNode(int itag, ReadOnlySpan<byte> commonPrefix)
    {
        Tag tag = GetTag(itag);
        if (tag.Cb < 2)
        {
            throw new EseCorruptException($"page {Pgno} tag {itag}: node length {tag.Cb} < 2");
        }

        int off = HeaderSize + tag.Ib;
        int end = off + tag.Cb;
        if (end > CbPage)
        {
            throw new EseCorruptException($"page {Pgno} tag {itag}: node beyond page end");
        }

        ReadOnlySpan<byte> node = _data.AsSpan(off, tag.Cb);
        int p = 0;
        int prefixLen = 0;
        if (tag.Flags.HasFlag(NodeFlags.Compressed))
        {
            if (node.Length < 4)
            {
                throw new EseCorruptException($"page {Pgno} tag {itag}: node too short for its prefix and suffix lengths");
            }

            prefixLen = BinaryPrimitives.ReadUInt16LittleEndian(node) & 0x1FFF;
            p = 2;
        }

        int suffixLen = BinaryPrimitives.ReadUInt16LittleEndian(node[p..]) & 0x1FFF;
        p += 2;
        if (p + suffixLen > node.Length)
        {
            throw new EseCorruptException($"page {Pgno} tag {itag}: suffix beyond node");
        }

        if (prefixLen > commonPrefix.Length)
        {
            throw new EseCorruptException($"page {Pgno} tag {itag}: prefix {prefixLen} > page prefix {commonPrefix.Length}");
        }

        return new Node(itag, tag.Flags, commonPrefix[..prefixLen], node.Slice(p, suffixLen), node[(p + suffixLen)..], off + p + suffixLen);
    }
}