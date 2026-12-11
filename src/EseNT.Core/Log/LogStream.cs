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

/// <summary>
/// The log of one database: generation files (logfile.md 2), validated headers (3), segment checksums and valid run (4, 5, 8),
/// and record framing with fragments (7, logrecords.md 6.3). Read-only; files are read whole into memory.
/// The per-generation scan follows LOG_READ_BUFFER::ErrLGCheckReadLastLogRecordFF (logread.cxx 1276-1700): every sector from
/// 1 to csec-2 is classified as good, empty (zero, stale from an earlier lifetime of the file, or the shadow copy of the
/// previous sector) or corrupt; a corrupt sector is repaired from its shadow (the next sector, checksum computed with
/// this sector's number) or is an error; any valid sector after an empty one is an error.
/// </summary>
public sealed partial class LogStream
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
                EseLog.LogFileInvalidHeader(log);
                unusable.Add($"{path.Name}: {ex.Message}");
                continue;
            }

            if (signLog is { } wanted && h.SignLog != wanted)
            {
                EseLog.LogFileOtherSet(log);
                foreign[h.Generation] = path;
                continue;
            }

            if (files.TryGetValue(h.Generation, out var other))
            {
                throw new EseCorruptException($"generation {h.Generation} present twice: {other.DisplayName} and {path.DisplayName}");
            }

            files[h.Generation] = path;
            headers[h.Generation] = h;
            EseLog.LogGenerationHeaderOk(log);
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
}
