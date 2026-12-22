# EseNT

Read-only reader for ESE (Extensible Storage Engine, esent.dll) database files, written from the specification in
`docs\spec\` (recovered from Microsoft's published ESE source and esent.dll 10.0.26100). Pure managed C#, BCL only, targets net11.0 and net10.0
(on net10.0 with a reference to Microsoft.Extensions.Logging.Abstractions, which net11.0 includes). Clean databases are read from their pages; dirty-shutdown
databases (dbstate 2) have their logs replayed in memory and uncommitted sessions undone. Nothing is ever written to the
database, its logs, or any sample file.

    dotnet add package ldy985.EseNT.Core --prerelease

This is a preview: the API may still change. License: MIT (`LICENSE`); `THIRD-PARTY-NOTICES.md` has the notice of the ESE
source. The package has its own short README (`src\EseNT.Core\README.md`).

## Layout

- `EseNT.slnx`, `global.json`, `Directory.Build.props` (settings shared by every project: net10.0 and net11.0, warnings as errors,
  analyzers, what a `.Tests` and a `.Testing` project get), `Directory.Packages.props` (package versions),
  `.github\` (CI build and default tests, release to nuget.org, dependabot).
- `src\EseNT.Core\` class library, one type per file:
  - root: `EseDatabase` (public API: `Open(context, options)`, `Open(path, options)`, `OpenWithReplay(...)`, `OpenClean` /
    `OpenRaw`, `ReadRows(table[, EseReadOptions])`, `TryFindTable`, `TryFindRow`, `TryFindRowByValues`, `FindRows`,
    `TryFindIndexFor`, `ReadIndex`, `MakeKey` / `TryMakeKey`, `VerifyAllPages()`, `Diagnostics`, `Options`), `EseReadOptions`,
    `EseOpenOptions`. `EseDatabase` is split by area: `EseDatabase.cs` (open, dispose), `.Pages.cs` (page reads and
    verification), `.Rows.cs` (tables, rows, indexes, keys), `.LongValues.cs`.
    A lookup that can find nothing is a `Try*` method with an `out` result.
  - `Enums\`: every enumeration and flag set of the library, whatever area it belongs to.
  - `Internal\` subfolders hold the non-public types of their area.
  - `Storage\`: file access only. `EseFile` (one read-only part: `FromStream`, `FromPath`, or a subclass), `EseContext`
    (database + checkpoint + log parts; `FromDatabasePath`; `Validate()`), `EseContextReport`, `EseChecksum`, `PageCache`.
    See "Usage" below.
  - `Headers\`: `DatabaseHeader` (DBFILEHDR, every field) with `Signature`, `LogTime`, `BkInfo` (the last three are
    shared with the log file header).
  - `Pages\`: `Page` with its `PageHeader` (PGHDR) or `PageHeader2` (PGHDR2), `Tag` (TAG), `Node` (a `ref struct`: key
    prefix, key suffix and data as spans into the page). `BTree\`: `BTreeCursor` (`Key` and `Data` as spans, valid until
    it moves).
  - `Records\`: the on-disk record. `RecordDecoder`, `RecordHeader` (RECHDR), `TagField` (TAGFLD), `LvRoot` (LVROOT /
    LVROOT2).
  - `Values\`: what a read hands back. `Row` (the materialised layer: it owns its key and values), `IndexEntry`, long
    values (`EseLongValue`, its stream), `EseDateTime`, `EseRawText`, `EseCompression` (into the caller's buffer, or a
    new array).

  A type named after an engine structure takes the raw bytes in its constructor, decodes every field there, keeps the
  engine's widths and signs (`ULONG` is `uint`, `USHORT` is `ushort`, `DBTIME` is `long`) and gives the offsets in its
  XML documentation. Only lookups stay lazy: a page's tags and nodes, the log's generations.
  - `Schema\`: `TableDef`, `ColumnDef`, `IndexDef`, the catalog reader and the column / index enums and flags.
  - `Keys\`: `EseKey` (index keys from values). `Sorting\`: `NlsSortTable` (SortDefault.nls) and `NlsSort` (one sort of it:
    builds Windows sort keys); its file structures are in `Sorting\Internal\`.
  - `Exceptions\`, `Diagnostics\` (`EseDiagnostics`: CorrectedPages, CatalogFromShadow, BackstopConversions; `EseLog`: the
    source-generated log messages).
  - `Log\`: log file stream (generations, ECC, fragments), `LogFileHeader` (LGFILEHDR), `Checkpoint` (CHECKPOINT),
    `DbmsParam`, `AttachInfo`, `LgPos`, checkpoint reader, `LogRecordTable` (the record classes). `Log\Records\`: one
    structure per log record layout (`LrPage`, `LrNode`, `LrInsert`, `LrSplitNew`, `LrMergeNew`, ... after `logapi.hxx`).
  - `Redo\`: `ReplayStats`; in `Redo\Internal\` the `RedoEngine`, split by record family (`RedoEngine.cs`: the record
    loop and sessions; `.Undo.cs`; `.Split.cs`: macros, split redo, preimage decode; `.Merge.cs`; `.Node.cs`: node
    operations; `.Space.cs`: new pages and space trees), and `PageImage` (page image of the replay overlay).
  - Every on-disk enumeration and flag set is an enum with the native underlying type and the engine source line in its doc
    comment.
- `src\EseNT.Cli\` console tool: dump, compare, pagediff and diagnostic commands. `Program` is split by command group
  (`Program.cs`: arguments; `.Dump.cs`, `.Streams.cs`, `.Compare.cs`, `.Replay.cs`, `.Log.cs`).
- `src\EseNT.Core.Tests\` the tests; `src\EseNT.Testing\` the shared test helpers (`TestData`: samples and dataset
  access; `Checks`: whole-database checks against engine dumps; `Fuzz`: the corruption run), referenced by every test
  project through `Directory.Build.props`. See "Tests".
- `src\EseNT.SampleGenerator\` console tool (Windows): makes the test data with esent.dll and LCMapStringEx. See "Tests".
- `samples\` the data of the default tests (21 MB), copied next to the test binaries as `Resources\`.
- `tools\` file-based C# apps: `Gates.cs` (the whole verification in one run).
- `docs\spec\` the format specification, one document per area; `docs\spec\UNVERIFIED.md` lists what no sample verifies.
- `docs\SPEC_GAPS.md` spec gaps and source lookups (Phase 1 and Phase 2 rules, untested paths).
- `docs\RESULTS.md` results per sample, negative controls, pagediff categories, record-type table.
- `docs\PLAN.md` where the project stands and what is open.

The specification cites the published ESE source as `ref\ese-src\...`, and tools and measurements as `verify\...` and
`review\...`. Those were folders of the research this project started as; they are not published. Where it says
`findings\...` it means `docs\spec\...`, and `reader\...` is this repository under its earlier names (`docs\RESULTS.md`
section 19).

## Usage

From files (the helper collects the checkpoint and log files next to the database):

    using var db = EseDatabase.Open(@"C:\copy\SRUDB.dat");
    foreach (TableDef table in db.UserTables)
        foreach (Row row in db.ReadRows(table)) { /* row.Values[i] belongs to row.Columns[i] (= table.Columns[i]) */ }

Reading is streaming (`LongValue.cs`). Rows are produced one at a time. A long value stored outside its record (in the
long-value tree) comes back as an `EseLongValue` handle and is not read until it is used; long values small enough to sit
inside the record are returned decoded like any other column:

    foreach (Row row in db.ReadRows(table))
        if (row.Values[i] is EseLongValue lv)
        {
            using Stream s = lv.OpenRead();        // read-only, seekable; holds one chunk; seeking skips chunks unread
            // or: lv.Size (root node only), lv.ToArray() (raw bytes), lv.GetValue() (byte[] / string / EseRawText)
        }

    // only some columns: Values holds exactly these, in this order; the others are not decoded, their long values not touched
    var some = new EseReadOptions { Columns = [table.Columns[0], table.Columns[3]] };
    // every long value decoded in the row (no handles), as before the streaming change
    foreach (Row row in db.ReadRows(table, EseReadOptions.Materialized)) { }

Lookup by key, index order and ranges (`Keys.cs`; key rules in `docs\spec\keys.md`):

    if (db.TryFindRowByValues(table, out Row row, 42)) { }          // primary key values, one per key segment
    if (db.TryFindRow(table, row.Key, out Row same)) { }            // or by key bytes (Row.Key, IndexEntry.Bookmark)

    if (!table.TryFindIndex("ixSmallBig", out IndexDef? ix)) { return; }
    byte[] k = EseKey.Make(table, ix, (short)7);                    // leading segment(s) of the index key
    foreach (Row r in db.ReadRows(table, new EseReadOptions { Index = ix, KeyPrefix = k })) { }   // rows with Small = 7, index order
    // StartKey = first key >= bytes; EndKey = inclusive upper bound; both also work in primary order (Index = null)
    foreach (IndexEntry e in db.ReadIndex(table, ix)) { }           // entries only: key + bookmark, no row fetch

**Keys on Unicode text columns need the Windows sorting weight table**, supplied by the caller: the engine's key for such
a value is a Windows sort key (LCMapStringEx), which the reader builds in managed code (`NlsSort`, no Windows call)
from `SortDefault.nls` (`%SystemRoot%\Globalization\Sorting\SortDefault.nls` of the system that wrote the index, or one
with the same NLS version):

    using var context = EseContext.FromDatabasePath(path);
    using (Stream nls = File.OpenRead(@"C:\Windows\Globalization\Sorting\SortDefault.nls")) context.AddSortTable(nls);
    using var db = EseDatabase.Open(context);                       // or: db.SortTable = NlsSortTable.FromPath(nlsPath)
    byte[] k = db.MakeKey(table, table.FindIndex("ixName")!, "Résumé");   // EseKey.Make(db.SortTable, table, index, values)
    string? why = EseKey.Obstacle(table, index, db.SortTable);      // null when keys of the index can be built

Without a table, with one of another NLS version than the index records (`IndexDef.NlsVersion`), or when the table lacks
the index's sort id (`IndexDef.SortId`), `MakeKey` throws `EseUnsupportedException` instead of returning a key that could
silently miss rows; such an index can still be walked in its order (`Index = ix`, `ReadIndex`). The index's locale and
flags come from the catalog (`IndexDef.LocaleName`, `LCMapFlags`). Every other column type needs no table (integers,
floats, DateTime, GUID, Bit, binary, code-page text); tuple indexes are not supported. `NlsSort.GetSortKey` is also
usable on its own (the bytes LCMapStringEx returns for a sort id and flags).

Rows by a column value, without choosing an index or building a key:

    foreach (Row r in db.FindRows(table, "Name", "Résumé")) { }     // rows whose Name is exactly this text
    foreach (Row r in db.FindRows(table, "Parent", null)) { }       // rows where the column is NULL
    foreach (Row r in db.FindRows(table, "Name", "résumé", exact: false)) { }   // as the index compares (case etc.); needs an index
    bool indexed = table.TryFindColumn("Name", out ColumnDef? name)
        && db.TryFindIndexFor(table, name, out IndexDef? used);                   // the index FindRows would use; false: a scan

`FindRows` uses an index that starts with the column when there is a usable one (not a tuple or conditional index, not one
that leaves out rows with NULLs where that could hide a match, and for Unicode text only with the sorting weight table),
else it reads every row and compares. The value may be of any type key building converts to the column's type. Either way the result is the same: the rows whose stored value is equal (any value of
a multi-valued column), each once. Equal means the same stored value: text by its characters, binary by its bytes, floats
by their bits (0.0 and -0.0 are different values, a NaN equals the same NaN). `null` finds the rows without a value, in a
multi-valued column too. A character that a code page 1252 column cannot hold is an `ArgumentException`, not a search for a
similar one.

Typed access on a row (names are case-insensitive):

    string? name = row.GetString("Name");      int? n = row.GetInt32("Count");     DateTime? t = row.GetDateTime("When");
    long big = row.Get<long>("Big")!;          byte[]? b = row.GetBytes("Blob");   using Stream? s = row.OpenStream("Blob");
    object? raw = row["Name"];                 bool isNull = row.IsNull("Name");   var all = row.GetValues("MultiValued");

`Get<T>` reads a deferred long value when needed, converts between numeric types with a range check, and throws
`InvalidCastException` instead of converting with loss (NULL into a non-nullable T, `EseRawText` into a string, several values
into one).

A handle is valid while its database is open. Errors in a long value (missing root or chunk, bad chunk key, encrypted value)
surface as `EseException` when the handle is used, not while the rows are enumerated.

From streams (nothing in the library touches the file system on this path):

    using var context = new EseContext(databaseStream, "test.edb")
        .AddCheckpoint(chkStream, "edb.chk")
        .AddLog(log1, "edb00012.log")
        .AddLog(log2, "edb.log");
    EseContextReport report = context.Validate();      // header, NeedsReplay, generations present / missing, Problems
    if (!report.IsValid) { /* report.Problems says why */ }
    using var db = EseDatabase.Open(context, new EseOpenOptions { Recovery = EseRecoveryMode.Replay });

- Streams must be readable and seekable. Reads are positional and serialized per stream; short reads are handled. Pass
  `leaveOpen: true` to keep ownership of a stream. The context is owned by the caller and must outlive the database;
  `EseDatabase.Open(context, leaveOpen: false)` hands it over instead (disposed with the database, or when the open fails).
- A log's generation is taken from its header, never from its name. Names are used for messages and, as in the engine, to group a
  log set by base name: the first three characters, followed by nothing, 5 or 8 hex digits ("edb" for edb.log, edb0001A.log,
  edb0010001A.log, edb.chk; `.jtx` / `.jcp` are accepted too). A directory in a name is
  dropped. An unnamed part matches any set, so with unnamed parts only the log signature in each header decides.
- Checkpoint and log parts are only needed for a database that was not shut down cleanly. Without a usable checkpoint, replay
  starts at the lowest generation present, as the engine does.
- `EseRecoveryMode`: `Replay` (default: what the engine would recover), `RequireClean` (refuse a dirty database), `None` (pages as
  on disk; not consistent for a dirty database), `RedoOnly` (diagnostic: uncommitted changes kept).
- Integer types follow the engine: page numbers, object ids, column ids and the page size are `uint`, dbtime is `long`, log
  generation is `int`, log sector and offset are `ushort`. Lengths and indexes of managed buffers stay `int`.

`EseNT.Cli --streams ...` runs any dump or the regression through hand-built contexts over non-file streams that return at most 1000
bytes per read; its dumps are identical to the path-based run.

## Tests

    dotnet test --project src\EseNT.Core.Tests -c Release        # on net10.0 and net11.0; -f net11.0 for one of them

`EseNT.Core.Tests` (xUnit v3 on Microsoft.Testing.Platform) runs in-process on the data in the `samples` folder (21 MB,
copied next to the test binaries as `Resources`) and takes about ten seconds. Every expectation in
`samples` comes from esent.dll or from Windows, never from the reader:

- `Databases\<case>\`: ten small engine-written databases with the engine's own dump (`expected.json`): 4 KiB and 16 KiB
  pages, no primary key, deleted columns, the edge-case set, and five dirty databases with their logs (flag-insert redo, emptied trees,
  random operations with undo, splits and merges, 8 KiB pages). `enginekeys` has
  every key column type and index kind.
- `Databases\Patches.json`: the 25 negative controls and format versions as byte patches (1 to 8 bytes) of the two
  `review_values` databases, each with the sample's `regress.json` (what the engine did with the changed file).
- `Nls\SortKeys.json`: 17,649 sort keys LCMapStringEx returned for 53 locale and flag sets (strings chosen per part of
  the algorithm, plus seeded random ones). The weight table they need, `SortDefault.nls`, is a file of Windows and not in
  the repository: the tests read the one of the running system. Where that is missing or has another NLS version than the
  keys (6.5.2), the tests that need it are skipped, and the sweeps fail.
- `Compression\Compressed.json`: eight stored values as esent.dll wrote them in the samples (7-bit ASCII, 7-bit Unicode,
  XPRESS, LZ4) with their plain bytes. They were collected once from the reader while it read the samples; the rows they
  belong to equal the engine's dump.

`EseNT.SampleGenerator` makes this data on Windows, without any code of the reader:

    dotnet run --project src\EseNT.SampleGenerator -c Release -- sortkeys samples\Nls\SortKeys.json
    dotnet run --project src\EseNT.SampleGenerator -c Release -- databases <new folder>\out [part of a name]

The first gives the same file on a Windows with the same NLS version. The second makes the full sample set (48 databases
and the 25 damaged copies, about 3 minutes); the databases in `samples` are a selection of it. Every run gives databases
with the same rows but other time stamps, signatures and page contents, so `Patches.json` fits only the two
`review_values` databases that are in `samples`: do not replace those. Existing folders are never overwritten. A sweep that
fails on one set and passes on another is a finding, not noise: keep that set.

Test classes, one per type or area: `EseChecksumTests`, `EseCompressionTests`,
`PageTests`, `EseFileTests` (with `DatabaseHeader.Read`), `EseDatabaseOpenTests`, `SortKeyTests`, `ValueTests`, `ApiTests`
(keys, lookups, long values), `PatchedDatabaseTests`, and `DatabaseTests` (whole databases: the dump against the engine
dump in three read modes; projection, keys and `FindRows` per database), `LogRecordTests`, `SpanReadTests`. The
whole-database check code is in `EseNT.Testing` (`Checks.cs`, `Fuzz.cs`).

The full sweeps are explicit tests, run on request. `SortKeySweepTests` compares about 50 million managed sort keys with
the running Windows (165 locale and flag sets) and reads damaged weight tables; it needs no data. `SweepTests` reads a
dataset folder, which the environment variable `ESENT_DATASET` names; without it these tests are skipped.

| In the dataset | Data | Tests |
|---|---|---|
| `out` | the full sample set, from `EseNT.SampleGenerator` | dump against the engine dump (three read modes), projection / keys / `FindRows`, fuzz |
| `real` | copies of real databases, `<name>\pristine\test.edb` | projection / keys / `FindRows`; names and counts only are reported |
| `golden.sums` | hashes recorded over exactly this `out` and `real` | every output of the reader hashed against the recorded baseline |

    dotnet run tools\Gates.cs -- <dataset>

runs the clean build, the default tests on both frameworks, and then the sweeps (net11.0) and the golden test (both) at the
same time, each group in its own process. It names the sweeps whose data the dataset lacks, and fails when a sweep it
starts runs no test or skips one. Without a dataset it runs the build, the default tests and the sort key sweeps. The golden test writes
its dumps of the real databases into a `_golden_*` folder under `real` and deletes it when it ends. One sweep by hand:
`dotnet test --project src\EseNT.Core.Tests -c Release -f net11.0 --filter-method "*SweepTests.SampleDump*" -- -explicit only`.

## Build

    dotnet build EseNT.slnx

Builds the library, the tool and the tests with warnings as errors. The library builds with overflow checking on.

## Commands (EseNT.Cli.dll)

    EseNT.Cli <edb> <out.json>                    dump (dirty: replay and undo)
    EseNT.Cli --clean <edb> <out.json>            dump, refuse a dirty database
    EseNT.Cli --raw <edb> <out.json>              dump, pages as on disk (negative control)
    EseNT.Cli --noundo <edb> <out.json>           dump, replay without undo (negative control)
    EseNT.Cli compare <actual.json> <expected.json>
    EseNT.Cli pagediff <dirty.edb> <recovered.edb>    replay against a recovered copy, categories of differences
    EseNT.Cli logstat <edb>                       record counts per lrtyp from the redo start
    EseNT.Cli logscan <dir> <basename>            every record of every generation, counts per lrtyp with replay class (no database)
    EseNT.Cli logdump <edb> <max>                 records from the redo start
    EseNT.Cli replaypage <edb> <pgno>, replayscan <edb> <minData>, pagedump <edb> <pgno>, roundtrip <edb> <from> <to>
    EseNT.Cli selftest <edb>
    EseNT.Cli lrtyp                               classification of every lrtyp 0..101 (LogRecordTable; RESULTS.md section 7)

`--streams` and `--lazy` can be added to a dump. The checks that were commands until 2026-12-10 (regress, fuzz, projtest,
keytest, findtest, sortkeytest, sortkeyfuzz) are now tests: see "Tests". RESULTS.md names them as they were when run.

## The checks (`Checks.cs` in the test project)

- `Regress`: described below.
- `ProjTest`: projection, deferred long values and long-value streams (random access) against a full read.
- `KeyTest`: key building, `TryFindRow`, index order, prefix and range reads and typed access against a full scan; with the
  weight table also the keys of Unicode text segments.
- `FindTest`: `FindRows` (by index and by scan) against a full scan, for every column.
- `CompareSortKeys`, `FuzzSortTable`: managed sort keys against LCMapStringEx; damaged weight tables.
- `Fuzz.Run`: described below.

### Regress

Finds every directory under the root that has `test.edb` and `expected.json` and/or `regress.json` (73 cases: 45 clean or refused, 28 dirty; the dirty ones are `dirty`, `dirty2` and `dirty3` of
the standard database and the `review_replay_*` cases), dumps and compares each,
writes `<name>.json`, `<name>.compare.txt`, `<name>.json.replay.txt` (per-lrtyp counters for dirty samples) into the output
directory, and prints one table. Exit code 0 when every sample is OK. A set that fails closed (an unimplemented record type) reports ERROR with the record
position; it is not a mismatch. All 73 sets are OK with 0 mismatches and the strict every-tree compare of the 28 dirty cases has 0 non-benign differences (RESULTS.md section 25). The table columns are: state, values compared, mismatches,
applied, skipped by dbtime, undone, unimplemented record types, overlay pages, and the result.

An optional `regress.json` next to a case sets: `correctSingleBitErrors` (open with the ECC option), `expectError` (the case passes only if
the open fails with that exception type; used where the real engine also refuses the file), `defaultMustFail` (a second run with default
options must fail with that type), `expectCorrections` (pages the run must report as corrected), `note`. `expected.json` is
written by esent.dll through
`EseNT.SampleGenerator` (`EngineDump.cs`), never by this reader. `Compare` is bidirectional: tables, columns, indexes, index segments, rows, cells (an extra
table, column, index or row in either file is a mismatch); DateTime cells compare the raw 8-byte double, text compares UTF-16 code units
(or the `utf16le` / `cp,hex` forms for ill-formed or non-round-trippable text), floating point compares bits.

Negative controls are the same check in the raw and no-undo modes (expected to show mismatches; see RESULTS.md section 2);
the golden test runs both.

### Fuzz

Time-bounded and seeded (the seed and case number reproduce a case; failing files are saved in the out-dir). Starts from the small
clean engine-written samples, applies checksum-repairing page and header mutations, sibling-pointer rewrites, huge LVROOT sizes,
truncation, garbage pages and unrepaired single-bit flips (with the ECC option these must read back identical to the clean file), and
opens and reads everything with random options. Fails (exit 1) on a hang (30 s per case), on any exception that is not an
`EseException`, or on any `BackstopConversion` (a non-Ese exception caught inside the library, which means a missing validation).
Failures that originate in `Redo\` or `Log\` code are counted separately as "outside".

## Options and diagnostics

    var opt = new EseOpenOptions { CorrectSingleBitErrors = true, AllowShadowCatalogFallback = false,
                                   LoggerFactory = loggerFactory };   // any Microsoft.Extensions.Logging factory; the default logs nothing
    using var db = EseDatabase.Open(path, opt);
    db.Diagnostics.CorrectedPages  // (pgno, bit) of every in-memory single-bit correction
    db.Diagnostics.CatalogFromShadow, db.Diagnostics.BackstopConversions

Defaults are strict: a failing checksum is an error, a failing primary catalog is an error. A corrected page, a shadow catalog or header
and a header copy mismatch are always logged as a warning where they happen, never silent; the first two are also results on
`Diagnostics`. The page, long-value, log-file and replay readers log one Trace message per unit read (categories `EseNT.Core.EseDatabase`,
`EseNT.Core.Log.LogStream`, `EseNT.Core.Redo.Internal.RedoEngine`); the messages are source generated (`Diagnostics\Internal\EseLog.cs`). The library keeps
no list of messages and no counters: `EseNT.Cli` counts the messages itself (`CounterLog`) for its `.stats.txt` files. `LogStream.Open`,
`ReplayHeader.ReadCheckpoint` and `EseContext.Validate` take an `ILoggerFactory` when used on their own. Messages name pages, log
positions, tables and sizes, never keys or row contents. There is no global mutable state.

## Thread-safety contract

After a successful open, any number of threads may read concurrently (`ReadRows`, `TryFindTable`, `VerifyAllPages`, metadata); the page
cache and diagnostics are internally synchronized. One enumeration or `BTreeCursor` must not be shared between threads. `Dispose` must not
run concurrently with reads (later calls throw `ObjectDisposedException`). The file must not be modified by another writer while it is
open: the length is read once at open and verified pages are cached. All malformed-input failures are `EseException` subclasses
(`EseCorruptException`, `EseUnsupportedException`, `EseDirtyDatabaseException`, `EseUnsupportedLogRecordException`).

## Known design limitations

- A row's record is decoded in one piece (one record is at most a page); only long values stream. `EseLongValue.ToArray` /
  `GetValue` need the value to fit a .NET array (the stream does not). There is no async API.
- Keys cannot be built for tuple indexes, nor for Unicode text segments without a matching sorting weight table (see
  "Usage"); those indexes can only be walked. Unicode sort keys were checked against Windows 10.0.26200 (NLS 6.5.2) for
  every sort id a locale name selects (72 of the table's 75) and against engine-written index keys (`RESULTS.md` section
  14). Four details of the Windows algorithm sit behind feature switches in kernel32 (`docs\spec\sortkeys.md` section 4);
  the reader implements the variants this Windows build uses. A build with a switch turned on reports the same NLS version
  and would write different keys for the affected strings (expansions made of special characters, stacked nonspacing
  marks, Japanese repeat marks): the version check cannot see that. Not supported: SORT_DIGITSASNUMBERS, LCMAP_UPPERCASE
  indexes. A key cut
  at KeyMost / VarSegMac stands for every value with that beginning: compare the column value after such a lookup. Key
  building was checked against engine-written keys for every column type, ascending and descending, with nulls low and
  high, and for conditional and ignore-null indexes (`RESULTS.md` sections 13-15). Still source-only: cutting a code-page text or binary
  segment at KeyMost / VarSegMac (the Unicode cut is checked).
- An index is read as stored: a conditional index or one that ignores NULLs holds only some rows, a multi-valued key column
  gives one entry per value. Rows read in index order are fetched one by one through their bookmark (one seek per row).
- Files opened by path use FileShare.ReadWrite; a concurrent writer can produce torn reads that surface as checksum errors.
- The length of each part is read once; growth after open is not seen.
- A whole log generation file is read into memory at a time (normally 64 KB to a few MB each).
- No async API.
- XPRESS trailing payload bytes after the declared output length are ignored; a MULTIVALUES count of 0 is tolerated.
- ESE97-format derived tables (template columns without ffieldTemplateColumnESE98) are refused, not decoded (no sample, no engine can create one).
- Code pages other than 1252 and 1200 return raw bytes plus a best-effort string (the engine itself accepts no others).
- ECC correction is engine-verified on 4 KiB and 16 KiB pages only; the cleared format-flag-bit case (engine-verified on 4 KiB, UNVERIFIED.md 33) is corrected like the engine.
- DateTime cells of an expected.json that has no bits (`edge_p4096` in `samples`) are compared at millisecond precision only.
- `EseDatabase.LoadPageForReplay` honours the ECC option but is not cached.
- Replay of dirty databases is covered by a log corruption suite (24 cases) and a log fuzz that were run during development and are not in this repository (RESULTS.md, Current status). The fuzz sweep mutates databases only, not logs.

## Pagediff

    dotnet ...EseNT.Cli.dll pagediff <dataset>\out\p4096\dirty\test.edb <dataset>\out\p4096\dirty_recovered\test.edb

Replays the dirty file and compares every page with the recovered copy (logical content). Prints the categories of
differences with counts and one example each.

## Rules for working with the samples

- `dotnet run tools\Gates.cs` is the whole verification in one run (see "Tests").
- The golden test (`SweepTests.Golden_EveryOutputEqualsTheBaseline`) runs the regression in all three modes, dumps the four
  real databases and scans their logs, hashes every output and compares with `golden.sums` of the dataset: a refactor must not
  change any of them.
- Samples are opened read-only with FileShare.ReadWrite. The tests change no file of the dataset.
- Copies of real databases and their dumps stay in `real` of the dataset; their contents are never printed, and
  never copied into this repository.
- The reader does not call any ESE API, ManagedEsent, esentutl, or ntdll decompression.
- Source lookups for replay are listed in SPEC_GAPS.md section "Phase 2: replay".
