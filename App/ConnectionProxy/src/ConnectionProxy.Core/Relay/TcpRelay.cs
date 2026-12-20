using System.Buffers;
using System.Net.Sockets;

namespace ConnectionProxy.Core.Relay;

/// <summary>Copies two TCP streams while preserving independent send and receive lifetimes.</summary>
public static class TcpRelay
{
    /// <summary>Relays until both send directions end or one direction fails.</summary>
    public static async Task RunAsync(TcpClient left, Stream leftStream, TcpClient right, Stream rightStream, CancellationToken cancellationToken)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var outgoing = CopyAsync(leftStream, rightStream, right.Client, stop);
        var incoming = CopyAsync(rightStream, leftStream, left.Client, stop);
        await Task.WhenAll(outgoing, incoming).ConfigureAwait(false);
    }

    private static async Task CopyAsync(Stream source, Stream destination, Socket destinationSocket, CancellationTokenSource stop)
    {
        var buffer = ArrayPool<byte>.Shared.Rent(16 * 1024);
        try
        {
            while (true)
            {
                var count = await source.ReadAsync(buffer.AsMemory(), stop.Token).ConfigureAwait(false);
                if (count == 0)
                {
                    destinationSocket.Shutdown(SocketShutdown.Send);
                    return;
                }

                await destination.WriteAsync(buffer.AsMemory(0, count), stop.Token).ConfigureAwait(false);
            }
        }
        catch (IOException)
        {
            await stop.CancelAsync().ConfigureAwait(false);
            throw;
        }
        catch (SocketException)
        {
            await stop.CancelAsync().ConfigureAwait(false);
            throw;
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(buffer);
        }
    }
}
