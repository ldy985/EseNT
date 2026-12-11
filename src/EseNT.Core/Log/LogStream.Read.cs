using System.Buffers.Binary;
using System.Diagnostics.CodeAnalysis;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using System.Text.RegularExpressions;
using EseNT.Core.Diagnostics.Internal;
using EseNT.Core.Enums;
using EseNT.Core.Exceptions;
using EseNT.Core.Headers;
using EseNT.Core.Log.Internal;
using EseNT.Core.Log.Records;
using EseNT.Core.Storage;

namespace EseNT.Core.Log;

public sealed partial class LogStream
{
    /// <summary>
    /// Reads every record from <paramref name="from"/> to the end of the valid log. Generations must be present
    /// contiguously from from.Gen through <paramref name="lastRequiredGen"/> (logredo.cxx:13614 rule); the run continues
    /// through higher contiguous generations. Each generation read after the first must chain to its predecessor
    /// (tmPrevGen = predecessor's tmCreate, JET_errInvalidLogSequence; checksumPrevLogAllSegments = predecessor's accumulated
    /// segment checksum, JET_errLogSequenceChecksumMismatch, logredo.cxx 4417-4465), and a predecessor whose file size is not
    /// what its header declares ended abruptly (JET_errRedoAbruptEnded, logredo.cxx 4345, 4530).
    /// </summary>
    public IEnumerable<LogRecord> ReadFrom(LgPos from, int lastRequiredGen)
    {
        LogFileHeader? prev = null;
        ulong prevAcc = 0;
        bool prevAbrupt = false;
        for (int g = from.Gen; ; g++)
        {
            if (!_files.TryGetValue(g, out EseFile? part))
            {
                if (g <= lastRequiredGen)
                {
                    string hint = _foreign.TryGetValue(g, out var f) ? $"; {f.Name} belongs to another log set (different signLog)" : "";
                    if (_unusable.Count > 0)
                    {
                        hint += "; unusable log files: " + string.Join(" | ", _unusable);
                    }

                    throw new EseCorruptException($"required log generation {g} is missing (JET_errRequiredLogFilesMissing){hint}");
                }

                yield break;
            }

            string path = part.DisplayName;
            var h = _headers[g];
            if (!TryCheckVersion(h, out string versionError))
            {
                throw new EseUnsupportedException($"{path}: {versionError}");
            }

            if (prev is not null)
            {
                if (prevAbrupt)
                {
                    throw new EseCorruptException($"generation {prev.Generation} ended abruptly (file size differs from its header) and generation {g} follows (JET_errRedoAbruptEnded)");
                }

                if (!h.TmPrevGen.SameSecond(prev.TmCreate))
                {
                    throw new EseCorruptException($"{path}: tmPrevGen does not match the creation time of generation {prev.Generation} (JET_errInvalidLogSequence)");
                }

                if (h.UpdateMinor >= 13 && h.ChecksumPrevLogAllSegments != prevAcc)
                {
                    throw new EseCorruptException(
                        $"{path}: checksumPrevLogAllSegments 0x{h.ChecksumPrevLogAllSegments:X16} != accumulated segment checksum 0x{prevAcc:X16} of generation {prev.Generation} (JET_errLogSequenceChecksumMismatch)");
                }
            }

            var (records, acc, abrupt) = ReadGeneration(h, part, _logger);
            OnGeneration?.Invoke(h);
            foreach (var rec in records)
            {
                if (rec.Pos.CompareTo(from) >= 0)
                {
                    yield return rec;
                }
            }

            prev = h;
            prevAcc = acc;
            prevAbrupt = abrupt;
        }
    }

    private static LgPos SegPos(ReadOnlySpan<byte> sector) => new(sector[8..]);

    /// <summary>
    /// Classifies every sector (see the class summary), then walks the good ones and yields the records
    /// (logfile.md 5, 8; logrecords.md 6.3). Also returns the accumulated segment checksum (XOR of the stored 64-bit checksums
    /// of the good sectors, logfile.md 4.4) and whether the file size differs from the header (abrupt end).
    /// </summary>
    private static (List<LogRecord> Records, ulong Acc, bool Abrupt) ReadGeneration(LogFileHeader h, EseFile part, ILogger<LogStream> log)
    {
        string path = part.DisplayName;
        int gen = h.Generation;
        var list = new List<LogRecord>();
        byte[] file = part.ReadAll();
        EseLog.LogGenerationRead(log);
        bool abrupt = file.Length != (long)h.CsecLGFile * CbSec;
        int csecAvail = file.Length / CbSec;
        if (Math.Min(h.CsecLGFile - 1, csecAvail) > ushort.MaxValue + 1)
        {
            throw new EseCorruptException($"{path}: sector count {h.CsecLGFile} exceeds what a log position can address (isec is 16 bits, daedef.hxx:876)");
        }

        ulong acc = 0;
        var good = new List<(int Isec, byte[]? Patched)>();
        bool emptySeen = false;
        for (int isec = 1; isec < h.CsecLGFile - 1 && isec < csecAvail; isec++)
        {
            var sector = file.AsSpan(isec * CbSec, CbSec);
            ulong stored = BinaryPrimitives.ReadUInt64LittleEndian(sector);
            if (stored == LogChecksum.Compute(sector, (uint)isec))
            {
                int cmp = SegPos(sector).CompareTo(new LgPos(gen, (ushort)isec, 0));
                if (cmp < 0)
                {
                    EseLog.LogSectorStale(log);
                    emptySeen = true;
                    continue;
                }

                if (cmp > 0)
                {
                    throw new EseCorruptException($"{path}: sector {isec} carries a later log position {SegPos(sector)} (JET_errLogFileCorrupt, invalid lgposSegment)");
                }

                if (emptySeen)
                {
                    throw new EseCorruptException($"{path}: valid sector {isec} after an empty sector (JET_errLogFileCorrupt)");
                }

                EseLog.LogSectorValid(log);
                good.Add((isec, null));
                acc ^= stored;
                continue;
            }

            if (isec != 1 && stored == LogChecksum.Compute(sector, (uint)(isec - 1)))
            {
                EseLog.LogSectorShadow(log);
                emptySeen = true;
                continue;
            }

            if (sector.IndexOfAnyExcept((byte)0) < 0)
            {
                EseLog.LogSectorZero(log);
                emptySeen = true;
                continue;
            }

            if (emptySeen)
            {
                throw new EseCorruptException($"{path}: invalid sector {isec} after an empty sector (JET_errLogFileCorrupt)");
            }

            // Repair from the shadow: the next sector holds a copy whose checksum was computed with this sector's number.
            if (isec + 1 < csecAvail)
            {
                var sh = file.AsSpan((isec + 1) * CbSec, CbSec);
                if (BinaryPrimitives.ReadUInt64LittleEndian(sh) == LogChecksum.Compute(sh, (uint)isec)
                    && SegPos(sh).CompareTo(new LgPos(gen, (ushort)isec, 0)) == 0)
                {
                    EseLog.LogSectorRepaired(log);
                    good.Add((isec, sh.ToArray()));
                    acc ^= BinaryPrimitives.ReadUInt64LittleEndian(sh);
                    continue;
                }
            }

            throw new EseCorruptException($"{path}: sector {isec} fails its checksum and has no valid shadow (JET_errLogFileCorrupt)");
        }

        byte[]? pending = null;
        LgPos pendingPos = default;
        int pendingTotal = 0;
        foreach (var (isec, patched) in good)
        {
            var sector = patched is not null ? patched.AsSpan() : file.AsSpan(isec * CbSec, CbSec);
            int pos = 40;
            while (pos < CbSec)
            {
                if (pending is not null)
                {
                    if ((LrType)sector[pos] != LrType.Fragment)
                    {
                        throw new EseCorruptException($"log gen {gen} isec {isec}: fragment continuation missing (byte {sector[pos]})");
                    }

                    int n = new LrFragment(sector[pos..]).CbFragmentSize;
                    if (pos + LrFragment.Size + n > CbSec || pending.Length + n > pendingTotal)
                    {
                        throw new EseCorruptException($"log gen {gen} isec {isec}: fragment overflows");
                    }

                    pending = Append(pending, sector.Slice(pos + LrFragment.Size, n));
                    pos += LrFragment.Size + n;
                    if (pending.Length == pendingTotal)
                    {
                        EseLog.LogFragmentReassembled(log);
                        list.Add(new LogRecord(pendingPos, pending));
                        pending = null;
                    }

                    continue;
                }

                var t = (LrType)sector[pos];
                if (t == LrType.NOP)
                {
                    break;
                }

                if (t == LrType.FragmentBegin)
                {
                    var begin = new LrFragmentBegin(sector[pos..]);

                    // A total no record can have makes every continuation overflow, which is where it is reported.
                    pendingTotal = begin.CbTotalLRSize > int.MaxValue ? -1 : (int)begin.CbTotalLRSize;
                    int n = begin.CbFragmentSize;
                    if (pos + LrFragmentBegin.Size + n > CbSec)
                    {
                        throw new EseCorruptException($"log gen {gen} isec {isec}: FragmentBegin overflows sector");
                    }

                    pendingPos = new LgPos(gen, (ushort)isec, (ushort)pos);
                    pending = sector.Slice(pos + LrFragmentBegin.Size, n).ToArray();
                    EseLog.LogFragmentBegin(log);
                    pos = CbSec;
                    continue;
                }

                int size = LogRecordSize.Size(sector[pos..]);
                if (size <= 0)
                {
                    throw new EseCorruptException($"log gen {gen} isec {isec}: record type {(byte)t} has an invalid size");
                }

                if (pos + size > CbSec)
                {
                    throw new EseCorruptException($"log gen {gen} isec {isec}: record type {(byte)t} crosses sector end");
                }

                list.Add(new LogRecord(new LgPos(gen, (ushort)isec, (ushort)pos), sector.Slice(pos, size).ToArray()));
                pos += size;
            }
        }

        if (pending is not null)
        {
            EseLog.LogOpenFragmentDropped(log);
        }

        return (list, acc, abrupt);
    }

    private static byte[] Append(byte[] a, ReadOnlySpan<byte> b)
    {
        var r = new byte[a.Length + b.Length];
        a.CopyTo(r, 0);
        b.CopyTo(r.AsSpan(a.Length));
        return r;
    }
}
