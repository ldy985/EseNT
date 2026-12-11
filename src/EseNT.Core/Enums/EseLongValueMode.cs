using EseNT.Core.Values;

namespace EseNT.Core.Enums;

/// <summary>How separated long values are returned by <see cref="EseDatabase.ReadRows(EseNT.Core.Schema.TableDef,EseNT.Core.EseReadOptions)"/>.</summary>
public enum EseLongValueMode
{
    /// <summary>
    /// Default. Return an <see cref="EseLongValue"/> handle for every long value that is stored outside the record; nothing
    /// of it is read until the handle is used. Long values small enough to be stored inside the record are still returned
    /// decoded (byte[], string or <see cref="EseRawText"/>).
    /// </summary>
    Deferred = 0,

    /// <summary>Read each long value completely and return it decoded (byte[], string or <see cref="EseRawText"/>).</summary>
    Materialize,
}