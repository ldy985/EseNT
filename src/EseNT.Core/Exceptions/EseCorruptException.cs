namespace EseNT.Core.Exceptions;

/// <summary>On-disk data violates the format (checksum, structure, reference) per the spec.</summary>
public sealed class EseCorruptException : EseException
{
    /// <summary>Creates a corruption exception.</summary>
    public EseCorruptException(string message) : base(message) { }

    /// <summary>Creates a corruption exception that wraps the low-level exception that exposed the problem.</summary>
    public EseCorruptException(string message, Exception? inner) : base(message, inner) { }
}