using EseNT.Core.Enums;

namespace EseNT.Core.Pages;

/// <summary>
/// A node read from a tag: the engine's KEYDATAFLAGS (node.hxx; btree.md 2.1, 4.1). The key is the first
/// <see cref="KeyPrefix"/> bytes of the page's common prefix followed by <see cref="KeySuffix"/>; both, and
/// <see cref="Data"/>, point into the page and are valid while the page is.
/// </summary>
public readonly ref struct Node
{
    internal Node(int itag, NodeFlags flags, ReadOnlySpan<byte> keyPrefix, ReadOnlySpan<byte> keySuffix, ReadOnlySpan<byte> data, int dataOffset)
    {
        DataOffset = dataOffset;
        Itag = itag;
        Flags = flags;
        KeyPrefix = keyPrefix;
        KeySuffix = keySuffix;
        Data = data;
    }

    /// <summary>Tag index on the page.</summary>
    public int Itag { get; }

    /// <summary>fFlags: fNDVersion, fNDDeleted, fNDCompressed (btree.md 2.2).</summary>
    public NodeFlags Flags { get; }

    /// <summary>key.prefix: the part of the key shared with the page's common prefix (btree.md 4.2).</summary>
    public ReadOnlySpan<byte> KeyPrefix { get; }

    /// <summary>key.suffix: the rest of the key, stored in the node.</summary>
    public ReadOnlySpan<byte> KeySuffix { get; }

    /// <summary>data: record, long-value chunk, child page number or space data.</summary>
    public ReadOnlySpan<byte> Data { get; }

    /// <summary>Offset of <see cref="Data"/> in the page.</summary>
    internal int DataOffset { get; }

    /// <summary>Length of the whole key.</summary>
    public int KeyLength => KeyPrefix.Length + KeySuffix.Length;

    /// <summary>Compares the whole key with <paramref name="key"/> bytewise (CmpKey): negative, zero or positive.</summary>
    public int CompareKeyTo(ReadOnlySpan<byte> key)
    {
        int head = Math.Min(KeyPrefix.Length, key.Length);
        int order = KeyPrefix.SequenceCompareTo(key[..head]);
        return order != 0 ? order : KeySuffix.SequenceCompareTo(key[head..]);
    }

    /// <summary>True when the whole key equals <paramref name="key"/>.</summary>
    public bool KeyEquals(ReadOnlySpan<byte> key) =>
        key.Length == KeyLength && key.StartsWith(KeyPrefix) && key[KeyPrefix.Length..].SequenceEqual(KeySuffix);

    /// <summary>Copies the whole key to <paramref name="destination"/> (at least <see cref="KeyLength"/> bytes).</summary>
    public void CopyKeyTo(Span<byte> destination)
    {
        KeyPrefix.CopyTo(destination);
        KeySuffix.CopyTo(destination[KeyPrefix.Length..]);
    }

    /// <summary>The whole key in a new array.</summary>
    public byte[] KeyToArray()
    {
        byte[] key = new byte[KeyLength];
        CopyKeyTo(key);
        return key;
    }
}