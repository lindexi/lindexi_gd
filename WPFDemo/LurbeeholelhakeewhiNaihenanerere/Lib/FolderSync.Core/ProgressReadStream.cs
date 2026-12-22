namespace FolderSync.Core;

internal sealed class ProgressReadStream(Stream input, Action<long> report, CancellationToken token) : Stream
{
    private const int ChunkSize = 32768;
    private long bytesRead;

    public override bool CanRead => input.CanRead;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }

    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    public override int Read(Span<byte> buffer)
    {
        token.ThrowIfCancellationRequested();
        return Track(input.Read(buffer[..Math.Min(buffer.Length, ChunkSize)]));
    }

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken) =>
        ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        token.ThrowIfCancellationRequested();
        return Track(await input.ReadAsync(buffer[..Math.Min(buffer.Length, ChunkSize)], cancellationToken).ConfigureAwait(false));
    }

    private int Track(int count)
    {
        if (count > 0) report(bytesRead += count);
        token.ThrowIfCancellationRequested();
        return count;
    }

    public override void Flush() => throw new NotSupportedException();
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}
