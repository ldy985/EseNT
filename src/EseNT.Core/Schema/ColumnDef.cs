using EseNT.Core.Enums;

namespace EseNT.Core.Schema;

/// <summary>Column definition from the catalog (catalog.md 2.4).</summary>
public sealed class ColumnDef
{
    /// <summary>Column name (catalog Name, fid 128).</summary>
    public required string Name { get; init; }

    /// <summary>Column id: fid 1..127 fixed, 128..255 variable, 256.. tagged (record.md 3.2). Template bit 0x80000000 not set here.</summary>
    public required uint ColumnId { get; init; }

    /// <summary>JET_coltyp value.</summary>
    public required JetColtyp Coltyp { get; init; }

    /// <summary>cbMax (FIELD.cbMaxLen is a ULONG, src\inc\tdb.hxx:318; catalog SpaceUsage, fid 5 of a column record).</summary>
    public required uint CbMax { get; init; }

    /// <summary>Code page (catalog PagesOrLocale): 1200 Unicode, 1252 ASCII, 0 binary.</summary>
    public required CodePage CodePage { get; init; }

    /// <summary>FIELD flags (ffield, catalog.md 2.4a).</summary>
    public required FieldFlags FieldFlags { get; init; }

    /// <summary>ibRecordOffset (a WORD, src\inc\tdb.hxx:320; absolute from record start) for fixed columns; 0 otherwise.</summary>
    public required ushort FixedOffset { get; init; }

    /// <summary>Raw default value bytes from the catalog (catalog.md 2.2 fid 131), or null.</summary>
    public byte[]? DefaultValue { get; init; }

    /// <summary>Column template name (fid 130 for column records), when present.</summary>
    public string? TemplateName { get; init; }

    /// <summary>True when the column is inherited from a template table (derived tables, record.md 4.8, catalog.md 4.7).</summary>
    public bool InheritedFromTemplate { get; init; }

    /// <summary>Plain field id (ColumnId without the template bit 0x80000000); the id used in records.</summary>
    public uint Fid => ColumnId & 0x7FFFFFFF;

    /// <summary>True for fixed columns (fid 1..127).</summary>
    public bool IsFixed => Fid >= 1 && Fid <= 127;

    /// <summary>True for variable columns (fid 128..255).</summary>
    public bool IsVariable => Fid >= 128 && Fid <= 255;

    /// <summary>True for tagged columns (fid 256 and above).</summary>
    public bool IsTagged => Fid >= 256;

    /// <summary>True when the column has a default value (ffieldDefault) and the catalog holds it.</summary>
    public bool HasDefault => FieldFlags.HasFlag(FieldFlags.Default) && DefaultValue is not null;

    /// <summary>True for LV-capable types (LongBinary / LongText).</summary>
    public bool IsLongValueType => Coltyp is JetColtyp.LongBinary or JetColtyp.LongText;

    /// <summary>JET grbit reported for the column (catalog.md 2.4a mapping, section 3).</summary>
    public ColumnGrbit Grbit
    {
        get
        {
            ColumnGrbit g = 0;
            if (IsFixed)
            {
                g |= ColumnGrbit.Fixed;
            }
            else if (IsTagged)
            {
                g |= ColumnGrbit.Tagged;
            }

            Map(FieldFlags.NotNull, ColumnGrbit.NotNull);
            Map(FieldFlags.Version, ColumnGrbit.Version);
            Map(FieldFlags.Autoincrement, ColumnGrbit.Autoincrement);
            Map(FieldFlags.Multivalued, ColumnGrbit.MultiValued);
            Map(FieldFlags.EscrowUpdate, ColumnGrbit.EscrowUpdate);
            Map(FieldFlags.Finalize, ColumnGrbit.Finalize);
            Map(FieldFlags.UserDefinedDefault, ColumnGrbit.UserDefinedDefault);
            Map(FieldFlags.DeleteOnZero, ColumnGrbit.DeleteOnZero);
            Map(FieldFlags.Compressed, ColumnGrbit.Compressed);
            Map(FieldFlags.Encrypted, ColumnGrbit.Encrypted);
            return g;

            void Map(FieldFlags flag, ColumnGrbit grbit)
            {
                if (FieldFlags.HasFlag(flag))
                {
                    g |= grbit;
                }
            }
        }
    }
}