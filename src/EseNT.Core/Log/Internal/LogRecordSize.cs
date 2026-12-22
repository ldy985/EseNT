using System.Buffers.Binary;
using EseNT.Core.Enums;
using EseNT.Core.Exceptions;
using EseNT.Core.Log.Records;

namespace EseNT.Core.Log.Internal;

/// <summary>
/// Record length (CbLGSizeOfRec). Fixed table from logrecords.md 3.1 (cb column; lrtyp 42 uses the binary value 22) and the
/// variable rules of logrecords.md 7.
/// </summary>
internal static class LogRecordSize
{
    /// <summary>lrtypMax (logapi.hxx:272): the first value that is not a record type.</summary>
    private const byte LrTypeMax = 102;

    /// <summary>cbMask of LRREPLACE (logapi.hxx:715): the size bits of the cb field.</summary>
    private const int LrCbMask = 0x7FFF;

    /// <summary>Fixed record sizes per lrtyp (0 = variable). logrecords.md 3.1, 102 entries (lrtypMax, logapi.hxx:272).</summary>
    private static readonly ushort[] FixedCb = BuildTable();

    private static ushort[] BuildTable()
    {
        var t = new ushort[(int)LrTypeMax];
        void S(LrType type, int size) => t[(int)type] = (ushort)size;
        S(LrType.NOP, 1);
        S(LrType.Init, 568);
        S(LrType.Term, 18); S(LrType.MS, 9); S(LrType.End, 1); S(LrType.Begin, 4); S(LrType.Commit, 4); S(LrType.Rollback, 4);
        S(LrType.Begin0, 8); S(LrType.Commit0, 8); S(LrType.Refresh, 7);
        S(LrType.MacroBegin, 11); S(LrType.MacroCommit, 11); S(LrType.MacroAbort, 11);
        S(LrType.RecoveryUndo, 1); S(LrType.RecoveryQuit, 18); S(LrType.JetOp, 4); S(LrType.ShutDownMark, 1);
        S(LrType.CreateMultipleExtentFDP, 56); S(LrType.CreateSingleExtentFDP, 48); S(LrType.FlagDelete, 44); S(LrType.Delete, 44);
        S(LrType.Checksum, 22);
        S(LrType.Init2, 576); S(LrType.Term2, 26); S(LrType.RecoveryUndo2, 9); S(LrType.RecoveryQuit2, 26); S(LrType.BeginDT, 8);
        S(LrType.ForceWriteLog, 3); S(LrType.ConvertFDP2, 68); S(LrType.PagePatchRequest, 46);
        S(LrType.ShrinkDB, 10); S(LrType.CreateDBFinish, 4); S(LrType.RecoveryQuitKeepAttachments, 26); S(LrType.TrimDB, 10);
        S(LrType.SetDbVersion, 14); S(LrType.Delta64, 0); S(LrType.ShrinkDB2, 10); S(LrType.NewPage, 20); S(LrType.RootPageMove, 16);
        S(LrType.SignalAttachDb, 2); S(LrType.ScanCheck2, 27); S(LrType.ShrinkDB3, 18); S(LrType.ExtentFreed, 11); S(LrType.ExtentFreed2, 19);
        return t;
    }

    /// <summary>Total length of the record starting at <paramref name="r"/>[0]. Throws when no rule applies.</summary>
    public static int Size(ReadOnlySpan<byte> r)
    {
        var t = (LrType)r[0];
        if ((byte)t >= LrTypeMax)
        {
            throw new EseCorruptException($"log record type {(byte)t} out of range");
        }

        int fixedSize = FixedCb[(byte)t];
        if (fixedSize != 0)
        {
            return fixedSize;
        }

        int fixedPart = FixedPart(t);
        if (fixedPart == 0)
        {
            throw new EseCorruptException($"log record type {(byte)t}: no size rule (logrecords.md 4.1)");
        }

        return unchecked(fixedPart + t switch
        {
            LrType.CreateDB => U16(r, 40) + (((LrCreateDbFlags)r[42]).HasFlag(LrCreateDbFlags.VersionInfo) ? 4 : 0),
            LrType.AttachDB => U16(r, 72),
            LrType.DetachDB => U16(r, 4),
            LrType.FullBackup or LrType.IncBackup or LrType.ExtRestore or LrType.ExtRestore2 => U16(r, 1),
            LrType.Trace or LrType.ForceLogRollover => U16(r, 3),
            LrType.Split => U16(r, 96) + U16(r, 98) + U16(r, 100),
            LrType.Split2 => U16(r, 96) + U16(r, 98) + U16(r, 100) + (int)U32(r, 106),
            LrType.Merge => U16(r, 86),
            LrType.Merge2 => U16(r, 86) + (int)U32(r, 92),
            LrType.Insert => U16(r, 44) + U16(r, 46) + U16(r, 48),
            LrType.FlagInsert => U16(r, 44) + U16(r, 46),
            LrType.FlagInsertAndReplaceData => U16(r, 44) + U16(r, 46),
            LrType.Replace or LrType.ReplaceD => U16(r, 44) & LrCbMask,
            LrType.UndoInfo => U16(r, 44) + U16(r, 46) + U16(r, 54),
            LrType.Delta => U16(r, 44) + U16(r, 46),
            LrType.Delta64 => U16(r, 44) + U16(r, 46),
            LrType.SetExternalHeader => U16(r, 44),
            LrType.Undo => U16(r, 44) + U16(r, 46),
            LrType.EmptyTree => U16(r, 44),
            LrType.PrepCommit => (int)U32(r, 3),
            LrType.Backup2 => U16(r, 33),
            LrType.Scrub => U16(r, 52),
            LrType.PageMove => (int)U32(r, 88) + (int)U32(r, 92),
            _ => (int)U32(r, 1), // LRIGNORED family: m_cb
        });
    }

    /// <summary>
    /// Length of the fixed part of a record of this type (the sizeof of its structure); a record is never shorter. 0 when
    /// the type has no size rule.
    /// </summary>
    public static int FixedPart(LrType t)
    {
        if ((byte)t >= LrTypeMax)
        {
            return 0;
        }

        int fixedSize = FixedCb[(byte)t];
        if (fixedSize != 0)
        {
            return fixedSize;
        }

        return t switch
        {
            LrType.CreateDB => LrCreateDb.Size,
            LrType.AttachDB => LrAttachDb.Size,
            LrType.DetachDB => LrDetachDb.Size,
            LrType.FullBackup or LrType.IncBackup or LrType.ExtRestore or LrType.ExtRestore2 => 3,
            LrType.Trace or LrType.ForceLogRollover => 5,
            LrType.Split => LrSplit.Size,
            LrType.Split2 => LrSplitNew.Size,
            LrType.Merge => LrMerge.Size,
            LrType.Merge2 => LrMergeNew.Size,
            LrType.Insert => LrInsert.Size,
            LrType.FlagInsert => LrFlagInsert.Size,
            LrType.FlagInsertAndReplaceData => LrFlagInsertAndReplaceData.Size,
            LrType.Replace or LrType.ReplaceD => LrReplace.Size,
            LrType.UndoInfo => LrUndoInfo.Size,
            LrType.Delta => LrDelta32.Size,
            LrType.Delta64 => LrDelta64.Size,
            LrType.SetExternalHeader => LrSetExternalHeader.Size,
            LrType.Undo => LrUndo.Size,
            LrType.EmptyTree => LrEmptyTree.Size,
            LrType.PrepCommit => 7,
            LrType.Backup2 => 35,
            LrType.Scrub => 54,
            LrType.PageMove => 96,
            >= LrType.MacroInfo and <= LrType.Fragment or >= LrType.Ignored10 and <= LrType.Ignored19 => 5, // LRIGNORED
            _ => 0,
        };
    }

    private static int U16(ReadOnlySpan<byte> r, int off) => BinaryPrimitives.ReadUInt16LittleEndian(r[off..]);

    private static uint U32(ReadOnlySpan<byte> r, int off) => BinaryPrimitives.ReadUInt32LittleEndian(r[off..]);
}