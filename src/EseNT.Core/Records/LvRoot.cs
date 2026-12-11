using System.Buffers.Binary;
using EseNT.Core.Enums;
using EseNT.Core.Exceptions;

namespace EseNT.Core.Records;

/// <summary>
/// Root node of a separated long value: LVROOT (8 bytes) or LVROOT2 (9 bytes), rec.hxx:235-253; longvalue.md 2.3.
/// <code>
/// +0 4 ULONG ulReference      number of record references; 0 = unreferenced, 0xFFFFFFFF = partially deleted
/// +4 4 ULONG ulSize           logical size of the value
/// +8 1 BYTE  fFlags           LVROOT2 only; the engine writes it only when a flag is set
/// </code>
/// </summary>
public readonly struct LvRoot
{
    /// <summary>sizeof(LVROOT).</summary>
    public const int Size = 8;

    /// <summary>sizeof(LVROOT2).</summary>
    public const int Size2 = 9;

    /// <summary>Decodes an LVROOT (8 bytes) or an LVROOT2 (9 bytes).</summary>
    /// <exception cref="EseCorruptException">The node has neither length (RECCHECKLV, lv.cxx:6546).</exception>
    public LvRoot(ReadOnlySpan<byte> root)
    {
        if (root.Length is not (Size or Size2))
        {
            throw new EseCorruptException($"LVROOT length {root.Length} (expected 8 or 9)");
        }

        Reference = BinaryPrimitives.ReadUInt32LittleEndian(root);
        UlSize = BinaryPrimitives.ReadUInt32LittleEndian(root[4..]);
        Flags = root.Length == Size2 ? (LvRootFlags)root[8] : 0;
    }

    /// <summary>ulReference (+0).</summary>
    public uint Reference { get; }

    /// <summary>ulSize (+4): logical size of the value in bytes.</summary>
    public uint UlSize { get; }

    /// <summary>fFlags (+8, LVROOT2); no flag for an 8-byte LVROOT.</summary>
    public LvRootFlags Flags { get; }
}