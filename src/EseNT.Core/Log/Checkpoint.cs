using System.Buffers.Binary;
using EseNT.Core.Enums;
using EseNT.Core.Exceptions;
using EseNT.Core.Headers;
using EseNT.Core.Storage;

namespace EseNT.Core.Log;

/// <summary>
/// Checkpoint file header, CHECKPOINT (log.hxx:232-285; dbheader.md 2.4): 4096 bytes, packed, little-endian. CHECKPOINT_FIXED is
/// 679 bytes, followed by rgbAttach[2048] and zero padding. A checkpoint file holds two copies, at offsets 0 and 4096.
/// Each property names its field and offset.
/// </summary>
public sealed class Checkpoint
{
    /// <summary>cbCheckpoint (log.hxx:131).</summary>
    public const int Size = 4096;

    /// <summary>Decodes every field of a CHECKPOINT. Nothing is validated here.</summary>
    /// <param name="checkpoint">The 4096 bytes of one copy.</param>
    public Checkpoint(ReadOnlySpan<byte> checkpoint)
    {
        if (checkpoint.Length < Size)
        {
            throw new EseCorruptException($"checkpoint has {checkpoint.Length} bytes; CHECKPOINT is {Size}");
        }

        Checksum = BinaryPrimitives.ReadUInt32LittleEndian(checkpoint);
        LgposLastFullBackupCheckpoint = new LgPos(checkpoint[0x004..]);
        LgposCheckpoint = new LgPos(checkpoint[0x00C..]);
        SignLog = new Signature(checkpoint.Slice(0x014, Signature.Size));
        DbmsParam = new DbmsParam(checkpoint.Slice(0x030, DbmsParam.Size));
        LgposFullBackup = new LgPos(checkpoint[0x267..]);
        LogtimeFullBackup = new LogTime(checkpoint.Slice(0x26F, LogTime.Size));
        LgposIncBackup = new LgPos(checkpoint[0x277..]);
        LogtimeIncBackup = new LogTime(checkpoint.Slice(0x27F, LogTime.Size));
        Version = (CheckpointVersionFlags)checkpoint[0x287];
        LgposDbConsistency = new LgPos(checkpoint[0x288..]);
        UInt128 reserved1 = 0;
        for (int i = 10; i >= 0; i--)
        {
            reserved1 = (reserved1 << 8) | checkpoint[0x290 + i];
        }

        Reserved1 = reserved1;
        FileType = (JetFileType)BinaryPrimitives.ReadUInt32LittleEndian(checkpoint[0x29B..]);
        Reserved2 = BinaryPrimitives.ReadUInt64LittleEndian(checkpoint[0x29F..]);
        Attach = AttachInfo.ReadList(checkpoint.Slice(0x2A7, AttachInfo.ListSize));
    }

    /// <summary>le_ulChecksum (0x000): legacy 32-bit checksum of the 4096 bytes.</summary>
    public uint Checksum { get; }

    /// <summary>le_lgposLastFullBackupCheckpoint (0x004).</summary>
    public LgPos LgposLastFullBackupCheckpoint { get; }

    /// <summary>le_lgposCheckpoint (0x00C): redo starts here (logredo.cxx:14080).</summary>
    public LgPos LgposCheckpoint { get; }

    /// <summary>signLog (0x014): must equal the database header's signLog (JET_errBadCheckpointSignature, log.cxx:2590).</summary>
    public Signature SignLog { get; }

    /// <summary>dbms_param (0x030).</summary>
    public DbmsParam DbmsParam { get; }

    /// <summary>le_lgposFullBackup (0x267).</summary>
    public LgPos LgposFullBackup { get; }

    /// <summary>logtimeFullBackup (0x26F).</summary>
    public LogTime LogtimeFullBackup { get; }

    /// <summary>le_lgposIncBackup (0x277).</summary>
    public LgPos LgposIncBackup { get; }

    /// <summary>logtimeIncBackup (0x27F).</summary>
    public LogTime LogtimeIncBackup { get; }

    /// <summary>fVersion (0x287).</summary>
    public CheckpointVersionFlags Version { get; }

    /// <summary>le_lgposDbConsistency (0x288): last position at which all databases were consistent.</summary>
    public LgPos LgposDbConsistency { get; }

    /// <summary>rgbReserved1 (0x290, 11 bytes), as a little-endian number.</summary>
    public UInt128 Reserved1 { get; }

    /// <summary>le_filetype (0x29B): JET_filetypeCheckpoint.</summary>
    public JetFileType FileType { get; }

    /// <summary>rgbReserved2 (0x29F, 8 bytes), as a little-endian number.</summary>
    public ulong Reserved2 { get; }

    /// <summary>rgbAttach (0x2A7, 2048 bytes): the attachment list; written only when fCheckpointAttachInfoPresent is set.</summary>
    public IReadOnlyList<AttachInfo> Attach { get; }
}