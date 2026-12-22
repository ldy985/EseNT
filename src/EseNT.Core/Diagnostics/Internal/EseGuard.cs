using EseNT.Core.Exceptions;

namespace EseNT.Core.Diagnostics.Internal;

/// <summary>Converts unexpected exceptions raised while parsing file data into <see cref="EseCorruptException"/>.</summary>
internal static class EseGuard
{
    /// <summary>
    /// True for exception types that can only come from malformed input reaching an unchecked operation. Running out of
    /// memory is not one: no size read from the file is used for an allocation without a bound, so it says something about
    /// the process, not about the data.
    /// </summary>
    public static bool IsBackstop(Exception e) =>
        e is not EseException
        && e is not ObjectDisposedException
        && e is IndexOutOfRangeException or ArgumentException or OverflowException or InvalidCastException or FormatException
            or NullReferenceException or ArithmeticException or KeyNotFoundException
            or NotSupportedException or InvalidOperationException;

    public static EseCorruptException Convert(EseDiagnostics? diag, Exception e)
    {
        string msg = $"malformed data reached an unchecked operation ({e.GetType().Name}: {e.Message})";
        diag?.Backstop(e);
        return new EseCorruptException(msg, e);
    }
}