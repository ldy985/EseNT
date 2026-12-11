using System.Buffers.Binary;
using EseNT.Core.Enums;
using EseNT.Core.Exceptions;
using EseNT.Core.Log;
using EseNT.Core.Log.Records;

namespace EseNT.Core.Redo.Internal;

internal sealed partial class RedoEngine
{
    /// <summary>NewPage (logrecords.md 4.2): pre-initialized page (redo.md 3.5).</summary>
    private void ApplyNewPage(LogRecord rec)
    {
        var newPage = new LrNewPage(rec.Data);
        if (!CheckDbid(rec, newPage.Dbid))
        {
            return;
        }

        uint pgno = newPage.Pgno;
        uint objid = newPage.Objid;
        long a = newPage.DbtimeAfter;
        var pg = _overlay.Get(_db, pgno);
        if (a <= pg.Dbtime)
        {
            NoteSkipped(LrType.NewPage);
            return;
        }

        pg.Nodes.Clear();
        pg.ExternalHeader = Array.Empty<byte>();
        pg.CtagReserved = 1;
        pg.ObjidFdp = objid;
        pg.Flags = PageFlags.PreInit; // fPagePreInit (redo.md 3.5)
        pg.Opaque = false; // the page is initialized from the record: its content is fully known again (a reused space-tree page)
        pg.PgnoPrev = 0;
        pg.PgnoNext = 0;
        pg.Dbtime = a;
        pg.Touch();
        ReplayStats.Inc(_stats.Applied, LrType.NewPage);
    }

    /// <summary>
    /// ConvertFDP2 (type 58, LRCONVERTFDP): root page of the FDP (pgnoFDP) takes the record dbtime if it is behind
    /// (logredo.cxx FLGNeedRedoCheckDbtimeBefore); the OE and AE space roots are created empty with objid and the
    /// record dbtime (ErrLGRIAccessNewPage). Space-map content is not reproduced.
    /// </summary>
    private void ApplyConvertFDP2(LogRecord rec)
    {
        LrConvertFdpObsolete convert = new LrConvertFdp(rec.Data).Convert;
        if (!CheckDbid(rec, convert.Page.Dbid))
        {
            return;
        }

        uint pgnoFdp = convert.Page.Pgno;
        long a = convert.Page.Dbtime;
        long b = convert.Page.DbtimeBefore;
        uint objid = convert.ObjidFdp;
        uint pgnoOe = convert.PgnoOe;
        uint pgnoAe = convert.PgnoAe;

        var root = _overlay.Get(_db, pgnoFdp);
        if (a > root.Dbtime)
        {
            if (root.Dbtime != b)
            {
                throw new EseCorruptException($"redo ConvertFDP2 at {rec.Pos}: root {pgnoFdp} dbtime {unchecked((ulong)root.Dbtime)} != dbtimeBefore {unchecked((ulong)b)}");
            }

            root.Dbtime = a;
            // SPIConvertUpdateFDP (space.cxx 3736): the root's external header becomes the multiple-extent SPACE_HEADER built
            // from the record (logredo.cxx 6800-6835): cpgPrimary, pgnoFDPParent, non-unique when the LR flag says so,
            // pgnoOE = pgnoSecondaryFirst. The root page's own flags are unchanged.
            root.ExternalHeader = SpaceHeader(convert.CpgPrimary, convert.PgnoFdpParent,
                multiple: true, unique: convert.Page.Flags.HasFlag(LrPageFlags.Unique), convert.PgnoSecondaryFirst);
            root.Touch();
        }
        else
        {
            NoteSkipped(LrType.ConvertFDP2);
        }

        foreach (uint pg in new[] { pgnoOe, pgnoAe })
        {
            var img = _overlay.Get(_db, pg);
            if (a <= img.Dbtime)
            {
                continue; // the disk image is already newer: complete, real content, stays a normal page
            }

            img.Opaque = true; // cleared by this record: the space-tree content is not reproduced
            img.Nodes.Clear();
            img.ExternalHeader = Array.Empty<byte>();
            img.CtagReserved = 1;
            img.ObjidFdp = objid;
            img.PgnoPrev = 0;
            img.PgnoNext = 0;
            img.Dbtime = a;
            img.Touch();
        }

        ReplayStats.Inc(_stats.Applied, LrType.ConvertFDP2);
    }

    /// <summary>
    /// CreateMultipleExtentFDP (type 24, <see cref="LrCreateMeFdp"/>). Root page as in CreateSingleExtentFDP; the OE and AE
    /// root pages are space-tree pages created empty (their content is not reproduced: Opaque).
    /// </summary>
    private void ApplyCreateMEFDP(LogRecord rec)
    {
        var create = new LrCreateMeFdp(rec.Data);
        if (!CheckDbid(rec, create.Page.Dbid))
        {
            return;
        }

        uint pgno = create.Page.Pgno;
        long a = create.Page.Dbtime;
        uint objid = create.ObjidFdp;
        uint pgnoOe = create.PgnoOe;
        uint pgnoAe = create.PgnoAe;
        PageFlags fPageFlags = create.PageFlags;
        var pg = _overlay.Get(_db, pgno);
        if (a > pg.Dbtime)
        {
            pg.Nodes.Clear();
            pg.ExternalHeader = SpaceHeader(create.CpgPrimary, create.PgnoFdpParent, multiple: true, unique: create.Page.Flags.HasFlag(LrPageFlags.Unique), pgnoOe); // ErrLGIRedoFDPPage ME: SPIInitPgnoFDP
            pg.CtagReserved = 1;
            pg.ObjidFdp = objid;
            pg.Flags = fPageFlags | PageFlags.Root | PageFlags.Leaf | PageFlags.NewRecordFormat; // ConsumePreInitPage: flags | Root | Leaf (logredo.cxx 6624) | NewRecordFormat, PreInit cleared (cpage.cxx 2215)
            pg.Opaque = false; // the root is initialized from the record (a reused space-tree page)
            pg.PgnoPrev = 0;
            pg.PgnoNext = 0;
            pg.Dbtime = a;
            pg.Touch();
        }
        else
        {
            NoteSkipped(LrType.CreateMultipleExtentFDP);
        }

        foreach (uint p in new[] { pgnoOe, pgnoAe })
        {
            var img = _overlay.Get(_db, p);
            if (a > img.Dbtime)
            {
                img.Opaque = true; // cleared here, content not reproduced (a newer disk image is complete and stays real)
                img.Nodes.Clear();
                img.ExternalHeader = Array.Empty<byte>();
                img.CtagReserved = 1;
                img.ObjidFdp = objid;
                img.PgnoPrev = 0;
                img.PgnoNext = 0;
                img.Dbtime = a;
                img.Touch();
            }
        }

        ReplayStats.Inc(_stats.Applied, LrType.CreateMultipleExtentFDP);
    }

    /// <summary>
    /// CreateSingleExtentFDP (type 25, <see cref="LrCreateSeFdp"/>).
    /// Source: logredo.cxx ErrLGIRedoFDPPage (redo only when the page dbtime is below the record's; ErrSPICreateSingle
    /// sets objid and page flags on an empty root; the page then takes the record dbtime). Space-map external header
    /// content is not reproduced (not logical row content).
    /// </summary>
    private void ApplyCreateSEFDP(LogRecord rec)
    {
        var create = new LrCreateSeFdp(rec.Data);
        if (!CheckDbid(rec, create.Page.Dbid))
        {
            return;
        }

        uint pgno = create.Page.Pgno;
        long a = create.Page.Dbtime;
        uint objid = create.ObjidFdp;
        PageFlags fPageFlags = create.PageFlags;
        var pg = _overlay.Get(_db, pgno);
        if (a <= pg.Dbtime)
        {
            NoteSkipped(LrType.CreateSingleExtentFDP);
            return;
        }

        pg.Nodes.Clear();
        // ErrSPICreateSingle (space.cxx 3200-3280): single-extent header, pages 1..cpgPrimary-1 available (all bits when the
        // primary extent is larger than cpgSmallSpaceAvailMost = 32).
        // A count outside 0..32 (a negative one included: CPG is signed) sets every bit, as before the field was read signed.
        int cpgPrimary = create.CpgPrimary;
        uint avail = cpgPrimary is < 0 or > 32 ? 0xFFFFFFFFu : (cpgPrimary == 0 ? 0u : (uint)((1UL << (cpgPrimary - 1)) - 1));
        pg.ExternalHeader = SpaceHeader(cpgPrimary, create.PgnoFdpParent, multiple: false, unique: create.Page.Flags.HasFlag(LrPageFlags.Unique), avail);
        pg.CtagReserved = 1;
        pg.ObjidFdp = objid;
        pg.Flags = fPageFlags | PageFlags.Root | PageFlags.Leaf | PageFlags.NewRecordFormat; // ConsumePreInitPage: flags | Root | Leaf (logredo.cxx 6624) | NewRecordFormat, PreInit cleared (cpage.cxx 2215)
        pg.Opaque = false; // the root is initialized from the record (a reused space-tree page)
        pg.PgnoPrev = 0;
        pg.PgnoNext = 0;
        pg.Dbtime = a;
        pg.Touch();
        ReplayStats.Inc(_stats.Applied, LrType.CreateSingleExtentFDP);
    }

    /// <summary>
    /// The 16-byte SPACE_HEADER (space.hxx 32-65): cpgPrimary, pgnoParent, flags (fSPHMultipleExtent, fSPHNonUnique; space.hxx:26-27),
    /// and rgbitAvail (single extent) or pgnoOE (multiple extent). This is a root page's tag 0.
    /// </summary>
    private static byte[] SpaceHeader(int cpgPrimary, uint pgnoParent, bool multiple, bool unique, uint rgbitOrPgnoOe)
    {
        var b = new byte[16];
        BinaryPrimitives.WriteInt32LittleEndian(b.AsSpan(0), cpgPrimary);
        BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(4), pgnoParent);
        b[8] = (byte)((multiple ? SpaceHeaderFlags.MultipleExtent : 0) | (unique ? 0 : SpaceHeaderFlags.NonUnique));
        BinaryPrimitives.WriteUInt32LittleEndian(b.AsSpan(12), rgbitOrPgnoOe);
        return b;
    }
}
