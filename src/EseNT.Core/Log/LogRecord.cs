using EseNT.Core.Enums;

namespace EseNT.Core.Log;

/// <summary>One logical log record after fragment reassembly (logrecords.md 6.3). Data starts with lrtyp.</summary>
/// <param name="Pos">Position of the record (for a fragmented record: of its LRFRAGMENTBEGIN).</param>
/// <param name="Data">Record bytes.</param>
public readonly record struct LogRecord(LgPos Pos, byte[] Data)
{
    /// <summary>lrtyp (first byte; logapi.hxx:106).</summary>
    public LrType Type => (LrType)Data[0];
}