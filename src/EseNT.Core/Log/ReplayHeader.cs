using System.Buffers.Binary;
using EseNT.Core.Diagnostics.Internal;
using EseNT.Core.Enums;
using EseNT.Core.Exceptions;
using EseNT.Core.Log.Internal;
using EseNT.Core.Storage;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace EseNT.Core.Log;

/// <summary>Reads tst.chk and the replay generation range of the database header.</summary>
public static class ReplayHeader
{
    /// <summary>Reads the checkpoint: copy 1 at offset 0, copy 2 at 4096; first copy with a valid checksum and filetype 4 wins.</summary>
    public static Checkpoint ReadCheckpoint(string path) => ReadCheckpoint(path, out _);

    /// <summary>Reads the checkpoint and reports which copy (1 or 2) was used.</summary>
    public static Checkpoint ReadCheckpoint(string path, out int copy)
    {
        using EseFile file = EseFile.FromPath(path);
        return ReadCheckpoint(file, out copy);
    }

    /// <summary>Reads the checkpoint: copy 1 at offset 0, copy 2 at 4096; first copy with a valid checksum and filetype 4 wins.</summary>
    public static Checkpoint ReadCheckpoint(EseFile file, ILogger? logger = null) => ReadCheckpoint(file, out _, logger);

    /// <summary>Reads the checkpoint and reports which copy (1 or 2) was used.</summary>
    public static Checkpoint ReadCheckpoint(EseFile file, out int copy, ILogger? logger = null)
    {
        ILogger log = logger ?? NullLogger.Instance;
        byte[] buf = new byte[Checkpoint.Size];
        for (copy = 1; copy <= 2; copy++)
        {
            if (!file.TryReadExactly((copy - 1) * Checkpoint.Size, buf))
            {
                continue;
            }

            var checkpoint = new Checkpoint(buf);
            if (checkpoint.Checksum != (uint)LogChecksum.Legacy(buf, 0))
            {
                EseLog.CheckpointChecksumBad(log, copy);
                continue;
            }

            if (checkpoint.FileType != JetFileType.Checkpoint)
            {
                EseLog.CheckpointWrongFileType(log, copy);
                continue;
            }

            return checkpoint;
        }

        throw new EseCorruptException($"{file.DisplayName}: no valid checkpoint copy (JET_errCheckpointCorrupt)");
    }

    /// <summary>
    /// Reads lGenMinRequired (0x128), lGenMaxRequired (0x12C) and dbstate (0x34) from the primary database header
    /// (dbheader.md 2.1). Only the fixed offsets are used; the header checksum is not verified here.
    /// </summary>
    public static (int GenMin, int GenMax, JetDbState DbState) ReadDbHeaderGenerations(string edbPath)
    {
        using EseFile file = EseFile.FromPath(edbPath);
        byte[] buf = new byte[0x140];
        file.TryReadExactly(0, buf);
        return (
            BinaryPrimitives.ReadInt32LittleEndian(buf.AsSpan(0x128)),
            BinaryPrimitives.ReadInt32LittleEndian(buf.AsSpan(0x12C)),
            (JetDbState)BinaryPrimitives.ReadUInt32LittleEndian(buf.AsSpan(0x34)));
    }
}