namespace EseNT.Core.Exceptions;

/// <summary>The file uses a format or feature this reader does not implement or that the spec does not cover.</summary>
public class EseUnsupportedException : EseException
{
    /// <summary>Creates an unsupported-feature exception.</summary>
    public EseUnsupportedException(string message) : base(message) { }
}