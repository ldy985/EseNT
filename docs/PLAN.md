# Plan

Where the project stands and what is open. Evidence for every "done" item is in `RESULTS.md` (latest section last);
places where the specification was wrong or silent are in `SPEC_GAPS.md`; what no sample verifies is in
`spec\UNVERIFIED.md`.

## Done

| Step | State | Evidence |
|---|---|---|
| Clean databases: pages, B-trees, catalog, records, long values, compression, all page sizes | done | RESULTS 10, 11 |
| Dirty databases: log reading, replay, undo | done | RESULTS 10, 18 |
| Index keys and Windows sort keys, lookups by key | done | RESULTS 13 to 15 |
| Production API: contexts over streams, streaming long values, options | done | RESULTS 12 |
| Test project on engine-written data, explicit sweeps, golden outputs | done | RESULTS 16 |
| Native structures, span layer, `Try*` lookups, `ILogger` | done | RESULTS 17 |
| Log records as native structures | done | RESULTS 18 |
| Repository layout: `EseNT.*` projects, `docs\`, `samples\`, `EseNT.Testing`, one dataset variable, git | done | RESULTS 19 |
| Folders by kind: `Enums\`, `Headers\`, `BTree\`, `Values\`, `Internal\`; large files split into partials | done | RESULTS 20 |
| Review of the whole project and its fixes: three wrong results, replay undo, lookups, logging, read-only schema | done | RESULTS 21 |
| net10.0 next to net11.0, tested on both | done | RESULTS 22 |
| License, package metadata, release workflow; no Windows file in the repository | done | RESULTS 23 |
| Sorting tables as `NlsSortTable` / `NlsSort` with native structures, instead of `EseSortTable` | done | RESULTS 24 |
| Test data made by a project of the repository (`EseNT.SampleGenerator`); sort keys compared with the running Windows | done | RESULTS 25 |

## Open

Against the coding guidelines:

- **Versioned structures as unions.** Not applied. Candidates to examine: `LvRoot` (LVROOT 8 bytes, LVROOT2 9 bytes),
  `PageHeader` / `PageHeader2` (by page size, not by version), `LrCreateDb` (version fields present by flag),
  `LrConvertFdpObsolete` / `LrConvertFdp`. Needs `LangVersion preview` for C# unions.
- **Console tools.** `EseNT.Cli` and `EseNT.SampleGenerator` write plain text and parse their own arguments; the guidelines
  ask for Spectre.Console and Spectre.Console.Cli, and Humanizer for byte sizes. The text output of `EseNT.Cli` is part of
  the golden baseline, so the baseline has to be re-recorded with that change.
- **Golden baseline.** `golden.sums` fits only the samples and real databases it was recorded on, and nothing in the
  repository records a new one.
- **Row values allocate.** There is no span accessor for a column value; the span layer is `Node`, `BTreeCursor` and
  decompression. Such an accessor would also give the stored byte of a Bit column (the engine writes 0xFF for true; the
  typed value is a `bool` and loses it).
- **Benchmarks.** No BenchmarkDotNet project yet.
- **Tables.** `LogRecordTable` and the record size rules are written by hand from `logapi.hxx`, not generated from an
  exported table.
- **Folders inside the library.** No `Abstractions\` or `Generated\` (nothing is generated yet, see "Tables").
- **Project files.** `EseNT.Cli.csproj` and `EseNT.SampleGenerator.csproj` also set OutputType, IsPackable and the AOT / trim switches.
- **Test project per library.** `EseNT.Cli` has no `EseNT.Cli.Tests`; its dump and compare code is exercised through
  `EseNT.Testing` by `EseNT.Core.Tests`.

Publishing 0.1.0-preview:

- The repository `ldy985/EseNT` on GitHub, the trusted publishing policy on nuget.org (workflow `release.yml`), then the
  tag `v0.1.0-preview`. Neither workflow has run yet.

Untested by any fixture:

- `LrDetachDb`; the refusal of a log record shorter than its fixed part.
- The DBFILEHDR backup, repair, scrub and revert fields; LVROOT2; the other rows of `spec\UNVERIFIED.md`.
- Real databases were all clean-shutdown: replay has only been run on generated dirty samples.

Tests that existed only in the research folder and are not in this repository: a log corruption suite and a log fuzz
(RESULTS.md, Current status), and the mutation test of the dump comparer (RESULTS.md section 9).
