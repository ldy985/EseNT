using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Text;
using EseNT.Core.Enums;
using EseNT.Core.Headers;
using EseNT.Core.Storage;

namespace EseNT.Core.Log;

/// <summary>
/// ATTACHINFO (log.hxx:85-115; dbheader.md 2.5): one entry of the attachment list in a log file header (LGFILEHDR.rgbAttach) or
/// a checkpoint (CHECKPOINT.rgbAttach). 64 fixed bytes, packed, followed by the names:
/// <code>
/// +0   1 DBID     m_dbid                   0 ends the list
/// +1   1 BYTE     m_fATCHINFOFlags
/// +2   2 USHORT   mle_cbNames              bytes of szNames, terminator included
/// +4   8 DBTIME   mle_dbtime
/// +12  4 OBJID    mle_objidLast
/// +16  4 CPG      mle_cpgDatabaseSizeMax
/// +20  8 LE_LGPOS le_lgposAttach
/// +28  8 LE_LGPOS le_lgposConsistent
/// +36 28 SIGNATURE signDb
/// +64  n WCHAR    szNames[]                 CHAR when fATCHINFOUnicodeNames is clear
/// </code>
/// </summary>
public sealed class AttachInfo
{
    /// <summary>Size of the fixed part.</summary>
    public const int FixedSize = 64;

    /// <summary>cbAttach (log.hxx:132): size of an attachment list.</summary>
    public const int ListSize = 2048;

    /// <summary>Decodes one entry.</summary>
    /// <param name="attachInfo">The entry: its 64 fixed bytes and as many of its name bytes as the list holds.</param>
    public AttachInfo(ReadOnlySpan<byte> attachInfo)
    {
        Dbid = attachInfo[0];
        Flags = (AttachInfoFlags)attachInfo[1];
        CbNames = BinaryPrimitives.ReadUInt16LittleEndian(attachInfo[2..]);
        Dbtime = BinaryPrimitives.ReadInt64LittleEndian(attachInfo[4..]);
        ObjidLast = BinaryPrimitives.ReadUInt32LittleEndian(attachInfo[12..]);
        CpgDatabaseSizeMax = BinaryPrimitives.ReadInt32LittleEndian(attachInfo[16..]);
        LgposAttach = new LgPos(attachInfo[20..]);
        LgposConsistent = new LgPos(attachInfo[28..]);
        SignDb = new Signature(attachInfo.Slice(36, Signature.Size));

        ReadOnlySpan<byte> names = attachInfo[FixedSize..];
        names = names[..Math.Min(names.Length, CbNames)];
        if (Flags.HasFlag(AttachInfoFlags.UnicodeNames))
        {
            ReadOnlySpan<char> chars = MemoryMarshal.Cast<byte, char>(names[..(names.Length & ~1)]);
            int end = chars.IndexOf('\0');
            Names = new string(end < 0 ? chars : chars[..end]);
        }
        else
        {
            int end = names.IndexOf((byte)0);
            Names = Encoding.Latin1.GetString(end < 0 ? names : names[..end]);
        }
    }

    /// <summary>m_dbid (+0): database id used by the log records.</summary>
    public byte Dbid { get; }

    /// <summary>m_fATCHINFOFlags (+1).</summary>
    public AttachInfoFlags Flags { get; }

    /// <summary>mle_cbNames (+2): byte length of szNames, terminator included.</summary>
    public ushort CbNames { get; }

    /// <summary>mle_dbtime (+4): database time when the entry was written.</summary>
    public long Dbtime { get; }

    /// <summary>mle_objidLast (+12).</summary>
    public uint ObjidLast { get; }

    /// <summary>mle_cpgDatabaseSizeMax (+16): size limit in pages, 0 for the default.</summary>
    public int CpgDatabaseSizeMax { get; }

    /// <summary>le_lgposAttach (+20): attach position of the database.</summary>
    public LgPos LgposAttach { get; }

    /// <summary>le_lgposConsistent (+28).</summary>
    public LgPos LgposConsistent { get; }

    /// <summary>signDb (+36): equals the database header's signDb.</summary>
    public Signature SignDb { get; }

    /// <summary>szNames (+64): the database path, up to its terminator.</summary>
    public string Names { get; }

    /// <summary>
    /// Reads an attachment list: entries follow each other (64 + cbNames bytes each) until one starts with dbid 0 or fewer than
    /// 64 bytes remain (logdump.cxx:920).
    /// </summary>
    /// <param name="rgbAttach">The list area (<see cref="ListSize"/> bytes).</param>
    public static IReadOnlyList<AttachInfo> ReadList(ReadOnlySpan<byte> rgbAttach)
    {
        List<AttachInfo>? list = null;
        int p = 0;
        while (p + FixedSize <= rgbAttach.Length && rgbAttach[p] != 0)
        {
            var entry = new AttachInfo(rgbAttach[p..]);
            (list ??= []).Add(entry);
            p += FixedSize + entry.CbNames;
        }

        return list ?? (IReadOnlyList<AttachInfo>)[];
    }
}