using System.Buffers.Binary;

namespace EseNT.Core.Log.Records;

/// <summary>
/// MacroBegin (lrtyp 11), LRMACROBEGIN (logapi.hxx:1474), and MacroCommit (12) and MacroAbort (13), LRMACROEND
/// (logapi.hxx:1485): the same 11 bytes.
/// <code>
/// +0x00 3 LRTRX_
/// +0x03 8 DBTIME le_dbtime    names the macro: its records carry this dbtime
/// </code>
/// </summary>
public readonly struct LrMacro
{
    /// <summary>sizeof(LRMACROBEGIN) and sizeof(LRMACROEND).</summary>
    public const int Size = 11;

    /// <summary>Decodes the record.</summary>
    /// <param name="record">The record, starting at lrtyp.</param>
    public LrMacro(ReadOnlySpan<byte> record)
    {
        Trx = new LrTrx(record);
        Dbtime = BinaryPrimitives.ReadInt64LittleEndian(record[0x03..]);
    }

    /// <summary>LRTRX_ (0x00).</summary>
    public LrTrx Trx { get; }

    /// <summary>le_dbtime (0x03).</summary>
    public long Dbtime { get; }
}
