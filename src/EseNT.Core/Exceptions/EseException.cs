using System.Collections.Concurrent;

namespace EseNT.Core;

/// <summary>Base class for all reader errors.</summary>
public class EseException : Exception
{
    /// <summary>Creates an exception with a message.</summary>
    public EseException(string message) : base(message) { }

    /// <summary>Creates an exception with a message and an inner exception.</summary>
    public EseException(string message, Exception? inner) : base(message, inner) { }
}