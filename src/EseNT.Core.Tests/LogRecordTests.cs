using EseNT.Core.Enums;
using EseNT.Core.Headers;
using EseNT.Core.Log;
using EseNT.Core.Log.Internal;
using EseNT.Core.Log.Records;
using EseNT.Core.Storage;

namespace EseNT.Core.Tests;

/// <summary>
/// The log record structures on every record of the log sets of dirty, engine-written databases: the length a structure
/// computes from its own fields is the record's length, and its fields hold what the engine's rules require.
/// </summary>
public class LogRecordTests
{
    public static TheoryData<string> DirtyDatabases() => new()
    {
        "review_replay_rand3_p8192", "review_replay_merge6_p4096", "review_replay_flaginsert_p4096", "review_replay_rand4_dupundo_p4096",
    };

    [Theory]
    [MemberData(nameof(DirtyDatabases))]
    public void EveryRecord_DecodesToItsOwnLength(string database)
    {
        var seen = new SortedDictionary<LrType, int>();
        ReadRecords(database, (record, signDb, signLog) =>
        {
            ReadOnlySpan<byte> d = record.Data;
            LrType type = record.Type;
            seen[type] = seen.GetValueOrDefault(type) + 1;
            long expected = d.Length;
            switch (type)
            {
                case LrType.Insert:
                {
                    var r = new LrInsert(d);
                    Assert.Equal(expected, r.Length);
                    Assert.Equal(r.KeyLength, r.KeyToArray().Length);
                    Assert.Equal(r.CbData, r.Data.Length);
                    Node(r.Node, type);
                    break;
                }

                case LrType.FlagInsert:
                {
                    var r = new LrFlagInsert(d);
                    Assert.Equal(expected, r.Length);
                    Assert.Equal(r.CbKey, r.Key.Length);
                    Node(r.Node, type);
                    break;
                }

                case LrType.FlagInsertAndReplaceData:
                {
                    var r = new LrFlagInsertAndReplaceData(d);
                    Assert.Equal(expected, r.Length);
                    Assert.Equal(r.CbData, r.Data.Length);
                    Node(r.Node, type);
                    break;
                }

                case LrType.Replace:
                case LrType.ReplaceD:
                {
                    var r = new LrReplace(d);
                    Assert.Equal(expected, r.Length);
                    Assert.Equal(r.Cb, r.Data.Length);
                    if (type == LrType.Replace)
                    {
                        // A full after image is the new data; only a diff stream may use the DIFFHDR2 bit.
                        Assert.Equal(r.CbNewData, r.Cb);
                        Assert.Equal((LrReplaceFlags)0, r.Flags);
                    }

                    Node(r.Node, type);
                    break;
                }

                case LrType.FlagDelete:
                case LrType.Delete:
                    Assert.Equal(LrNode.Size, d.Length);
                    Node(new LrNode(d), type);
                    break;

                case LrType.UndoInfo:
                {
                    var r = new LrUndoInfo(d);
                    Assert.Equal(expected, r.Length);
                    Assert.True(Enum.IsDefined(r.Oper), $"UndoInfo oper {(ushort)r.Oper}");
                    Assert.Equal(r.CbData, r.Data.Length);

                    // ErrLGUndoInfo (logapi.cxx 1832-1861) writes dbtimeNil to both dbtime fields and sets no flag but
                    // Unique and SystemTask.
                    Assert.Equal(-1L, r.Node.Page.Dbtime);
                    Assert.Equal(-1L, r.Node.Page.DbtimeBefore);
                    Assert.Equal((LrPageFlags)0, r.Node.Page.Flags & ~(LrPageFlags.Unique | LrPageFlags.SystemTask));
                    Assert.Equal(type, r.Node.Page.Lrtyp);
                    Assert.NotEqual(0u, r.Node.Page.Pgno);
                    Assert.NotEqual(0u, r.Node.ObjidFdp);
                    break;
                }

                case LrType.Undo:
                {
                    var r = new LrUndo(d);
                    Assert.Equal(expected, r.Length);
                    Assert.True(Enum.IsDefined(r.Oper), $"Undo oper {(ushort)r.Oper}");
                    Assert.InRange((int)r.Level, 1, 7);
                    Node(r.Node, type);
                    break;
                }

                case LrType.Delta:
                {
                    var r = new LrDelta32(d);
                    Assert.Equal(expected, r.Length);
                    Assert.Equal(r.CbBookmarkKey, r.BookmarkKey.Length);
                    Node(r.Node, type);
                    break;
                }

                case LrType.Delta64:
                {
                    var r = new LrDelta64(d);
                    Assert.Equal(expected, r.Length);
                    Node(r.Node, type);
                    break;
                }

                case LrType.SetExternalHeader:
                {
                    var r = new LrSetExternalHeader(d);
                    Assert.Equal(expected, r.Length);
                    Node(r.Node, type);
                    break;
                }

                case LrType.EmptyTree:
                {
                    var r = new LrEmptyTree(d);
                    Assert.Equal(expected, r.Length);
                    Assert.Equal(0, r.CbEmptyPageList % EmptyPage.Size);
                    for (int i = 0; i < r.Count; i++)
                    {
                        Assert.NotEqual(0u, r.GetPage(i).Pgno);
                    }

                    Node(r.Node, type);
                    break;
                }

                case LrType.Split2:
                {
                    var r = new LrSplitNew(d);
                    Assert.Equal(expected, r.Length);
                    LrSplit s = r.Split;
                    Assert.True(Enum.IsDefined(s.SplitType), $"splittype {(byte)s.SplitType}");
                    Assert.True(Enum.IsDefined(s.SplitOper), $"splitoper {(byte)s.SplitOper}");
                    Assert.Equal(s.CbKeyParent, r.KeyParent.Length);
                    Assert.Equal(s.CbPrefixSplitOld, r.PrefixSplitOld.Length);
                    Assert.Equal(s.CbPrefixSplitNew, r.PrefixSplitNew.Length);
                    Assert.Equal(r.CbPageBeforeImage, (uint)r.PageBeforeImage.Length);
                    Assert.Equal((PreimageFlags)0, r.Flags & ~(PreimageFlags.Dehydrated | PreimageFlags.Xpress));
                    if (s.PgnoNew != 0)
                    {
                        // A level that splits: both pages belong to the same tree, and the split point is inside the page.
                        Assert.NotEqual(s.Page.Pgno, s.PgnoNew);
                        Assert.True(s.IlineSplit <= s.Clines, "ilineSplit beyond clines");
                        Assert.True(s.IlineOper <= s.Clines, "ilineOper beyond clines");
                    }

                    Page(s.Page, type);
                    break;
                }

                case LrType.Merge2:
                {
                    var r = new LrMergeNew(d);
                    Assert.Equal(expected, r.Length);
                    Assert.True(Enum.IsDefined(r.Merge.MergeType), $"mergetype {(byte)r.Merge.MergeType}");
                    Assert.Equal(r.Merge.CbKeyParentSep, r.KeyParentSep.Length);
                    Assert.Equal(r.CbPageBeforeImage, (uint)r.PageBeforeImage.Length);
                    Assert.True(r.Merge.CbSizeTotal <= r.Merge.CbSizeMaxTotal, "cbSizeTotal above cbSizeMaxTotal");
                    Page(r.Merge.Page, type);
                    break;
                }

                case LrType.NewPage:
                {
                    var r = new LrNewPage(d);
                    Assert.Equal(LrNewPage.Size, d.Length);
                    Assert.Equal(type, r.Lrtyp);
                    Assert.NotEqual(0u, r.Pgno);
                    Assert.NotEqual(0u, r.Objid);
                    Assert.True(r.DbtimeAfter > 0);
                    break;
                }

                case LrType.CreateSingleExtentFDP:
                {
                    var r = new LrCreateSeFdp(d);
                    Assert.Equal(LrCreateSeFdp.Size, d.Length);
                    Assert.True(r.CpgPrimary >= 1, $"cpgPrimary {r.CpgPrimary}");
                    Assert.NotEqual(0u, r.ObjidFdp);
                    Assert.NotEqual(0u, r.PgnoFdpParent);
                    Page(r.Page, type);
                    break;
                }

                case LrType.CreateMultipleExtentFDP:
                {
                    var r = new LrCreateMeFdp(d);
                    Assert.Equal(LrCreateMeFdp.Size, d.Length);
                    Assert.True(r.CpgPrimary >= 1, $"cpgPrimary {r.CpgPrimary}");
                    Assert.Equal(r.PgnoOe + 1, r.PgnoAe);
                    Page(r.Page, type);
                    break;
                }

                case LrType.ConvertFDP2:
                {
                    var r = new LrConvertFdp(d);
                    Assert.Equal(LrConvertFdp.Size, d.Length);
                    Assert.True(r.Convert.CpgPrimary >= 1, $"cpgPrimary {r.Convert.CpgPrimary}");
                    Assert.True(r.Convert.CpgSecondary >= 1, $"cpgSecondary {r.Convert.CpgSecondary}");
                    Assert.Equal(r.Convert.PgnoSecondaryFirst, r.Convert.PgnoOe);
                    Page(r.Convert.Page, type);
                    break;
                }

                case LrType.Begin:
                case LrType.Begin0:
                case LrType.BeginDT:
                {
                    var r = new LrBegin(d);
                    Assert.Equal(type, r.Trx.Lrtyp);
                    Assert.True(r.ClevelsToBegin >= 1, "Begin of no level");
                    Assert.InRange(r.LevelBeginFrom + r.ClevelsToBegin, 1, 7);
                    break;
                }

                case LrType.Commit:
                case LrType.Commit0:
                    Assert.InRange((int)new LrCommit(d).LevelCommitTo, 0, 6);
                    break;

                case LrType.Rollback:
                    Assert.Equal(LrRollback.Size, d.Length);
                    Assert.InRange((int)new LrRollback(d).LevelRollback, 1, 7);
                    break;

                case LrType.MacroBegin:
                case LrType.MacroCommit:
                case LrType.MacroAbort:
                    Assert.Equal(LrMacro.Size, d.Length);
                    Assert.True(new LrMacro(d).Dbtime > 0);
                    break;

                case LrType.CreateDB:
                {
                    var r = new LrCreateDb(d);
                    Assert.Equal(expected, r.Length);
                    Assert.Equal(r.CbPath, r.Path.Length);
                    Assert.Equal(type, r.Lrtyp);
                    break;
                }

                case LrType.AttachDB:
                {
                    var r = new LrAttachDb(d);
                    Assert.Equal(expected, r.Length);
                    Assert.Equal(r.CbPath, r.Path.Length);

                    // The log set of a fixture belongs to its one database.
                    Assert.Equal(signDb, r.SignDb);
                    Assert.Equal(signLog, r.SignLog);
                    Assert.Equal(LrAttachDbFlags.None, r.Flags & ~(LrAttachDbFlags.UnicodeNames | LrAttachDbFlags.SparseEnabledFile));
                    break;
                }

                case LrType.DetachDB:
                {
                    var r = new LrDetachDb(d);
                    Assert.Equal(expected, r.Length);
                    break;
                }

                default:
                    break;
            }

            // Whatever the type, the size rule gives the record's length and a fixed part that fits in it.
            Assert.Equal(d.Length, LogRecordSize.Size(d));
            Assert.InRange(LogRecordSize.FixedPart(type), 1, d.Length);
        });

        Assert.Contains(LrType.Insert, seen.Keys);
        Assert.Contains(LrType.Begin0, seen.Keys);
        Assert.Contains(LrType.Commit0, seen.Keys);
    }

    /// <summary>The record types the fixtures hold; a type that is absent has an untested structure.</summary>
    [Fact]
    public void Fixtures_HoldTheseRecordTypes()
    {
        var seen = new SortedSet<LrType>();
        foreach (string database in DirtyDatabases())
        {
            ReadRecords(database, (record, _, _) => seen.Add(record.Type));
        }

        LrType[] decoded =
        [
            LrType.Begin, LrType.Commit, LrType.Rollback, LrType.Begin0, LrType.Commit0, LrType.Refresh, LrType.MacroBegin,
            LrType.MacroCommit, LrType.MacroAbort, LrType.CreateDB, LrType.AttachDB, LrType.DetachDB,
            LrType.CreateMultipleExtentFDP, LrType.CreateSingleExtentFDP, LrType.Insert, LrType.FlagInsert,
            LrType.FlagInsertAndReplaceData, LrType.FlagDelete, LrType.Replace, LrType.ReplaceD, LrType.Delete, LrType.UndoInfo,
            LrType.Delta, LrType.SetExternalHeader, LrType.Undo, LrType.EmptyTree, LrType.BeginDT, LrType.ConvertFDP2,
            LrType.Split2, LrType.Merge2, LrType.Delta64, LrType.NewPage,
        ];

        // No fixture holds these: LrDetachDb and LrEmptyTree (with EmptyPage) are untested; the other three are read with
        // structures that other types exercise (LrTrx, LrMacro, LrBegin).
        LrType[] absent = [LrType.Refresh, LrType.MacroAbort, LrType.DetachDB, LrType.EmptyTree, LrType.BeginDT];
        Assert.Equal(absent, decoded.Except(seen).ToArray());
    }

    private static void Node(LrNode node, LrType type)
    {
        Assert.NotEqual(0u, node.ObjidFdp);
        Assert.NotEqual(0u, node.PgnoFdp);
        Page(node.Page, type);
    }

    private static void Page(LrPage page, LrType type)
    {
        Assert.Equal(type, page.Lrtyp);
        Assert.NotEqual(0u, page.Pgno);
        Assert.True(page.Dbtime > 0, "dbtime");

        // The page was at dbtimeBefore before the operation; the leaf operation of a split has dbtimeNil there.
        Assert.True(page.DbtimeBefore == -1 || page.DbtimeBefore < page.Dbtime, $"dbtimeBefore {page.DbtimeBefore} dbtime {page.Dbtime}");
        Assert.InRange((int)page.Level, 0, 7);
        Assert.Equal((LrPageFlags)0, page.Flags & ~(LrPageFlags.Versioned | LrPageFlags.Deleted | LrPageFlags.Unique | LrPageFlags.Space | LrPageFlags.ConcCI | LrPageFlags.SystemTask));
    }

    private static void ReadRecords(string database, Action<LogRecord, Signature, Signature> check)
    {
        string edb = TestData.Database(database);
        Assert.SkipUnless(File.Exists(edb), $"fixture {database} is absent");
        string folder = Path.GetDirectoryName(edb)!;
        using EseFile file = EseFile.FromPath(edb);
        DatabaseHeader header = DatabaseHeader.Read(file, allowDirty: true);
        string chk = Directory.GetFiles(folder, "*.chk").Single();
        LogStream log = LogStream.Open(folder, Path.GetFileNameWithoutExtension(chk), header.SignLog);
        int first = log.Generations.Keys.Min();
        int count = 0;
        foreach (LogRecord record in log.ReadFrom(new LgPos(first, 0, 0), header.LGenMaxRequired))
        {
            count++;
            check(record, header.SignDb, header.SignLog);
        }

        Assert.True(count > 100, $"{database}: only {count} records");
    }
}