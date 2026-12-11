namespace EseNT.Core.Log.Records;

/// <summary>
/// Commit (lrtyp 6), LRCOMMIT (logapi.hxx:1433): 4 bytes. Commit0 (9) starts with it and adds le_trxCommit0.
/// <code>
/// +0x00 3 LRTRX_
/// +0x03 1 LEVEL  levelCommitTo
/// </code>
/// </summary>
public readonly struct LrCommit
{
    /// <summary>sizeof(LRCOMMIT).</summary>
    public const int Size = 4;

    /// <summary>Decodes the first <see cref="Size"/> bytes of a record.</summary>
    /// <param name="record">The record, starting at lrtyp.</param>
    public LrCommit(ReadOnlySpan<byte> record)
    {
        Trx = new LrTrx(record);
        LevelCommitTo = record[0x03];
    }

    /// <summary>LRTRX_ (0x00).</summary>
    public LrTrx Trx { get; }

    /// <summary>levelCommitTo (0x03).</summary>
    public byte LevelCommitTo { get; }
}
