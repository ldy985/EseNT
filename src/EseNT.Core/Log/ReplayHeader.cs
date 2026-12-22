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
    public static Checkpoint ReadCheckpoint(EseFile file) => ReadCheckpoint(file, out _);

    /// <summary>Reads the checkpoint and reports which copy (1 or 2) was used.</summary>
    public static Checkpoint ReadCheckpoint(EseFile file, out int copy) => ReadCheckpoint(file, out copy, NullLoggerFactory.Instance);

    /// <summary>Reads the checkpoint, reports which copy (1 or 2) was used, and logs a copy that is not usable to <paramref name="loggerFactory"/>.</summary>
    public static Checkpoint ReadCheckpoint(EseFile file, out int copy, ILoggerFactory loggerFactory)
    {
        ArgumentNullException.ThrowIfNull(file);
        ArgumentNullException.ThrowIfNull(loggerFactory);
        ILogger log = loggerFactory.CreateLogger(typeof(ReplayHeader));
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
                log.CheckpointChecksumBad(copy);
                continue;
            }

            if (checkpoint.FileType != JetFileType.Checkpoint)
            {
                log.CheckpointWrongFileType(copy);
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
    /// <exception cref="EseCorruptException">The file is shorter than these fields.</exception>
    public static (int GenMin, int GenMax, JetDbState DbState) ReadDbHeaderGenerations(string edbPath)
    {
        using EseFile file = EseFile.FromPath(edbPath);
        byte[] buf = new byte[0x140];
        if (!file.TryReadExactly(0, buf))
        {
            throw new EseCorruptException($"{file.DisplayName}: too short for a database header");
        }

        return (
            BinaryPrimitives.ReadInt32LittleEndian(buf.AsSpan(0x128)),
            BinaryPrimitives.ReadInt32LittleEndian(buf.AsSpan(0x12C)),
            (JetDbState)BinaryPrimitives.ReadUInt32LittleEndian(buf.AsSpan(0x34)));
    }
}