using System.Buffers.Binary;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Text;

namespace EseNT.Core.Storage;

/// <summary>
/// SIGNATURE (daedef.hxx:2298-2303), 28 bytes, packed:
/// <code>
/// +0   4 ULONG   le_ulRandom
/// +4   8 LOGTIME logtimeCreate
/// +12 16 CHAR    szComputerName[MAX_COMPUTERNAME_LENGTH + 1]
/// </code>
/// Identifies a database (signDb) or a log set (signLog). Two signatures are equal when their 28 bytes are equal.
/// </summary>
public readonly struct Signature : IEquatable<Signature>
{
    /// <summary>Size of a SIGNATURE in bytes.</summary>
    public const int Size = 28;

    private readonly ComputerNameBuffer _computerName;

    /// <summary>Reads a SIGNATURE from its 28 bytes.</summary>
    public Signature(ReadOnlySpan<byte> signature)
    {
        Random = BinaryPrimitives.ReadUInt32LittleEndian(signature);
        Create = new LogTime(signature.Slice(4, LogTime.Size));
        ComputerNameBuffer name = default;
        signature.Slice(12, ComputerNameBuffer.Length).CopyTo(name);
        _computerName = name;
    }

    /// <summary>le_ulRandom (+0).</summary>
    public uint Random { get; }

    /// <summary>logtimeCreate (+4).</summary>
    public LogTime Create { get; }

    /// <summary>szComputerName (+12), the 16 stored bytes.</summary>
    [UnscopedRef]
    public ReadOnlySpan<byte> ComputerName => _computerName;

    /// <summary>szComputerName up to its NUL terminator.</summary>
    public string GetComputerName()
    {
        ReadOnlySpan<byte> name = _computerName;
        int end = name.IndexOf((byte)0);
        return Encoding.ASCII.GetString(end < 0 ? name : name[..end]);
    }

    /// <summary>True when both signatures have the same 28 bytes.</summary>
    public static bool operator ==(Signature left, Signature right) => left.Equals(right);

    /// <summary>True when the signatures differ in any byte.</summary>
    public static bool operator !=(Signature left, Signature right) => !left.Equals(right);

    /// <inheritdoc />
    public bool Equals(Signature other)
    {
        ReadOnlySpan<byte> mine = _computerName;
        return Random == other.Random && Create == other.Create && mine.SequenceEqual(other._computerName);
    }

    /// <inheritdoc />
    public override bool Equals(object? obj) => obj is Signature other && Equals(other);

    /// <inheritdoc />
    public override int GetHashCode() => HashCode.Combine(Random, Create);

    /// <summary>The form esentutl prints (SigToSz).</summary>
    public override string ToString() => $"Create time:{Create} Rand:{Random} Computer:{GetComputerName()}";

    [InlineArray(Length)]
    private struct ComputerNameBuffer
    {
        public const int Length = 16;

        private byte _first;
    }
}