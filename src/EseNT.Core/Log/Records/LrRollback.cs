namespace EseNT.Core.Log.Records;

/// <summary>
/// Rollback (lrtyp 7), LRROLLBACK (logapi.hxx:1455): 4 bytes.
/// <code>
/// +0x00 3 LRTRX_
/// +0x03 1 LEVEL  levelRollback    number of levels to roll back
/// </code>
/// </summary>
public readonly struct LrRollback
{
    /// <summary>sizeof(LRROLLBACK).</summary>
    public const int Size = 4;

    /// <summary>Decodes the record.</summary>
    /// <param name="record">The record, starting at lrtyp.</param>
    public LrRollback(ReadOnlySpan<byte> record)
    {
        Trx = new LrTrx(record);
        LevelRollback = record[0x03];
    }

    /// <summary>LRTRX_ (0x00).</summary>
    public LrTrx Trx { get; }

    /// <summary>levelRollback (0x03).</summary>
    public byte LevelRollback { get; }
}
