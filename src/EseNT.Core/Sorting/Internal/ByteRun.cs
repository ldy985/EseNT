using System.Buffers;

namespace EseNT.Core.Sorting.Internal;

/// <summary>A growing run of bytes: starts in the caller's buffer and moves to a pooled array when that is full.</summary>
internal ref struct ByteRun(Span<byte> buffer)
{
    private Span<byte> _buffer = buffer;
    private byte[]? _rented;

    /// <summary>The number of bytes written.</summary>
    public int Count { get; private set; }

    /// <summary>The bytes written. Valid until the next write or <see cref="Dispose"/>.</summary>
    public readonly ReadOnlySpan<byte> Written => _buffer[..Count];

    /// <summary>The last byte written.</summary>
    public readonly ref byte Last => ref _buffer[Count - 1];

    /// <summary>Appends a byte.</summary>
    public void Add(byte value)
    {
        if (Count == _buffer.Length)
        {
            Grow(1);
        }

        _buffer[Count++] = value;
    }

    /// <summary>Appends bytes.</summary>
    public void Add(scoped ReadOnlySpan<byte> values)
    {
        if (values.Length > _buffer.Length - Count)
        {
            Grow(values.Length);
        }

        values.CopyTo(_buffer[Count..]);
        Count += values.Length;
    }

    /// <summary>Returns the pooled array, if there is one.</summary>
    public void Dispose()
    {
        if (_rented is not null)
        {
            ArrayPool<byte>.Shared.Return(_rented);
            _rented = null;
            _buffer = default;
            Count = 0;
        }
    }

    private void Grow(int more)
    {
        byte[] larger = ArrayPool<byte>.Shared.Rent(Math.Max(Count + more, _buffer.Length * 2));
        Written.CopyTo(larger);
        if (_rented is not null)
        {
            ArrayPool<byte>.Shared.Return(_rented);
        }

        _buffer = _rented = larger;
    }
}
