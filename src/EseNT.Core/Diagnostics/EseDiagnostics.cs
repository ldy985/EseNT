using System.Collections.Concurrent;
using EseNT.Core.Storage;
using Microsoft.Extensions.Logging;

namespace EseNT.Core.Diagnostics;

/// <summary>
/// What opening and reading one database had to do beyond a plain read: pages corrected in memory, the catalog taken from
/// its shadow, exceptions converted at the library boundary. Thread safe. One instance per <see cref="EseDatabase"/>.
/// Everything else the reader notices is logged where it happens (<see cref="EseOpenOptions.LoggerFactory"/>).
/// </summary>
public sealed class EseDiagnostics
{
    private const int CorrectedPagesMax = 10000;
    private readonly ConcurrentQueue<(uint Pgno, int Bit)> _corrected = new();
    private readonly ILogger _logger;
    private int _backstop;
    private int _catalogFromShadow;

    internal EseDiagnostics(ILogger logger) => _logger = logger;

    /// <summary>True when the catalog was read from MSysObjectsShadow (option AllowShadowCatalogFallback).</summary>
    public bool CatalogFromShadow => Volatile.Read(ref _catalogFromShadow) != 0;

    /// <summary>Number of non-Ese exceptions converted at the library boundary (should be 0).</summary>
    public int BackstopConversions => Volatile.Read(ref _backstop);

    /// <summary>Pages corrected in memory so far (page number, bit offset in page); at most the first 10000.</summary>
    public IReadOnlyList<(uint Pgno, int Bit)> CorrectedPages => [.. _corrected];

    internal void PageCorrected(uint pgno, int count, int bit)
    {
        if (_corrected.Count < CorrectedPagesMax)
        {
            _corrected.Enqueue((pgno, bit));
        }

        Internal.EseLog.PageBitCorrected(_logger, pgno, count, bit);
    }

    internal void CatalogReadFromShadow(string message)
    {
        Volatile.Write(ref _catalogFromShadow, 1);
        Internal.EseLog.CatalogFromShadow(_logger, message);
    }

    internal void Backstop(string message, Exception exception)
    {
        Interlocked.Increment(ref _backstop);
        Internal.EseLog.BackstopConversion(_logger, message, exception);
    }
}