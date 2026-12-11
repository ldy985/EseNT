using System.Buffers.Binary;
using System.Diagnostics.CodeAnalysis;
using EseNT.Core.Diagnostics;
using EseNT.Core.Exceptions;
using EseNT.Core.Keys;
using EseNT.Core.Pages;
using EseNT.Core.Records;
using EseNT.Core.Redo.Internal;
using EseNT.Core.Schema;
using EseNT.Core.Storage;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using EseLog = EseNT.Core.Diagnostics.Internal.EseLog;

namespace EseNT.Core;

public sealed partial class EseDatabase
{
    /// <summary>
    /// Reads page <paramref name="pgno"/> for replay: zero or beyond-EOF pages are empty; others are checksum-verified
    /// (page.md 4), with single-bit correction when the option is set. Not cached.
    /// </summary>
    internal PageImage LoadPageForReplay(uint pgno)
    {
        ThrowIfDisposed();
        long offset = (pgno + 1L) * CbPage;
        if (pgno < 1 || offset + CbPage > _length)
        {
            return PageImage.Empty(pgno, CbPage);
        }

        byte[] buf = new byte[CbPage];
        ReadFully(offset, buf);
        if (buf.AsSpan().IndexOfAnyExcept((byte)0) < 0)
        {
            return PageImage.Empty(pgno, CbPage);
        }

        VerifyOrCorrect(buf, pgno, "replay: ");
        return PageImage.FromBytes(pgno, CbPage, buf);
    }

    /// <summary>Verifies the page; on failure and when enabled corrects a single-bit error in <paramref name="buf"/>.</summary>
    private void VerifyOrCorrect(byte[] buf, uint pgno, string what)
    {
        if (EseChecksum.VerifyPage(buf, pgno, CbPage, out string? reason))
        {
            return;
        }

        if (Options.CorrectSingleBitErrors)
        {
            if (EseChecksum.TryCorrectPage(buf, pgno, CbPage, out int bit, out int count, out string? why))
            {
                EseLog.PageCorrectedOnRead(Logger);
                Diagnostics.PageCorrected(pgno, count, bit);
                return;
            }

            EseLog.PageChecksumNotCorrectable(Logger);
            throw new EseCorruptException($"{what}page {pgno}: {reason}; not correctable: {why}");
        }

        EseLog.PageChecksumBad(Logger);
        throw new EseCorruptException($"{what}page {pgno}: {reason}");
    }

    /// <summary>Result of <see cref="VerifyAllPages"/>.</summary>
    /// <param name="Total">Pages in the file after the two header pages.</param>
    /// <param name="Zero">All-zero (uninitialized) pages.</param>
    /// <param name="Ok">Non-zero pages whose checksum and pgno verify (including corrected pages).</param>
    /// <param name="Bad">Non-zero pages that fail verification.</param>
    /// <param name="FirstFailure">Description of the first failing page, if any.</param>
    /// <param name="Corrected">Pages counted in Ok that needed single-bit correction (only with the option).</param>
    public readonly record struct PageScan(int Total, int Zero, int Ok, int Bad, string? FirstFailure, int Corrected = 0);

    /// <summary>
    /// Verifies the checksum of every page in the file (page.md 4.3-4.7), independent of the B-tree. Header pages
    /// (pgno -1 and 0) are not included.
    /// </summary>
    public PageScan VerifyAllPages()
    {
        ThrowIfDisposed();
        int total = 0, zero = 0, ok = 0, bad = 0, corrected = 0;
        string? first = null;
        byte[] buf = new byte[CbPage];
        for (uint pgno = 1; (pgno + 2L) * CbPage <= _length; pgno++)
        {
            total++;
            ReadFully((pgno + 1L) * CbPage, buf);
            if (buf.AsSpan().IndexOfAnyExcept((byte)0) < 0)
            {
                zero++;
                continue;
            }

            if (EseChecksum.VerifyPage(buf, pgno, CbPage, out string? reason))
            {
                ok++;
            }
            else if (Options.CorrectSingleBitErrors
                     && EseChecksum.TryCorrectPage(buf, pgno, CbPage, out int bit, out int count, out _))
            {
                ok++;
                corrected++;
                Diagnostics.PageCorrected(pgno, count, bit);
            }
            else
            {
                bad++;
                first ??= $"pgno {pgno}: {reason}";
            }
        }

        return new PageScan(total, zero, ok, bad, first, corrected);
    }

    /// <summary>
    /// Reads and checksum-verifies page <paramref name="pgno"/>. Page N is at file offset (N+1)*pageSize (page.md 4.1).
    /// Verified pages are cached (bounded); the returned <see cref="Page"/> must be treated as immutable.
    /// </summary>
    internal Page ReadPage(uint pgno, uint? expectedObjid)
    {
        ThrowIfDisposed();
        if (pgno < 1)
        {
            throw new EseCorruptException($"invalid page number {pgno}");
        }

        var page = LoadVerified(pgno);
        if (expectedObjid is uint oid && page.Header.ObjidFdp != oid)
        {
            EseLog.PageObjidMismatch(Logger);
            throw new EseCorruptException($"page {pgno}: objidFDP {page.Header.ObjidFdp} != expected {oid}");
        }

        return page;
    }

    private Page LoadVerified(uint pgno)
    {
        if (_cache.TryGet(pgno, out var cached))
        {
            return cached;
        }

        Page page;
        byte[]? overlayBytes = null;
        if (Overlay is { } ov)
        {
            lock (_overlayLock)
            {
                overlayBytes = ov.BytesFor(pgno);
            }
        }

        if (overlayBytes is not null)
        {
            // Pages changed by log replay come from the overlay (redo.md 3.4); the file is not consulted for them.
            if (overlayBytes.Length != CbPage)
            {
                throw new EseCorruptException($"overlay page {pgno} has {overlayBytes.Length} bytes");
            }

            EseLog.PageFromOverlay(Logger);
            page = new Page(pgno, CbPage, overlayBytes);
        }
        else
        {
            long offset = (pgno + 1L) * CbPage;
            if (offset + CbPage > _length)
            {
                throw new EseCorruptException($"page {pgno} lies beyond the end of the file");
            }

            byte[] buf = new byte[CbPage];
            ReadFully(offset, buf);
            if (buf.AsSpan().IndexOfAnyExcept((byte)0) < 0)
            {
                EseLog.PageUninitialized(Logger);
                throw new EseCorruptException($"page {pgno} is uninitialized (all zero)");
            }

            VerifyOrCorrect(buf, pgno, "");
            page = new Page(pgno, CbPage, buf);
            if (page.Header is PageHeader2 large && large.Pgno != pgno)
            {
                throw new EseCorruptException($"large page {pgno} holds pgno {large.Pgno} in PGHDR2");
            }

            EseLog.PageFromFile(Logger);
        }

        _cache.Add(page);
        return page;
    }

    private void ReadFully(long offset, Span<byte> buffer) => _file.ReadExactly(offset, buffer);
}