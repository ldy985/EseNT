using System.Buffers.Binary;
using EseNT.Core.Enums;
using EseNT.Core.Pages;

namespace EseNT.Core.Log.Records;

/// <summary>
/// One page of an EmptyTree record, EMPTYPAGE (btsplit.hxx:447): 16 bytes.
/// <code>
/// +0x00 8 DBTIME dbtimeBefore
/// +0x08 4 PGNO   pgno
/// +0x0C 4 ULONG  ulFlags        copy of the page flags, for debugging
/// </code>
/// </summary>
public readonly struct EmptyPage
{
    /// <summary>sizeof(EMPTYPAGE).</summary>
    public const int Size = 16;

    /// <summary>Decodes one entry.</summary>
    /// <param name="entry">The 16 bytes of the entry.</param>
    public EmptyPage(ReadOnlySpan<byte> entry)
    {
        DbtimeBefore = BinaryPrimitives.ReadInt64LittleEndian(entry);
        Pgno = BinaryPrimitives.ReadUInt32LittleEndian(entry[0x08..]);
        Flags = (PageFlags)BinaryPrimitives.ReadUInt32LittleEndian(entry[0x0C..]);
    }

    /// <summary>dbtimeBefore (0x00).</summary>
    public long DbtimeBefore { get; }

    /// <summary>pgno (0x08).</summary>
    public uint Pgno { get; }

    /// <summary>ulFlags (0x0C).</summary>
    public PageFlags Flags { get; }
}