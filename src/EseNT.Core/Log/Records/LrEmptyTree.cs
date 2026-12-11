using System.Buffers.Binary;

namespace EseNT.Core.Log.Records;

/// <summary>
/// EmptyTree (lrtyp 48), LREMPTYTREE (logapi.hxx:1037): 46 bytes, then the list of emptied pages.
/// <code>
/// +0x00 44 LRNODE_                      le_pgno is the root of the tree
/// +0x2C  2 USHORT le_cbEmptyPageList    bytes of EMPTYPAGE structures that follow
/// +0x2E    rgb: EMPTYPAGE[cbEmptyPageList / 16]
/// </code>
/// The entries are read from the record, which must stay valid while they are.
/// </summary>
public readonly ref struct LrEmptyTree
{
    /// <summary>sizeof(LREMPTYTREE).</summary>
    public const int Size = 46;

    private readonly ReadOnlySpan<byte> _record;

    /// <summary>Decodes the fixed part of the record.</summary>
    /// <param name="record">The whole record, starting at lrtyp.</param>
    public LrEmptyTree(ReadOnlySpan<byte> record)
    {
        _record = record;
        Node = new LrNode(record);
        CbEmptyPageList = BinaryPrimitives.ReadUInt16LittleEndian(record[0x2C..]);
    }

    /// <summary>LRNODE_ (0x00).</summary>
    public LrNode Node { get; }

    /// <summary>le_cbEmptyPageList (0x2C).</summary>
    public ushort CbEmptyPageList { get; }

    /// <summary>Length of the record: the fixed part and the page list.</summary>
    public int Length => Size + CbEmptyPageList;

    /// <summary>Number of whole EMPTYPAGE entries in the list.</summary>
    public int Count => CbEmptyPageList / EmptyPage.Size;

    /// <summary>The entry at <paramref name="index"/> (0 to <see cref="Count"/> - 1).</summary>
    public EmptyPage GetPage(int index) => new(_record.Slice(Size + (index * EmptyPage.Size), EmptyPage.Size));
}
