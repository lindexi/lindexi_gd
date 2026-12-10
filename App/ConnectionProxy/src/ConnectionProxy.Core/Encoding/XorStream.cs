using System.Buffers;

namespace ConnectionProxy.Core.Encoding;

/// <summary>Wraps an owned tunnel stream with a reversible byte encoding.</summary>
public sealed class XorStream(Stream inner) : Stream
{
    private static ReadOnlySpan<byte> Key => "ConnectionProxy"u8;
    private int _readOffset;
    private int _writeOffset;

    public override bool CanRead => inner.CanRead;
    public override bool CanSeek => false;
    public override bool CanWrite => inner.CanWrite;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

    public override void Flush() => inner.Flush();
    public override Task FlushAsync(CancellationToken cancellationToken) => inner.FlushAsync(cancellationToken);
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();

    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    public override int Read(Span<byte> buffer)
    {
        var count = inner.Read(buffer);
        Transform(buffer[..count], ref _readOffset);
        return count;
    }

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        var count = await inner.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
        Transform(buffer.Span[..count], ref _readOffset);
        return count;
    }

    public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));

    public override void Write(ReadOnlySpan<byte> buffer)
    {
        var rented = ArrayPool<byte>.Shared.Rent(Math.Min(buffer.Length, 16 * 1024));
        try
        {
            while (!buffer.IsEmpty)
            {
                var count = Math.Min(buffer.Length, rented.Length);
                Encode(buffer[..count], rented);
                inner.Write(rented.AsSpan(0, count));
                buffer = buffer[count..];
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(rented);
        }
    }

    public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        WriteAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancellationToken = default)
    {
        var rented = ArrayPool<byte>.Shared.Rent(Math.Min(buffer.Length, 16 * 1024));
        try
        {
            while (!buffer.IsEmpty)
            {
                var count = Math.Min(buffer.Length, rented.Length);
                Encode(buffer.Span[..count], rented);
                await inner.WriteAsync(rented.AsMemory(0, count), cancellationToken).ConfigureAwait(false);
                buffer = buffer[count..];
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(rented);
        }
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            inner.Dispose();
        }

        base.Dispose(disposing);
    }

    private void Encode(ReadOnlySpan<byte> source, Span<byte> destination)
    {
        source.CopyTo(destination);
        Transform(destination[..source.Length], ref _writeOffset);
    }

    private static void Transform(Span<byte> buffer, ref int offset)
    {
        var key = Key;
        var index = offset;
        for (var i = 0; i < buffer.Length; i++)
        {
            buffer[i] ^= key[index];
            if (++index == key.Length)
            {
                index = 0;
            }
        }

        offset = index;
    }
}
