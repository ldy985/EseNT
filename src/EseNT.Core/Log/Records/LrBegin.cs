namespace EseNT.Core.Log.Records;

/// <summary>
/// Begin (lrtyp 5), LRBEGIN (logapi.hxx:1376): 4 bytes. Begin0 (8) and BeginDT (53) start with it and add le_trxBegin0.
/// <code>
/// +0x00 3 LRTRX_
/// +0x03 1 BYTE   levelBeginFrom : 4 (low bits), clevelsToBegin : 4 (high bits)
/// </code>
/// </summary>
public readonly struct LrBegin
{
    /// <summary>sizeof(LRBEGIN).</summary>
    public const int Size = 4;

    /// <summary>Decodes the first <see cref="Size"/> bytes of a record.</summary>
    /// <param name="record">The record, starting at lrtyp.</param>
    public LrBegin(ReadOnlySpan<byte> record)
    {
        Trx = new LrTrx(record);
        LevelBeginFrom = (byte)(record[0x03] & 0x0F);
        ClevelsToBegin = (byte)(record[0x03] >> 4);
    }

    /// <summary>LRTRX_ (0x00).</summary>
    public LrTrx Trx { get; }

    /// <summary>levelBeginFrom (0x03, bits 0-3): the level the session is at.</summary>
    public byte LevelBeginFrom { get; }

    /// <summary>clevelsToBegin (0x03, bits 4-7): the number of levels opened.</summary>
    public byte ClevelsToBegin { get; }
}
