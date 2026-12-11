using EseNT.Core.Exceptions;
using Microsoft.Win32.SafeHandles;

namespace EseNT.Core.Storage;

/// <summary>
/// One read-only part of a database set (the database file, a checkpoint file or a transaction log file) as a
/// random-access byte source. Reads are positional and thread-safe; nothing is ever written.
/// <para>
/// Use <see cref="FromStream"/> for any seekable stream, <see cref="FromPath"/> for a file, or derive from this class for
/// another backing store (memory-mapped view, forensic image, network range reads).
/// </para>
/// </summary>
public abstract class EseFile : IDisposable
{
    /// <summary>Creates a part with a display name.</summary>
    /// <param name="name">
    /// File name of the part (for example <c>edb00012.log</c>; a directory part is dropped). Used in messages, and for log
    /// and checkpoint files to group a log set by its base name as the engine does. May be empty: an unnamed part is
    /// matched by the log signature in its header alone.
    /// </param>
    protected EseFile(string? name) => Name = string.IsNullOrEmpty(name) ? string.Empty : Path.GetFileName(name);

    /// <summary>File name of the part (no directory); empty when unknown.</summary>
    public string Name { get; }

    /// <summary>Length in bytes. Must not change while the part is in use.</summary>
    public abstract long Length { get; }

    /// <summary>
    /// Reads up to <c>buffer.Length</c> bytes at <paramref name="offset"/> and returns the number read (0 at end of data).
    /// Must be safe to call from several threads at once.
    /// </summary>
    public abstract int Read(long offset, Span<byte> buffer);

    /// <summary>Reads exactly <c>buffer.Length</c> bytes at <paramref name="offset"/>.</summary>
    /// <exception cref="EseCorruptException">The part ends before the buffer is filled.</exception>
    public void ReadExactly(long offset, Span<byte> buffer)
    {
        int total = 0;
        while (total < buffer.Length)
        {
            int n = Read(offset + total, buffer[total..]);
            if (n <= 0)
            {
                throw new EseCorruptException($"unexpected end of file at offset {offset + total}");
            }

            total += n;
        }
    }

    /// <summary>Name for messages: the full path for a file on disk, otherwise <see cref="Name"/>.</summary>
    internal virtual string DisplayName => Name;

    /// <summary>Reads exactly <c>buffer.Length</c> bytes at <paramref name="offset"/>; false when the part is too short.</summary>
    internal bool TryReadExactly(long offset, Span<byte> buffer)
    {
        int total = 0;
        while (total < buffer.Length)
        {
            int n = Read(offset + total, buffer[total..]);
            if (n <= 0)
            {
                return false;
            }

            total += n;
        }

        return true;
    }

    /// <summary>Reads the whole part.</summary>
    public byte[] ReadAll()
    {
        long length = Length;
        if (length > Array.MaxLength)
        {
            throw new EseUnsupportedException($"{Name}: {length} bytes is too large to read as one block");
        }

        byte[] data = new byte[(int)length];
        int total = 0;
        while (total < data.Length)
        {
            int n = Read(total, data.AsSpan(total));
            if (n <= 0)
            {
                // The part shrank after Length was read: return what exists (callers validate the size).
                return data[..total];
            }

            total += n;
        }

        return data;
    }

    /// <summary>
    /// Wraps a readable, seekable stream. Reads are serialized on the stream (its position is shared), so one stream must
    /// not back two parts.
    /// </summary>
    /// <param name="stream">Readable and seekable stream.</param>
    /// <param name="name">File name of the part; see <see cref="Name"/>.</param>
    /// <param name="leaveOpen">When false (default) the stream is disposed with the part.</param>
    public static EseFile FromStream(Stream stream, string? name = null, bool leaveOpen = false)
    {
        ArgumentNullException.ThrowIfNull(stream);
        if (!stream.CanRead || !stream.CanSeek)
        {
            throw new ArgumentException("the stream must be readable and seekable", nameof(stream));
        }

        return new StreamFile(stream, name, leaveOpen);
    }

    /// <summary>
    /// A file on disk, opened read-only with <see cref="FileShare.ReadWrite"/> so a live file can be shared.
    /// </summary>
    /// <param name="path">Path of the file.</param>
    /// <param name="keepOpen">
    /// True (default) holds one handle until the part is disposed. False opens the file for each read and closes it again,
    /// which suits the many log files of a large log set.
    /// </param>
    /// <exception cref="EseCorruptException">The file cannot be opened (only raised here when <paramref name="keepOpen"/> is true).</exception>
    public static EseFile FromPath(string path, bool keepOpen = true)
    {
        ArgumentNullException.ThrowIfNull(path);
        return new PathFile(path, keepOpen);
    }

    /// <inheritdoc/>
    public void Dispose()
    {
        Dispose(disposing: true);
        GC.SuppressFinalize(this);
    }

    /// <summary>Releases the backing store.</summary>
    protected virtual void Dispose(bool disposing)
    {
    }

    /// <summary>Opens a handle, turning the usual open failures into <see cref="EseCorruptException"/>.</summary>
    private static SafeFileHandle OpenHandle(string path)
    {
        try
        {
            return File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            throw new EseCorruptException($"cannot open {path}: {ex.Message}", ex);
        }
    }

    private sealed class StreamFile(Stream stream, string? name, bool leaveOpen) : EseFile(name)
    {
        private readonly Lock _gate = new();
        private readonly long _length = stream.Length;

        public override long Length => _length;

        public override int Read(long offset, Span<byte> buffer)
        {
            if (offset >= _length || buffer.IsEmpty)
            {
                return 0;
            }

            lock (_gate)
            {
                stream.Position = offset;
                return stream.Read(buffer);
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing && !leaveOpen)
            {
                stream.Dispose();
            }

            base.Dispose(disposing);
        }
    }

    private sealed class PathFile : EseFile
    {
        private readonly string _path;
        private readonly SafeFileHandle? _handle;

        internal override string DisplayName => _path;

        public PathFile(string path, bool keepOpen)
            : base(Path.GetFileName(path))
        {
            _path = path;
            _handle = keepOpen ? OpenHandle(path) : null;
        }

        public override long Length
        {
            get
            {
                if (_handle is not null)
                {
                    return RandomAccess.GetLength(_handle);
                }

                using SafeFileHandle h = OpenHandle(_path);
                return RandomAccess.GetLength(h);
            }
        }

        public override int Read(long offset, Span<byte> buffer)
        {
            if (_handle is not null)
            {
                return RandomAccess.Read(_handle, buffer, offset);
            }

            // One open per call, filled as far as the file allows, so a caller's read loop does not reopen per chunk.
            using SafeFileHandle h = OpenHandle(_path);
            int total = 0;
            while (total < buffer.Length)
            {
                int n = RandomAccess.Read(h, buffer[total..], offset + total);
                if (n <= 0)
                {
                    break;
                }

                total += n;
            }

            return total;
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _handle?.Dispose();
            }

            base.Dispose(disposing);
        }
    }
}