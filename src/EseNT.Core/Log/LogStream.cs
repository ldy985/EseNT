using System.Buffers.Binary;
using System.Diagnostics.CodeAnalysis;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using System.Text.RegularExpressions;
using EseNT.Core.Exceptions;
using EseNT.Core.Log.Records;
using EseNT.Core.Storage;

namespace EseNT.Core.Log;

/// <summary>
/// The log of one database: generation files (logfile.md 2), validated headers (3), segment checksums and valid run (4, 5, 8),
/// and record framing with fragments (7, logrecords.md 6.3). Read-only; files are read whole into memory.
/// The per-generation scan follows LOG_READ_BUFFER::ErrLGCheckReadLastLogRecordFF (logread.cxx 1276-1700): every sector from
/// 1 to csec-2 is classified as good, empty (zero, stale from an earlier lifetime of the file, or the shadow copy of the
/// previous sector) or corrupt; a corrupt sector is repaired from its shadow (the next sector, checksum computed with
/// this sector's number) or is an error; any valid sector after an empty one is an error.
/// </summary>
public sealed class LogStream
{
    /// <summary>Sector size (logfile.md 3, cbSec).</summary>
    public const int CbSec = 4096;

    /// <summary>Default sectors per generation file (1 MiB logs); the header's csecLGFile is authoritative.</summary>
    public const int CsecLGFile = 256;

    // Log file names (log.cxx:43-44): <base>.log, <base>XXXXX.log, <base>XXXXXXXX.log (generation above 0xFFFFF), and the same
    // with the extension .jtx when the instance does not use legacy file names.
    private static readonly Regex GenName = new(@"^(?<base>.*?)(?<n>[0-9A-Fa-f]{5})?\.(log|jtx)$", RegexOptions.Compiled | RegexOptions.IgnoreCase);

    private readonly Dictionary<int, EseFile> _files;
    private readonly Dictionary<int, LogFileHeader> _headers;
    private readonly List<string> _unusable;
    private readonly Dictionary<int, EseFile> _foreign;
    private readonly ILogger<LogStream> _logger;

    private LogStream(Dictionary<int, EseFile> files, Dictionary<int, LogFileHeader> headers, List<string> unusable,
        Dictionary<int, EseFile> foreign, string baseName, ILogger<LogStream> logger)
    {
        _logger = logger;
        _files = files;
        _headers = headers;
        _unusable = unusable;
        _foreign = foreign;
        BaseName = baseName;
    }

    /// <summary>Log base name, for example "tst" (from the checkpoint file name); empty for unnamed parts.</summary>
    public string BaseName { get; }

    /// <summary>Generations found, with their files, in ascending order.</summary>
    public IReadOnlyDictionary<int, EseFile> Generations => _files;

    /// <summary>Validated header of generation <paramref name="gen"/>, or null when that generation is not present.</summary>
    public bool TryGetHeader(int gen, [NotNullWhen(true)] out LogFileHeader? header) => _headers.TryGetValue(gen, out header);

    /// <summary>Called with each generation's header just before its records are produced by <see cref="ReadFrom"/>.</summary>
    public Action<LogFileHeader>? OnGeneration { get; set; }

    /// <summary>
    /// Finds the log base names present among <paramref name="logs"/>: files "&lt;base&gt;.log" and "&lt;base&gt;NNNNN.log" whose
    /// header validates. Used when there is no usable checkpoint file to name the set.
    /// </summary>
    public static IReadOnlyList<string> FindBaseNames(IEnumerable<EseFile> logs)
    {
        var names = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (EseFile file in logs)
        {
            if (BaseNameOf(file) is not string baseName)
            {
                continue;
            }

            try
            {
                ReadHeader(file);
            }
            catch (EseCorruptException)
            {
                continue;
            }

            names.Add(baseName);
        }

        return names.ToList();
    }

    /// <summary>
    /// The log-set base name of a part: "edb" for edb.log and edb0001A.log. A part without a name belongs to the unnamed
    /// set (empty string). Null when the name is not a log file name.
    /// </summary>
    internal static string? BaseNameOf(EseFile file)
    {
        if (file.Name.Length == 0)
        {
            return string.Empty;
        }

        Match m = GenName.Match(file.Name);
        return m.Success && m.Groups["base"].Length > 0 ? m.Groups["base"].Value : null;
    }

    /// <summary>The log-set base name a checkpoint part names: its file name without extension (empty for an unnamed part).</summary>
    internal static string BaseNameOfCheckpoint(EseFile file) => Path.GetFileNameWithoutExtension(file.Name);

    /// <summary>
    /// True when <paramref name="file"/> is a log file of the set <paramref name="baseName"/>: named base + nothing, 5 or 8
    /// hex digits + .log or .jtx. An unnamed part, or an empty base name (unnamed checkpoint), matches everything: then only
    /// the log signature in the header decides.
    /// </summary>
    internal static bool BelongsTo(EseFile file, string baseName)
    {
        string name = file.Name;
        if (name.Length == 0 || baseName.Length == 0)
        {
            return true;
        }

        ReadOnlySpan<char> stem;
        if (name.EndsWith(".log", StringComparison.OrdinalIgnoreCase) || name.EndsWith(".jtx", StringComparison.OrdinalIgnoreCase))
        {
            stem = name.AsSpan(0, name.Length - 4);
        }
        else
        {
            return false;
        }

        if (!stem.StartsWith(baseName, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        ReadOnlySpan<char> digits = stem[baseName.Length..];
        return digits.Length is 0 or 5 or 8 && digits.IndexOfAnyExcept(HexDigits) < 0;
    }

    private static readonly System.Buffers.SearchValues<char> HexDigits = System.Buffers.SearchValues.Create("0123456789ABCDEFabcdef");

    /// <summary>Opens the log set <paramref name="baseName"/> among the <c>*.log</c> files of a directory.</summary>
    public static LogStream Open(string dir, string baseName, Signature? signLog = null, ILogger<LogStream>? logger = null) =>
        Open(EseContext.LogFilesIn(dir).Select(p => EseFile.FromPath(p, keepOpen: false)), baseName, signLog, logger);

    /// <summary>
    /// Takes the parts named "&lt;baseName&gt;.log" and "&lt;baseName&gt;NNNNN.log" (all unnamed parts when the base name is empty) and keeps those whose
    /// 4096-byte header validates (logfile.md 3.1, 3.2). The generation comes from the header, never from the name. When
    /// <paramref name="signLog"/> is given, files of another log set (different signLog, JET_errBadLogSignature when the
    /// engine reads them) are not used.
    /// </summary>
    public static LogStream Open(IEnumerable<EseFile> logs, string baseName, Signature? signLog = null, ILogger<LogStream>? logger = null)
    {
        ILogger<LogStream> log = logger ?? NullLogger<LogStream>.Instance;
        var files = new Dictionary<int, EseFile>();
        var headers = new Dictionary<int, LogFileHeader>();
        var unusable = new List<string>();
        var foreign = new Dictionary<int, EseFile>();
        foreach (EseFile path in logs)
        {
            if (!BelongsTo(path, baseName))
            {
                continue;
            }

            LogFileHeader h;
            try
            {
                h = ReadHeader(path);
            }
            catch (EseCorruptException ex)
            {
                Diagnostics.EseLog.LogFileInvalidHeader(log);
                unusable.Add($"{path.Name}: {ex.Message}");
                continue;
            }

            if (signLog is { } wanted && h.SignLog != wanted)
            {
                Diagnostics.EseLog.LogFileOtherSet(log);
                foreign[h.Generation] = path;
                continue;
            }

            if (files.TryGetValue(h.Generation, out var other))
            {
                throw new EseCorruptException($"generation {h.Generation} present twice: {other.DisplayName} and {path.DisplayName}");
            }

            files[h.Generation] = path;
            headers[h.Generation] = h;
            Diagnostics.EseLog.LogGenerationHeaderOk(log);
        }

        return new LogStream(new Dictionary<int, EseFile>(files.OrderBy(kv => kv.Key)), headers, unusable, foreign, baseName, log);
    }

    /// <summary>Validates the 4096-byte header (logfile.md 3, 3.1) and returns its fields.</summary>
    private static LogFileHeader ReadHeader(EseFile part)
    {
        string path = part.DisplayName;
        if (part.Length < CbSec)
        {
            throw new EseCorruptException($"{path}: shorter than one sector");
        }

        byte[] hdr = new byte[CbSec];
        if (!part.TryReadExactly(0, hdr))
        {
            throw new EseCorruptException($"{path}: short header");
        }

        var h = new LogFileHeader(hdr);
        if (h.Checksum != (uint)LogChecksum.Legacy(hdr, 0))
        {
            throw new EseCorruptException($"{path}: header checksum");
        }

        if (h.CbSec != CbSec || h.CsecHeader != 1 || h.CsecLGFile < 4)
        {
            throw new EseCorruptException($"{path}: geometry");
        }

        if (h.FileType != JetFileType.Log)
        {
            throw new EseCorruptException($"{path}: filetype is not JET_filetypeLog");
        }

        return h;
    }

    /// <summary>
    /// ErrLGICheckVersionCompatibility (log.cxx 1019-1070): ulMajor 8, ulMinor 4000 and ulUpdateMajor &lt;= the engine's maximum
    /// (130, sysver.cxx table: last row { 8,130,280 }). 7.3704 logs are accepted by the engine through a separate legacy record
    /// format (ENABLE_LOG_V7_RECOVERY_COMPAT) that this reader does not implement.
    /// </summary>
    /// <returns>False when the engine (or this reader) refuses the log version; <paramref name="reason"/> then says why.</returns>
    private static bool TryCheckVersion(LogFileHeader h, out string reason)
    {
        string version = $"{h.Major}.{h.Minor}.{h.UpdateMajor}.{h.UpdateMinor}";
        if (h.Major == 7 && h.Minor == 3704)
        {
            reason = $"log format {version} (Exchange 2000/2003 era) needs the legacy record format; not implemented";
            return false;
        }

        if (h.Major != 8 || h.Minor != 4000)
        {
            reason = $"log format {version} is not supported by the engine (JET_errBadLogVersion)";
            return false;
        }

        if (h.UpdateMajor > 130)
        {
            reason = $"log format {version} is newer than the engine understands (update major above 130, JET_errBadLogVersion)";
            return false;
        }

        reason = "";
        return true;
    }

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
        Diagnostics.EseLog.LogGenerationRead(log);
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
                    Diagnostics.EseLog.LogSectorStale(log);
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

                Diagnostics.EseLog.LogSectorValid(log);
                good.Add((isec, null));
                acc ^= stored;
                continue;
            }

            if (isec != 1 && stored == LogChecksum.Compute(sector, (uint)(isec - 1)))
            {
                Diagnostics.EseLog.LogSectorShadow(log);
                emptySeen = true;
                continue;
            }

            if (sector.IndexOfAnyExcept((byte)0) < 0)
            {
                Diagnostics.EseLog.LogSectorZero(log);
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
                    Diagnostics.EseLog.LogSectorRepaired(log);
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
                        Diagnostics.EseLog.LogFragmentReassembled(log);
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
                    Diagnostics.EseLog.LogFragmentBegin(log);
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
            Diagnostics.EseLog.LogOpenFragmentDropped(log);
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