# ldy985.EseNT.Core

Read-only reader for ESE (Extensible Storage Engine, `esent.dll`) database files in managed C#. It does not call
`esent.dll`.

- Tables, rows, indexes and long values, read as a stream.
- Databases that were not shut down cleanly: their logs are replayed in memory and unfinished transactions undone.
  Nothing is written to the database or its logs.
- Lookups by key, index order and ranges, and by column value.
- Input from paths or from seekable streams.
- Targets net10.0 and net11.0; compatible with trimming and native AOT.

This is a preview: the API may still change.

## Usage

```csharp
using EseNT.Core;
using EseNT.Core.Schema;
using EseNT.Core.Values;

using var db = EseDatabase.Open(@"C:\copy\SRUDB.dat");   // finds the checkpoint and logs next to it
foreach (TableDef table in db.UserTables)
{
    Console.WriteLine(table.Name);
    foreach (Row row in db.ReadRows(table))
    {
        for (int i = 0; i < row.Columns.Count; i++)
        {
            Console.WriteLine($"  {row.Columns[i].Name} = {row.Values[i]}");
        }
    }
}
```

Read a copy of the files, not a database that is in use.

A long value stored outside its record comes back as an `EseLongValue`, which is read when it is used (`OpenRead`,
`ToArray`, `GetValue`). Damaged input is reported as an `EseException`.

Keys on Unicode text columns need `SortDefault.nls` from the Windows that wrote the index, or one with the same NLS
version. Reading rows does not.

Full documentation, the format specification and the known limitations: https://github.com/ldy985/EseNT
