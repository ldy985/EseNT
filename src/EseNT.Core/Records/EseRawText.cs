using EseNT.Core.Schema;

namespace EseNT.Core.Records;

/// <summary>
/// Text that cannot be represented exactly as a .NET string: bytes of a code page the engine does not create (anything but
/// 1200 and 1252), or bytes that the code page does not map one-to-one. The bytes are the truth; <see cref="BestEffortText"/>
/// is only a convenience (it may contain replacement characters).
/// </summary>
/// <param name="Bytes">The stored bytes.</param>
/// <param name="CodePage">The catalog code page of the column.</param>
/// <param name="BestEffortText">Decoded text, possibly lossy.</param>
public sealed record EseRawText(byte[] Bytes, CodePage CodePage, string BestEffortText)
{
    /// <inheritdoc />
    public bool Equals(EseRawText? other) =>
        other is not null && CodePage == other.CodePage && Bytes.AsSpan().SequenceEqual(other.Bytes);

    /// <inheritdoc />
    public override int GetHashCode() => HashCode.Combine(CodePage, Bytes.Length);
}