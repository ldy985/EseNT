using EseNT.Core.Enums;
using EseNT.Core.Exceptions;
using EseNT.Core.Sorting.Internal;

namespace EseNT.Core.Sorting;

/// <summary>
/// One sort of a <see cref="NlsSortTable"/>. Builds the sort keys LCMapStringEx returns (LCMAP_SORTKEY) for the locales
/// that use this sort, in managed code. Immutable; safe for concurrent use.
/// </summary>
/// <remarks>
/// The algorithm is that of kernel32!SortGetSortKey 10.0.26100 for sort version 6.5 (sortkeys.md) and is checked against
/// keys LCMapStringEx returned.
/// </remarks>
public sealed class NlsSort
{
    /// <summary>The LCMapStringEx flags sort keys can be built with; each was checked against Windows.</summary>
    public const SortKeyFlags SupportedFlags = SortKeyFlags.IgnoreCase | SortKeyFlags.IgnoreNonSpace | SortKeyFlags.IgnoreSymbols
                                               | SortKeyFlags.LinguisticIgnoreCase | SortKeyFlags.LinguisticIgnoreDiacritic | SortKeyFlags.SortKey
                                               | SortKeyFlags.StringSort | SortKeyFlags.IgnoreKanaType | SortKeyFlags.IgnoreWidth | SortKeyFlags.LinguisticCasing;

    /// <summary>The properties of a sort the algorithm knows.</summary>
    internal const SortIdFlags KnownFlags = SortIdFlags.ThreeByteWeights | SortIdFlags.ReverseDiacritics
                                                                         | SortIdFlags.DoubleCompression | SortIdFlags.Untested40;

    internal NlsSort(NlsSortTable table, SortIdEntry entry, SortCompressionHeader? compression)
    {
        Table = table;
        Compression = compression;
        Entry = entry;
    }

    /// <summary>The sort id: the GUID GetNLSVersionEx gives for a locale (guidCustomVersion).</summary>
    public Guid Id => Entry.Id;

    /// <summary>The properties of the sort.</summary>
    public SortIdFlags Flags => Entry.Flags;

    /// <summary>The entry of the sort in the table.</summary>
    internal SortIdEntry Entry { get; }

    /// <summary>The table the sort belongs to.</summary>
    internal NlsSortTable Table { get; }

    /// <summary>The contractions of the sort; null when it has none.</summary>
    internal SortCompressionHeader? Compression { get; }

    /// <summary>True when this sort can build keys with <paramref name="flags"/>.</summary>
    public bool IsSupported(SortKeyFlags flags) => (flags & ~SupportedFlags) == 0 && (Flags & ~KnownFlags) == 0;

    /// <summary>
    /// Writes the sort key of <paramref name="source"/>, terminator included. False when <paramref name="destination"/> is too
    /// short; nothing is written then.
    /// </summary>
    /// <param name="source">UTF-16 code units; they need not be well-formed.</param>
    /// <param name="destination">Receives the key.</param>
    /// <param name="bytesWritten">The length of the key; 0 when it did not fit.</param>
    /// <param name="flags">The LCMapStringEx flags (<see cref="Schema.IndexDef.LCMapFlags"/>).</param>
    /// <exception cref="EseUnsupportedException">The sort cannot build keys with these flags (<see cref="IsSupported"/>).</exception>
    /// <exception cref="InvalidDataException">The table is damaged where this text needs it.</exception>
    public bool TryGetSortKey(ReadOnlySpan<char> source, Span<byte> destination, out int bytesWritten, SortKeyFlags flags = SortKeyFlags.EseDefault)
    {
        ThrowIfNotSupported(flags);
        using var builder = new SortKeyBuilder(this, source, flags, stackalloc byte[SortKeyBuilder.BufferSize]);
        ReadOnlySpan<byte> key = builder.Build();
        bool fits = key.TryCopyTo(destination);
        bytesWritten = fits ? key.Length : 0;
        return fits;
    }

    /// <summary>The sort key of <paramref name="source"/> as a new array, terminator included.</summary>
    /// <param name="source">UTF-16 code units; they need not be well-formed.</param>
    /// <param name="flags">The LCMapStringEx flags (<see cref="Schema.IndexDef.LCMapFlags"/>).</param>
    /// <exception cref="EseUnsupportedException">The sort cannot build keys with these flags (<see cref="IsSupported"/>).</exception>
    /// <exception cref="InvalidDataException">The table is damaged where this text needs it.</exception>
    public byte[] GetSortKey(ReadOnlySpan<char> source, SortKeyFlags flags = SortKeyFlags.EseDefault)
    {
        ThrowIfNotSupported(flags);
        using var builder = new SortKeyBuilder(this, source, flags, stackalloc byte[SortKeyBuilder.BufferSize]);
        return builder.Build().ToArray();
    }

    /// <inheritdoc />
    public override string ToString() => $"{Id} ({Flags})";

    /// <summary>
    /// The page table for a call with <paramref name="flags"/>; 0 for the default weights (kernel32 InitializeSortInfo; which
    /// of the two tables is the linguistic one was checked against LCMapStringEx).
    /// </summary>
    internal uint GetPageTable(SortKeyFlags flags) => flags.HasFlag(SortKeyFlags.LinguisticCasing) && Entry.LinguisticPageTable != 0 ? Entry.LinguisticPageTable : Entry.PageTable;

    private void ThrowIfNotSupported(SortKeyFlags flags)
    {
        if (!IsSupported(flags))
        {
            throw new EseUnsupportedException($"sort {this} cannot build sort keys with flags 0x{(uint)flags:X}");
        }
    }
}