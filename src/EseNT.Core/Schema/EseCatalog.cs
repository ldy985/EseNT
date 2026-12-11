using System.Buffers.Binary;
using EseNT.Core.Exceptions;
using EseNT.Core.Keys;
using EseNT.Core.Pages;
using EseNT.Core.Records;
using EseNT.Core.Storage;

namespace EseNT.Core.Schema;

/// <summary>
/// Catalog bootstrap from a bare file. Spec: catalog.md 1 (roots: MSysObjects pgno 4 / objid 2, shadow pgno 24 / objid 3),
/// 2.1-2.2 (record layout, fixed offsets, var and tagged columns), 2.3-2.6 (table, column, index, LV records),
/// 2.5a-2.5c (KeyFldIDs, IDB flags, fIDXFlags), 4.2 (bootstrap steps), 4.5 (consistency), 8 (shadow fallback).
/// </summary>
internal static class EseCatalog
{
    /// <summary>MSysObjects root pgno (catalog.md 2.8, 3).</summary>
    public const uint MsoRootPgno = 4;

    /// <summary>MSysObjects objid (catalog.md 3).</summary>
    public const uint MsoObjid = 2;

    /// <summary>MSysObjectsShadow root pgno (catalog.md 3).</summary>
    public const uint ShadowRootPgno = 24;

    /// <summary>MSysObjectsShadow objid (catalog.md 3).</summary>
    public const uint ShadowObjid = 3;

    /// <summary>Hard-coded definition of the 29 MSysObjects columns (catalog.md 2.1, 2.2; offsets from 2.1 packing).</summary>
    public static TableDef MsoDefinition { get; } = BuildMsoDefinition();

    private static TableDef BuildMsoDefinition()
    {
        var t = new TableDef
        {
            Name = "MSysObjects",
            Objid = MsoObjid,
            PgnoFdp = MsoRootPgno,
            ObjectFlags = ObjectFlags.System,
        };

        void Fixed(string name, uint fid, JetColtyp coltyp, uint cb, ushort off) =>
            t.Columns.Add(new ColumnDef
            {
                Name = name, ColumnId = fid, Coltyp = coltyp, CbMax = cb, CodePage = CodePage.None,
                FieldFlags = 0, FixedOffset = off,
            });

        void Var(string name, uint fid, JetColtyp coltyp, CodePage cp) =>
            t.Columns.Add(new ColumnDef
            {
                Name = name, ColumnId = fid, Coltyp = coltyp, CbMax = 255, CodePage = cp, FieldFlags = 0, FixedOffset = 0,
            });

        void Tagged(string name, uint fid, JetColtyp coltyp, CodePage cp) =>
            t.Columns.Add(new ColumnDef
            {
                Name = name, ColumnId = fid, Coltyp = coltyp, CbMax = 0, CodePage = cp, FieldFlags = 0, FixedOffset = 0,
            });

        Fixed("ObjidTable", 1, JetColtyp.Long, 4, 4);
        Fixed("Type", 2, JetColtyp.Short, 2, 8);
        Fixed("Id", 3, JetColtyp.Long, 4, 10);
        Fixed("ColtypOrPgnoFDP", 4, JetColtyp.Long, 4, 14);
        Fixed("SpaceUsage", 5, JetColtyp.Long, 4, 18);
        Fixed("Flags", 6, JetColtyp.Long, 4, 22);
        Fixed("PagesOrLocale", 7, JetColtyp.Long, 4, 26);
        Fixed("RootFlag", 8, JetColtyp.Bit, 1, 30);
        Fixed("RecordOffset", 9, JetColtyp.Short, 2, 31);
        Fixed("LCMapFlags", 10, JetColtyp.Long, 4, 33);
        Fixed("KeyMost", 11, JetColtyp.UnsignedShort, 2, 37);
        Fixed("LVChunkMax", 12, JetColtyp.Long, 4, 39);
        Fixed("PgnoFDPLastSetTime", 13, JetColtyp.DateTime, 8, 43);

        Var("Name", 128, JetColtyp.Text, CodePage.English);
        Var("Stats", 129, JetColtyp.Binary, CodePage.None);
        Var("TemplateTable", 130, JetColtyp.Text, CodePage.English);
        Var("DefaultValue", 131, JetColtyp.Binary, CodePage.None);
        Var("KeyFldIDs", 132, JetColtyp.Binary, CodePage.None);
        Var("VarSegMac", 133, JetColtyp.Binary, CodePage.None);
        Var("ConditionalColumns", 134, JetColtyp.Binary, CodePage.None);
        Var("TupleLimits", 135, JetColtyp.Binary, CodePage.None);
        Var("Version", 136, JetColtyp.Binary, CodePage.None);
        Var("SortID", 137, JetColtyp.Binary, CodePage.None);

        Tagged("CallbackData", 256, JetColtyp.LongBinary, CodePage.None);
        Tagged("CallbackDependencies", 257, JetColtyp.LongBinary, CodePage.None);
        Tagged("SeparateLV", 258, JetColtyp.LongBinary, CodePage.None);
        Tagged("SpaceHints", 259, JetColtyp.LongBinary, CodePage.None);
        Tagged("SpaceDeferredLVHints", 260, JetColtyp.LongBinary, CodePage.None);
        Tagged("LocaleName", 261, JetColtyp.LongBinary, CodePage.None);
        return t;
    }

    /// <summary>
    /// Reads the catalog and returns every table (system and user) with its columns, indexes and LV tree link.
    /// Reads MSysObjects. A failure to read it is an error, as in the engine; only when the caller opted into
    /// <see cref="EseOpenOptions.AllowShadowCatalogFallback"/> is the shadow (pgno 24) read instead, and that is reported
    /// through <see cref="EseDatabase.Diagnostics"/> (catalog.md 8; the engine itself uses the shadow only in repair).
    /// </summary>
    public static List<TableDef> Load(EseDatabase db)
    {
        List<object?[]> records;
        try
        {
            records = ReadRecords(db, MsoRootPgno, MsoObjid);
        }
        catch (EseCorruptException ex) when (db.Options.AllowShadowCatalogFallback)
        {
            db.Diagnostics.CatalogReadFromShadow($"MSysObjects could not be read ({ex.Message}); MSysObjectsShadow used");
            records = ReadRecords(db, ShadowRootPgno, ShadowObjid);
        }

        return BuildTables(db, records);
    }

    /// <summary>Catalog columns the reader uses; the other 21 are not decoded (a bad unused value must not kill the open).</summary>
    private static readonly HashSet<string> UsedColumns = new(StringComparer.Ordinal)
    {
        "ObjidTable", "Type", "Id", "ColtypOrPgnoFDP", "SpaceUsage", "Flags", "PagesOrLocale", "RecordOffset",
        "Name", "TemplateTable", "DefaultValue", "KeyFldIDs", "LVChunkMax", "KeyMost",
        "VarSegMac", "ConditionalColumns", "TupleLimits", "LCMapFlags", "Version", "SortID", "LocaleName",
    };

    private static List<object?[]> ReadRecords(EseDatabase db, uint root, uint objid)
    {
        var list = new List<object?[]>();
        var cursor = new BTreeCursor(db, root, objid, expectLongValue: false);
        if (!cursor.MoveFirst())
        {
            return list;
        }

        Func<ColumnDef, bool> wanted = c => UsedColumns.Contains(c.Name);
        do
        {
            list.Add(RecordDecoder.Decode(db, MsoDefinition, cursor.Data, wanted));
        }
        while (cursor.MoveNext());
        return list;
    }

    private static int ColIndex(TableDef mso, string name)
    {
        for (int i = 0; i < mso.Columns.Count; i++)
        {
            if (mso.Columns[i].Name == name)
            {
                return i;
            }
        }

        throw new EseCorruptException($"MSysObjects definition has no column {name}");
    }

    /// <summary>Reads an integer catalog cell; a NULL or a non-integer is corruption unless the cell is optional.</summary>
    private static long Int(object?[] r, int i, string name, bool optional = false)
    {
        switch (r[i])
        {
            case int v: return v;
            case short v: return v;
            case ushort v: return v;
            case uint v: return v;
            case long v: return v;
            case byte v: return v;
            case null when optional: return 0;
            case null: throw new EseCorruptException($"catalog row has NULL {name}");
            default: throw new EseCorruptException($"catalog cell {name} has type {r[i]!.GetType().Name}");
        }
    }

    /// <summary>The code page of a column record. The engine keeps FIELD.cp as a USHORT (srcinc	db.hxx:322; cat.cxx:6074 takes the low 16 bits of the cell); a cell outside 0..65535 is refused.</summary>
    private static CodePage CodePageOf(long cell, long columnId) =>
        cell is >= 0 and <= ushort.MaxValue
            ? (CodePage)(ushort)cell
            : throw new EseCorruptException($"column record with id {columnId}: code page {cell} is outside 0..65535");

    private static string Str(object?[] r, int i, string what) =>
        r[i] as string is { Length: > 0 } s ? s : throw new EseCorruptException($"{what} record without a name");

    private static List<TableDef> BuildTables(EseDatabase db, List<object?[]> records)
    {
        var mso = MsoDefinition;
        int iObjidTable = ColIndex(mso, "ObjidTable");
        int iType = ColIndex(mso, "Type");
        int iId = ColIndex(mso, "Id");
        int iColtyp = ColIndex(mso, "ColtypOrPgnoFDP");
        int iSpace = ColIndex(mso, "SpaceUsage");
        int iFlags = ColIndex(mso, "Flags");
        int iLocale = ColIndex(mso, "PagesOrLocale");
        int iRecOff = ColIndex(mso, "RecordOffset");
        int iName = ColIndex(mso, "Name");
        int iTemplate = ColIndex(mso, "TemplateTable");
        int iDefault = ColIndex(mso, "DefaultValue");
        int iKeyFld = ColIndex(mso, "KeyFldIDs");
        int iLvChunk = ColIndex(mso, "LVChunkMax");
        int iKeyMost = ColIndex(mso, "KeyMost");
        int iVarSegMac = ColIndex(mso, "VarSegMac");
        int iConditional = ColIndex(mso, "ConditionalColumns");
        int iTuples = ColIndex(mso, "TupleLimits");
        int iLcMap = ColIndex(mso, "LCMapFlags");
        int iVersion = ColIndex(mso, "Version");
        int iSortId = ColIndex(mso, "SortID");
        int iLocaleName = ColIndex(mso, "LocaleName");

        var tables = new Dictionary<uint, TableDef>();
        var columns = new Dictionary<uint, List<ColumnDef>>();
        var deleted = new Dictionary<uint, List<ColumnDef>>();
        var indexes = new Dictionary<uint, List<IndexDef>>();
        var lvs = new List<(uint Owner, uint Objid, uint Pgno)>();

        // Pass 1: tables (type 1).
        foreach (var r in records)
        {
            if (Int(r, iType, "Type") != (long)SysObj.Table)
            {
                continue;
            }

            uint objid = unchecked((uint)Int(r, iId, "Id"));
            var t = new TableDef
            {
                Name = Str(r, iName, "table"),
                Objid = objid,
                PgnoFdp = unchecked((uint)Int(r, iColtyp, "ColtypOrPgnoFDP")),
                ObjectFlags = (ObjectFlags)unchecked((uint)Int(r, iFlags, "Flags")),
                LvChunkMax = checked((int)Int(r, iLvChunk, "LVChunkMax", optional: true)),
                TemplateName = r[iTemplate] as string is { Length: > 0 } tpl ? tpl : null,
            };
            if (!tables.TryAdd(objid, t))
            {
                throw new EseCorruptException($"two table records with objid {objid}");
            }
        }

        // Pass 2: columns (type 2), indexes (type 3), LV trees (type 4), callbacks (5).
        foreach (var r in records)
        {
            long type = Int(r, iType, "Type");
            if (type == (long)SysObj.Table)
            {
                continue;
            }

            uint owner = unchecked((uint)Int(r, iObjidTable, "ObjidTable"));
            switch (type)
            {
                case (long)SysObj.Column:
                {
                    // The template bit is not persisted in the catalog (cat.cxx:3575); a set bit 31 is not a valid column id.
                    long id = Int(r, iId, "Id");
                    if (id < 1 || id > 0x7FFF)
                    {
                        throw new EseCorruptException($"column record with id {id}");
                    }

                    var c = new ColumnDef
                    {
                        Name = Str(r, iName, "column"),
                        ColumnId = (uint)id,
                        Coltyp = (JetColtyp)unchecked((uint)Int(r, iColtyp, "ColtypOrPgnoFDP")),
                        CbMax = unchecked((uint)Int(r, iSpace, "SpaceUsage", optional: true)),
                        CodePage = CodePageOf(Int(r, iLocale, "PagesOrLocale", optional: true), id),
                        FieldFlags = (FieldFlags)(unchecked((uint)Int(r, iFlags, "Flags")) & 0xFFFF),
                        // The catalog's rows about its own fixed columns carry RecordOffset 4 for every column (measured:
                        // EseNT.Cli keytest rebuilds the catalog's keys from its rows only with the built-in offsets), so the
                        // built-in catalog layout is used for the catalog and its shadow.
                        FixedOffset = owner is MsoObjid or ShadowObjid && MsoDefinition.TryGetColumn((uint)id, out ColumnDef? builtIn) && builtIn.IsFixed
                            ? builtIn.FixedOffset
                            : unchecked((ushort)Int(r, iRecOff, "RecordOffset", optional: true)),
                        DefaultValue = r[iDefault] as byte[],
                        TemplateName = r[iTemplate] as string,
                    };

                    // A deleted column keeps its catalog row with coltyp Nil (renamed JetStub_<objid>_<fid>): the engine skips it
                    // (cat.cxx:3606-3633, 4032, 6042, 6372). Its fid stays reserved, so no other column is renumbered.
                    var target = c.Coltyp == JetColtyp.Nil ? deleted : columns;
                    if (!target.TryGetValue(owner, out var list))
                    {
                        target[owner] = list = new List<ColumnDef>();
                    }

                    list.Add(c);
                    break;
                }

                case (long)SysObj.Index:
                {
                    uint flags = unchecked((uint)Int(r, iFlags, "Flags"));
                    ushort keyMost = r[iKeyMost] is null ? (ushort)255 : unchecked((ushort)Int(r, iKeyMost, "KeyMost"));
                    var idx = new IndexDef
                    {
                        Name = Str(r, iName, "index"),
                        Objid = unchecked((uint)Int(r, iId, "Id")),
                        PgnoFdp = unchecked((uint)Int(r, iColtyp, "ColtypOrPgnoFDP")),
                        Fidb = (IdbFlags)(ushort)(flags & 0xFFFF),
                        FIdx = (IdxFlags)(ushort)(flags >> 16),
                        KeyMost = keyMost,
                        VarSegMac = r[iVarSegMac] is byte[] { Length: 2 } vsm ? (ushort)(vsm[0] | (vsm[1] << 8)) : keyMost,
                        IsConditional = r[iConditional] is byte[] { Length: > 0 },
                        HasTuples = r[iTuples] is byte[] { Length: > 0 },
                        LocaleName = r[iLocaleName] is byte[] { Length: >= 2 } ln ? System.Text.Encoding.Unicode.GetString(ln).TrimEnd((char)0) : null,
                        LCMapFlags = r[iLcMap] is null ? SortKeyFlags.EseDefault : (SortKeyFlags)unchecked((uint)Int(r, iLcMap, "LCMapFlags")),
                        NlsVersion = r[iVersion] is byte[] { Length: 8 } v1 ? System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(v1.AsSpan(4)) : 0,
                        DefinedNlsVersion = r[iVersion] is byte[] { Length: 8 } v2 ? System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(v2) : 0,
                        SortId = r[iSortId] is byte[] { Length: 16 } sid ? new Guid(sid) : Guid.Empty,
                        Segments = DecodeSegments(r[iKeyFld] as byte[] ?? Array.Empty<byte>(), (IdxFlags)(ushort)(flags >> 16)),
                    };
                    if (!indexes.TryGetValue(owner, out var list))
                    {
                        indexes[owner] = list = new List<IndexDef>();
                    }

                    list.Add(idx);
                    break;
                }

                case (long)SysObj.LongValue:
                    lvs.Add((owner, unchecked((uint)Int(r, iId, "Id")), unchecked((uint)Int(r, iColtyp, "ColtypOrPgnoFDP"))));
                    break;

                case (long)SysObj.Callback:
                    Diagnostics.EseLog.CatalogCallbackIgnored(db.Logger);
                    break;

                case (long)SysObj.SlvAvailObsolete:
                case (long)SysObj.SlvOwnerMapObsolete:
                    Diagnostics.EseLog.CatalogSlvIgnored(db.Logger); // cat.hxx:34-35 obsolete sysobj types
                    break;

                default:
                    throw new EseUnsupportedException($"catalog row of unknown type {type}");
            }
        }

        foreach (var (owner, objid, pgno) in lvs)
        {
            if (!tables.TryGetValue(owner, out var t))
            {
                throw new EseCorruptException($"LV record {objid} owned by unknown table {owner}");
            }

            if (t.LvPgnoFdp != 0)
            {
                throw new EseCorruptException($"table {t.Name} has two LV records");
            }

            t.LvPgnoFdp = pgno;
            t.LvObjid = objid;
        }

        foreach (uint owner in columns.Keys.Concat(deleted.Keys).Concat(indexes.Keys))
        {
            if (!tables.ContainsKey(owner))
            {
                throw new EseCorruptException($"column or index record owned by unknown table objid {owner}");
            }
        }

        foreach (var (objid, t) in tables)
        {
            if (columns.TryGetValue(objid, out var cols))
            {
                cols.Sort((a, b) => a.ColumnId.CompareTo(b.ColumnId));
                for (int i = 1; i < cols.Count; i++)
                {
                    if (cols[i].ColumnId == cols[i - 1].ColumnId)
                    {
                        throw new EseCorruptException($"table {t.Name}: two columns with id {cols[i].ColumnId}");
                    }
                }

                t.Columns.AddRange(cols);
            }

            if (deleted.TryGetValue(objid, out var dels))
            {
                t.DeletedColumns.AddRange(dels);
            }

            if (indexes.TryGetValue(objid, out var idxs))
            {
                // Primary index first (fidb 0x20).
                idxs.Sort((a, b) => b.Fidb.HasFlag(IdbFlags.Primary).CompareTo(a.Fidb.HasFlag(IdbFlags.Primary)));
                t.Indexes.AddRange(idxs);
            }

            // A table with no primary index is a sequential table (cat.cxx:8540-8553): legal, rows live at the table's pgnoFDP.
            var primaries = t.Indexes.Where(i => i.Fidb.HasFlag(IdbFlags.Primary)).ToList();
            if (primaries.Count > 1)
            {
                throw new EseCorruptException($"table {t.Name} has {primaries.Count} primary indexes");
            }

            if (primaries.Count == 1 && primaries[0].PgnoFdp != t.PgnoFdp)
            {
                throw new EseCorruptException($"table {t.Name}: primary index pgnoFDP {primaries[0].PgnoFdp} != table pgnoFDP {t.PgnoFdp}");
            }
        }

        // Derived tables: append the template's columns, flagged and with the template bit (catalog.md 4.7, record.md 4.8).
        foreach (var t in tables.Values.Where(t => t.ObjectFlags.HasFlag(ObjectFlags.TableDerived)))
        {
            var template = tables.Values.FirstOrDefault(x => x.ObjectFlags.HasFlag(ObjectFlags.TableTemplate)
                && string.Equals(x.Name, t.TemplateName, StringComparison.OrdinalIgnoreCase));
            if (template is null)
            {
                throw new EseCorruptException($"derived table {t.Name}: template {t.TemplateName ?? "(none)"} not found");
            }

            // The engine's own criterion for the ESE97 layout (cat.cxx:6515-6518): a template column without
            // ffieldTemplateColumnESE98 (0x0100). Only a derived table of such a template differs in its record layout.
            if (template.Columns.Any(tc => !tc.FieldFlags.HasFlag(FieldFlags.TemplateColumnEse98)))
            {
                t.IsEse97Derived = true;
                Diagnostics.EseLog.CatalogEse97Derived(db.Logger);
            }

            foreach (var tc in template.Columns)
            {
                t.Columns.Add(new ColumnDef
                {
                    Name = tc.Name,
                    ColumnId = tc.ColumnId | 0x80000000u,
                    Coltyp = tc.Coltyp,
                    CbMax = tc.CbMax,
                    CodePage = tc.CodePage,
                    FieldFlags = tc.FieldFlags,
                    FixedOffset = tc.FixedOffset,
                    DefaultValue = tc.DefaultValue,
                    TemplateName = tc.TemplateName,
                    InheritedFromTemplate = true,
                });
            }
        }

        return tables.Values.OrderBy(t => t.Objid).ToList();
    }

    /// <summary>Decodes KeyFldIDs (catalog.md 2.5a, 4.3). fIDX bit 0 selects the 4-byte IDXSEG form.</summary>
    private static List<IndexSegment> DecodeSegments(byte[] keyFldIds, IdxFlags fIdx)
    {
        var result = new List<IndexSegment>();
        if (fIdx.HasFlag(IdxFlags.ExtendedColumns))
        {
            if (keyFldIds.Length % 4 != 0)
            {
                throw new EseCorruptException("KeyFldIDs length is not a multiple of 4");
            }

            for (int i = 0; i < keyFldIds.Length; i += 4)
            {
                var bFlags = (IdxSegFlags)keyFldIds[i];
                uint fid = BinaryPrimitives.ReadUInt16LittleEndian(keyFldIds.AsSpan(i + 2));
                uint columnId = fid | (bFlags.HasFlag(IdxSegFlags.TemplateColumn) ? 0x80000000u : 0u);
                result.Add(new IndexSegment(columnId, !bFlags.HasFlag(IdxSegFlags.Descending)));
            }
        }
        else
        {
            if (keyFldIds.Length % 2 != 0)
            {
                throw new EseCorruptException("KeyFldIDs (2-byte form) length is odd");
            }

            for (int i = 0; i < keyFldIds.Length; i += 2)
            {
                result.Add(new IndexSegment(BinaryPrimitives.ReadUInt16LittleEndian(keyFldIds.AsSpan(i)), true));
            }
        }

        return result;
    }
}