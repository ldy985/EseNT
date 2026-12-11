using System.Buffers.Binary;
using EseNT.Core.Enums;
using EseNT.Core.Exceptions;
using EseNT.Core.Pages;

namespace EseNT.Core.Tests;

/// <summary><see cref="Page"/> on the pages of engine-written databases: header fields, tags, the common prefix, nodes.</summary>
public class PageTests
{
    public static TheoryData<string, int> Databases() => new()
    {
        { "review_values_p4096", 4096 }, { "review_values_p16384", 16384 }, { "edge_p4096", 4096 }, { "review_replay_rand3_p8192", 8192 },
    };

    [Theory]
    [MemberData(nameof(Databases))]
    public void Tag_CommonPrefix_ReadNode_EveryPage(string database, int pageSize)
    {
        int pages = 0, nodes = 0;
        foreach (Page page in Pages(database, pageSize))
        {
            pages++;
            Assert.Equal((uint)pageSize, page.PageSize);
            Assert.Equal(pageSize <= 8192, page.Small);
            Assert.Equal(page.Small ? 40 : 80, page.HeaderSize);
            ReadOnlySpan<byte> prefix = page.CommonPrefix();
            byte[]? previous = null;
            Assert.Equal(page.Small, page.Header is not PageHeader2);
            if (page.Header is PageHeader2 large)
            {
                Assert.Equal(page.Pgno, large.Pgno);
                Assert.Equal(UInt128.Zero, large.Reserved);
            }

            for (int itag = page.Header.CtagReserved; itag < page.Header.ItagMicFree; itag++)
            {
                Tag tag = page.GetTag(itag);
                Assert.True(page.HeaderSize + tag.Ib + tag.Cb <= pageSize, $"page {page.Pgno} tag {itag} outside the page");
                Node node = page.ReadNode(itag, prefix);
                Assert.Equal(itag, node.Itag);
                Assert.Equal(tag.Flags, node.Flags);
                byte[] key = node.KeyToArray();
                Assert.Equal(node.KeyLength, key.Length);
                Assert.True(node.KeyEquals(key));
                Assert.Equal(0, node.CompareKeyTo(key));
                if (page.Header.Flags.HasFlag(PageFlags.Leaf) && previous is not null)
                {
                    Assert.True(node.CompareKeyTo(previous) >= 0, $"page {page.Pgno}: keys of tags {itag - 1} and {itag} are not ascending");
                    Assert.Equal(Math.Sign(key.AsSpan().SequenceCompareTo(previous)), Math.Sign(node.CompareKeyTo(previous)));
                }

                previous = key;
                nodes++;
            }

            Assert.Equal(page.NodeCount, Math.Max(0, page.Header.ItagMicFree - page.Header.CtagReserved));

            // The header's space accounting (cpage.cxx): every byte of the page is header, tag array, tag data or free; the
            // free gap starts after the data and holds no more than the free bytes; uncommitted free bytes are free bytes.
            int used = 0;
            for (int itag = 0; itag < page.Header.ItagMicFree; itag++)
            {
                used += page.GetTag(itag).Cb;
            }

            int tagArray = Tag.Size * page.Header.ItagMicFree;
            Assert.Equal(pageSize, page.HeaderSize + used + tagArray + page.Header.CbFree);
            Assert.True(page.Header.IbMicFree >= used, $"page {page.Pgno}: ibMicFree {page.Header.IbMicFree} < {used} bytes of tag data");
            Assert.True(page.HeaderSize + page.Header.IbMicFree + tagArray <= pageSize, $"page {page.Pgno}: ibMicFree inside the tag array");
            Assert.True(page.Header.CbUncommittedFree <= page.Header.CbFree, $"page {page.Pgno}: cbUncommittedFree > cbFree");
            Assert.True(page.Header.DbtimeDirtied > 0);
        }

        Assert.True(pages > 10 && nodes > 100, $"{pages} pages, {nodes} nodes");
    }

    /// <summary>A tag whose length or offset points outside the page is refused.</summary>
    [Theory]
    [InlineData(0x1FFF, -1)]
    [InlineData(-1, 0x1FFF)]
    [InlineData(1, -1)]
    [InlineData(0, -1)]
    public void ReadNode_DamagedTag_IsCorrupt(int cb, int ib)
    {
        const int PageBytes = 4096;
        Page clean = Pages("review_values_p4096", PageBytes).First(p => p.Header.Flags.HasFlag(PageFlags.Leaf) && p.NodeCount >= 2);
        byte[] data = clean.Data.ToArray();
        int tag = PageBytes - (4 * (clean.Header.CtagReserved + 1));
        if (cb >= 0)
        {
            BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(tag), (ushort)cb);
        }

        if (ib >= 0)
        {
            ushort flags = (ushort)(BinaryPrimitives.ReadUInt16LittleEndian(data.AsSpan(tag + 2)) & 0xE000);
            BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(tag + 2), (ushort)(flags | ib));
        }

        Assert.Throws<EseCorruptException>(() =>
        {
            var page = new Page(clean.Pgno, PageBytes, data);
            page.ReadNode(page.Header.CtagReserved, page.CommonPrefix());
        });
    }

    [Fact]
    public void Tag_OutsideThePage_IsCorrupt()
    {
        Page page = Pages("review_values_p4096", 4096).First();
        Assert.Throws<EseCorruptException>(() => { page.GetTag(4096); });
    }

    /// <summary>The written B-tree pages of a database (never-written pages are all zero).</summary>
    private static IEnumerable<Page> Pages(string database, int pageSize)
    {
        byte[] file = File.ReadAllBytes(TestData.Database(database));
        for (int offset = 2 * pageSize; offset + pageSize <= file.Length; offset += pageSize)
        {
            byte[] data = file.AsSpan(offset, pageSize).ToArray();
            if (data.AsSpan().ContainsAnyExcept((byte)0))
            {
                yield return new Page((uint)(offset / pageSize) - 1, pageSize, data);
            }
        }
    }
}