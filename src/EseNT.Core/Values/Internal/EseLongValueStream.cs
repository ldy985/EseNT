using System.Buffers.Binary;
using EseNT.Core.BTree;
using EseNT.Core.Diagnostics.Internal;
using EseNT.Core.Exceptions;
using EseNT.Core.Schema;
using EseLog = EseNT.Core.Diagnostics.Internal.EseLog;

namespace EseNT.Core.Values.Internal;

/// <summary>Read-only seekable stream over one separated long value; reads chunk by chunk (longvalue.md 4.4).</summary>
internal sealed class EseLongValueStream : Stream
{
    private readonly EseDatabase _db;
    private readonly TableDef _table;
    private readonly byte[] _lidKey;
    private readonly uint _size;
    private readonly uint _chunkSize;
    private readonly BTreeCursor _cursor;
    private readonly byte[] _chunkKey;

    /// <summary>Offset of the chunk the cursor is on; -1 while it is on the root (before the first chunk); -2 when unknown.</summary>
    private long _cursorOffset = -1;
    private byte[]? _chunk;
    private int _chunkLength;
    private long _chunkOffset = -1;
    private long _position;

    public EseLongValueStream(EseDatabase db, TableDef table, byte[] lidKey)
    {
        _db = db;
        _table = table;
        _lidKey = lidKey;
        try
        {
            _size = db.OpenLvRoot(table, lidKey, out _chunkSize, out _cursor);
        }
        catch (Exception ex) when (EseGuard.IsBackstop(ex))
        {
            throw EseGuard.Convert(db.Diagnostics, ex);
        }

        _chunkKey = new byte[lidKey.Length + 4];
        lidKey.CopyTo(_chunkKey, 0);
        EseLog.LongValueStreamOpened(db.Logger);
    }

    public override bool CanRead => true;

    public override bool CanSeek => true;

    public override bool CanWrite => false;

    public override long Length => _size;

    public override long Position
    {
        get => _position;
        set
        {
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            _position = value;
        }
    }

    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    public override int Read(Span<byte> buffer)
    {
        int total = 0;
        while (total < buffer.Length && _position < _size)
        {
            long chunkOffset = _position - (_position % _chunkSize);
            if (_chunkOffset != chunkOffset)
            {
                LoadChunk(chunkOffset);
            }

            int within = (int)(_position - chunkOffset);
            int n = Math.Min(buffer.Length - total, _chunkLength - within);
            _chunk.AsSpan(within, n).CopyTo(buffer[total..]);
            total += n;
            _position += n;
        }

        return total;
    }

    /// <summary>Positions the cursor on the chunk at <paramref name="offset"/> (next node when sequential, else by key) and decodes it.</summary>
    private void LoadChunk(long offset)
    {
        _db.ThrowIfDisposed();
        try
        {
            bool found;
            if (_cursorOffset != -2 && offset == (_cursorOffset < 0 ? 0 : _cursorOffset + _chunkSize))
            {
                found = _cursor.MoveNext();
            }
            else
            {
                // LV chunk key: LID bytes followed by the chunk offset, big-endian (longvalue.md 2.2).
                BinaryPrimitives.WriteUInt32BigEndian(_chunkKey.AsSpan(_lidKey.Length), (uint)offset);
                found = _cursor.Seek(_chunkKey);
            }

            _cursorOffset = -2;
            if (!found)
            {
                throw new EseCorruptException($"LV ends before its declared {_size} bytes: missing chunk at offset {offset}");
            }

            // One buffer for every chunk of the value; it holds nothing valid while a chunk is being decoded into it.
            _chunkOffset = -1;
            int expected = EseDatabase.CheckLvChunk(_cursor, _lidKey, offset, _size, _chunkSize);
            _chunk ??= new byte[_chunkSize];
            EseDatabase.ReadLvChunk(_cursor, _chunk.AsSpan(0, expected));
            _chunkLength = expected;
            _chunkOffset = offset;
            _cursorOffset = offset;
        }
        catch (Exception ex) when (EseGuard.IsBackstop(ex))
        {
            throw EseGuard.Convert(_db.Diagnostics, ex);
        }
    }

    public override long Seek(long offset, SeekOrigin origin)
    {
        long target = origin switch
        {
            SeekOrigin.Begin => offset,
            SeekOrigin.Current => _position + offset,
            SeekOrigin.End => _size + offset,
            _ => throw new ArgumentOutOfRangeException(nameof(origin)),
        };
        if (target < 0)
        {
            throw new IOException("seek before the start of the long value");
        }

        return _position = target;
    }

    public override void Flush()
    {
    }

    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}