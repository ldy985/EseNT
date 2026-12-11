using System.Buffers.Binary;
using EseNT.Core.Diagnostics.Internal;
using EseNT.Core.Enums;
using EseNT.Core.Exceptions;
using EseNT.Core.Records.Internal;
using EseNT.Core.Schema;
using EseNT.Core.Values.Internal;

namespace EseNT.Core.Values;

/// <summary>
/// A long value stored outside its record (in the table's long-value tree), not yet read. Valid as long as the
/// <see cref="EseDatabase"/> it came from is open. A handle may be used from one thread at a time; each stream from
/// <see cref="OpenRead"/> is independent.
/// </summary>
public sealed class EseLongValue
{
    private readonly EseDatabase _db;
    private readonly TableDef _table;
    private readonly byte[] _lidKey;
    private uint? _size;

    internal EseLongValue(EseDatabase db, TableDef table, ColumnDef column, byte[] lidKey)
    {
        _db = db;
        _table = table;
        Column = column;
        _lidKey = lidKey;
    }

    /// <summary>The column this value belongs to (LongBinary or LongText).</summary>
    public ColumnDef Column { get; }

    /// <summary>The long value id (LID, 32 or 64 bit; LvId / _LID64, daedef.hxx).</summary>
    public ulong Lid => _lidKey.Length == 4 ? BinaryPrimitives.ReadUInt32BigEndian(_lidKey) : BinaryPrimitives.ReadUInt64BigEndian(_lidKey);

    /// <summary>Size of the value in bytes (LVROOT ulSize, ULONG, lv.hxx). Reads the value's root node on first use.</summary>
    /// <exception cref="EseException">The root is missing, unreferenced, encrypted or malformed.</exception>
    public uint Size => _size ??= ReadSize();

    /// <summary>
    /// Opens a read-only, seekable stream over the raw bytes of the value (for LongText: UTF-16LE or the column's code page).
    /// Chunks are read and decompressed only as the stream reaches them; seeking does not read the chunks skipped.
    /// At most one chunk is held in memory. Reading after the database is disposed throws <see cref="ObjectDisposedException"/>.
    /// </summary>
    /// <exception cref="EseException">The root is missing, unreferenced, encrypted or malformed (chunks are checked as they are read).</exception>
    public Stream OpenRead() => new EseLongValueStream(_db, _table, _lidKey);

    private uint ReadSize()
    {
        try
        {
            return _db.OpenLvRoot(_table, _lidKey, out _, out _);
        }
        catch (Exception ex) when (EseGuard.IsBackstop(ex))
        {
            throw EseGuard.Convert(_db.Diagnostics, ex);
        }
    }

    /// <summary>Reads the whole value as raw bytes.</summary>
    /// <exception cref="EseException">The value is malformed, or larger than a .NET array can hold (use <see cref="OpenRead"/>).</exception>
    public byte[] ToArray() => _db.ReadLongValueGuarded(_table, _lidKey);

    /// <summary>
    /// Reads the whole value and decodes it as <see cref="EseLongValueMode.Materialize"/> does: byte[] for LongBinary,
    /// string or <see cref="EseRawText"/> for LongText.
    /// </summary>
    public object GetValue() => Decode(ToArray());

    /// <summary>Decodes raw bytes of this value (for example bytes collected from <see cref="OpenRead"/>) by the column's type.</summary>
    public object Decode(ReadOnlySpan<byte> rawBytes) => RecordDecoder.Scalar(_table, Column, rawBytes)!;

    /// <inheritdoc/>
    public override string ToString() => $"long value {Lid} of {_table.Name}.{Column.Name}";
}