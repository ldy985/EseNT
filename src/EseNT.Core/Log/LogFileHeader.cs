using System.Buffers.Binary;
using EseNT.Core.Enums;
using EseNT.Core.Exceptions;
using EseNT.Core.Headers;
using EseNT.Core.Storage;

namespace EseNT.Core.Log;

/// <summary>
/// Generation file header, LGFILEHDR (log.hxx:143-208; logfile.md 3): 4096 bytes, packed, little-endian. LGFILEHDR_FIXED is
/// 671 bytes, followed by rgbAttach[2048] and zero padding. Each property names its field and offset.
/// </summary>
public sealed class LogFileHeader
{
    /// <summary>cbLogFileHeader (log.hxx:130).</summary>
    public const int Size = 4096;

    /// <summary>Decodes every field of an LGFILEHDR. Nothing is validated here.</summary>
    /// <param name="header">The 4096 bytes of the header sector.</param>
    public LogFileHeader(ReadOnlySpan<byte> header)
    {
        if (header.Length < Size)
        {
            throw new EseCorruptException($"log file header has {header.Length} bytes; LGFILEHDR is {Size}");
        }

        Checksum = BinaryPrimitives.ReadUInt32LittleEndian(header);
        Generation = BinaryPrimitives.ReadInt32LittleEndian(header[0x004..]);
        CbSec = BinaryPrimitives.ReadUInt16LittleEndian(header[0x008..]);
        CsecHeader = BinaryPrimitives.ReadUInt16LittleEndian(header[0x00A..]);
        CsecLGFile = BinaryPrimitives.ReadUInt16LittleEndian(header[0x00C..]);
        CbPageSize = BinaryPrimitives.ReadUInt16LittleEndian(header[0x00E..]);
        TmCreate = new LogTime(header.Slice(0x010, LogTime.Size));
        TmPrevGen = new LogTime(header.Slice(0x018, LogTime.Size));
        Major = BinaryPrimitives.ReadUInt32LittleEndian(header[0x020..]);
        Minor = BinaryPrimitives.ReadUInt32LittleEndian(header[0x024..]);
        UpdateMajor = BinaryPrimitives.ReadUInt32LittleEndian(header[0x028..]);
        SignLog = new Signature(header.Slice(0x02C, Signature.Size));
        DbmsParam = new DbmsParam(header.Slice(0x048, DbmsParam.Size));
        Flags = (LogFileFlags)header[0x27F];
        LgposCheckpoint = new LgPos(header[0x280..]);
        UpdateMinor = BinaryPrimitives.ReadUInt32LittleEndian(header[0x288..]);
        DiskSecSizeMismatch = header[0x28C];
        ChecksumPrevLogAllSegments = BinaryPrimitives.ReadUInt64LittleEndian(header[0x28D..]);
        EfvEngineCurrentDiagnostic = BinaryPrimitives.ReadUInt32LittleEndian(header[0x295..]);
        Reserved = BinaryPrimitives.ReadUInt16LittleEndian(header[0x299..]);
        FileType = (JetFileType)BinaryPrimitives.ReadUInt32LittleEndian(header[0x29B..]);
        Attach = AttachInfo.ReadList(header.Slice(0x29F, AttachInfo.ListSize));
    }

    /// <summary>le_ulChecksum (0x000): legacy 32-bit checksum of the 4096 bytes.</summary>
    public uint Checksum { get; }

    /// <summary>le_lGeneration (0x004): this file's generation.</summary>
    public int Generation { get; }

    /// <summary>le_cbSec (0x008): sector size, 4096.</summary>
    public ushort CbSec { get; }

    /// <summary>le_csecHeader (0x00A): header size in sectors, 1.</summary>
    public ushort CsecHeader { get; }

    /// <summary>le_csecLGFile (0x00C): sectors per file, header sector included.</summary>
    public ushort CsecLGFile { get; }

    /// <summary>le_cbPageSize (0x00E): database page size, 0 for 4096.</summary>
    public ushort CbPageSize { get; }

    /// <summary>tmCreate (0x010): creation time of this file.</summary>
    public LogTime TmCreate { get; }

    /// <summary>tmPrevGen (0x018): tmCreate of the previous generation.</summary>
    public LogTime TmPrevGen { get; }

    /// <summary>le_ulMajor (0x020): log format major, 8.</summary>
    public uint Major { get; }

    /// <summary>le_ulMinor (0x024): log format minor, 4000.</summary>
    public uint Minor { get; }

    /// <summary>le_ulUpdateMajor (0x028).</summary>
    public uint UpdateMajor { get; }

    /// <summary>signLog (0x02C): identity of the log set.</summary>
    public Signature SignLog { get; }

    /// <summary>dbms_param (0x048).</summary>
    public DbmsParam DbmsParam { get; }

    /// <summary>fLGFlags (0x27F).</summary>
    public LogFileFlags Flags { get; }

    /// <summary>le_lgposCheckpoint (0x280): checkpoint when the file was created.</summary>
    public LgPos LgposCheckpoint { get; }

    /// <summary>le_ulUpdateMinor (0x288).</summary>
    public uint UpdateMinor { get; }

    /// <summary>bDiskSecSizeMismatch (0x28C): diagnostic.</summary>
    public byte DiskSecSizeMismatch { get; }

    /// <summary>checksumPrevLogAllSegments (0x28D): accumulated segment checksum of the previous generation.</summary>
    public ulong ChecksumPrevLogAllSegments { get; }

    /// <summary>le_efvEngineCurrentDiagnostic (0x295): engine format version of the writer; diagnostic.</summary>
    public uint EfvEngineCurrentDiagnostic { get; }

    /// <summary>rgbReserved (0x299, 2 bytes), as a little-endian number.</summary>
    public ushort Reserved { get; }

    /// <summary>le_filetype (0x29B): JET_filetypeLog.</summary>
    public JetFileType FileType { get; }

    /// <summary>rgbAttach (0x29F, 2048 bytes): the databases attached when the file was created.</summary>
    public IReadOnlyList<AttachInfo> Attach { get; }
}