using EseNT.Core.Exceptions;

namespace EseNT.Core.Diagnostics.Internal;

/// <summary>Converts unexpected exceptions raised while parsing file data into <see cref="EseCorruptException"/>.</summary>
internal static class EseGuard
{
    /// <summary>True for exception types that can only come from malformed input reaching an unchecked operation.</summary>
    public static bool IsBackstop(Exception e) =>
        e is not EseException
        && e is not ObjectDisposedException
        && e is IndexOutOfRangeException or ArgumentException or OverflowException or InvalidCastException or FormatException
            or NullReferenceException or OutOfMemoryException or ArithmeticException or KeyNotFoundException
            or NotSupportedException or InvalidOperationException or InsufficientMemoryException;

    public static EseCorruptException Convert(EseDiagnostics? diag, Exception e)
    {
        string msg = $"malformed data reached an unchecked operation ({e.GetType().Name}: {e.Message})";
        diag?.Backstop(msg, e);
        return new EseCorruptException(msg, e);
    }
}