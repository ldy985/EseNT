namespace EseNT.Core.Log;

/// <summary>Log position (logfile.md 6): generation, sector index and byte offset inside the sector (physical).</summary>
/// <param name="Gen">Generation number (lGeneration).</param>
/// <param name="Isec">Sector index in the generation file (0 is the header).</param>
/// <param name="Ib">Byte offset inside the sector.</param>
public readonly record struct LgPos(int Gen, ushort Isec, ushort Ib) : IComparable<LgPos>
{
    /// <summary>Size of an LE_LGPOS in bytes.</summary>
    public const int Size = 8;

    /// <summary>Reads an LE_LGPOS (daedef.hxx:874-895): +0 USHORT ib, +2 USHORT isec, +4 LONG lGeneration.</summary>
    public LgPos(ReadOnlySpan<byte> lgpos)
        : this(
            System.Buffers.Binary.BinaryPrimitives.ReadInt32LittleEndian(lgpos[4..]),
            System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(lgpos[2..]),
            System.Buffers.Binary.BinaryPrimitives.ReadUInt16LittleEndian(lgpos))
    {
    }

    /// <summary>Lexicographic order (lGeneration, isec, ib), logfile.md 6.</summary>
    public int CompareTo(LgPos o) => (Gen, Isec, Ib).CompareTo((o.Gen, o.Isec, o.Ib));

    /// <summary>True when <paramref name="a"/> is before <paramref name="b"/>.</summary>
    public static bool operator <(LgPos a, LgPos b) => a.CompareTo(b) < 0;

    /// <summary>True when <paramref name="a"/> is before or at <paramref name="b"/>.</summary>
    public static bool operator <=(LgPos a, LgPos b) => a.CompareTo(b) <= 0;

    /// <summary>True when <paramref name="a"/> is after <paramref name="b"/>.</summary>
    public static bool operator >(LgPos a, LgPos b) => a.CompareTo(b) > 0;

    /// <summary>True when <paramref name="a"/> is after or at <paramref name="b"/>.</summary>
    public static bool operator >=(LgPos a, LgPos b) => a.CompareTo(b) >= 0;

    /// <inheritdoc />
    public override string ToString() => $"({Gen},{Isec},0x{Ib:X})";
}