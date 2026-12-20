using System.Buffers.Binary;
using System.Security.Cryptography;

namespace ConnectionProxy.Core.Protocol;

/// <summary>Identifies messages exchanged before a connection starts carrying application bytes.</summary>
public enum TunnelMessageType : byte
{
    Connect = 1,
    Control,
    Notice,
    Data,
    Failed,
    Ready
}

/// <summary>Carries the message kind and, where applicable, its connection pairing number.</summary>
public readonly record struct TunnelMessage(TunnelMessageType Type, long ConnectionId = 0);

/// <summary>Reads and writes versioned tunnel headers without consuming application bytes.</summary>
public static class TunnelProtocol
{
    private const byte Version = 1;
    private const int BodyMinimum = 1 + sizeof(long);
    private const int MaxPadding = 32;

    /// <summary>Writes a header with optional padding on the initial handshake.</summary>
    public static async ValueTask WriteAsync(Stream stream, TunnelMessage message, CancellationToken cancellationToken, bool pad = false)
    {
        var padding = pad ? Random.Shared.Next(MaxPadding + 1) : 0;
        var buffer = new byte[3 + BodyMinimum + padding];
        buffer[0] = Version;
        BinaryPrimitives.WriteUInt16BigEndian(buffer.AsSpan(1), (ushort)(buffer.Length - 3));
        buffer[3] = (byte)message.Type;
        BinaryPrimitives.WriteInt64BigEndian(buffer.AsSpan(4), message.ConnectionId);
        RandomNumberGenerator.Fill(buffer.AsSpan(3 + BodyMinimum));
        await stream.WriteAsync(buffer, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Reads exactly one header, skipping trailing extension bytes.</summary>
    public static async ValueTask<TunnelMessage> ReadAsync(Stream stream, CancellationToken cancellationToken)
    {
        var prefix = new byte[3];
        await stream.ReadExactlyAsync(prefix, cancellationToken).ConfigureAwait(false);
        var length = BinaryPrimitives.ReadUInt16BigEndian(prefix.AsSpan(1));
        if (prefix[0] != Version || length < BodyMinimum)
        {
            throw new InvalidDataException($"Invalid tunnel header: version {prefix[0]}, body length {length}.");
        }

        var body = new byte[length];
        await stream.ReadExactlyAsync(body, cancellationToken).ConfigureAwait(false);
        return new TunnelMessage((TunnelMessageType)body[0], BinaryPrimitives.ReadInt64BigEndian(body.AsSpan(1)));
    }
}
