using ConnectionProxy.Core.Encoding;
using ConnectionProxy.Core.Protocol;

namespace ConnectionProxy.Tests.Core;

public sealed class TransportTests
{
    [Fact]
    public async Task PaddedHeaderLeavesPayloadUnread()
    {
        using var stream = new MemoryStream();
        var message = new TunnelMessage(TunnelMessageType.Data, 123);
        await TunnelProtocol.WriteAsync(stream, message, CancellationToken.None, pad: true);
        stream.WriteByte(42);
        stream.Position = 0;

        var actual = await TunnelProtocol.ReadAsync(stream, CancellationToken.None);

        Assert.Equal((message, 42), (actual, stream.ReadByte()));
    }

    [Fact]
    public async Task XorOffsetsAreIndependentOfReadAndWriteBoundaries()
    {
        var payload = Enumerable.Range(0, 80).Select(static value => (byte)value).ToArray();
        using var wire = new MemoryStream();
        using var stream = new XorStream(wire);
        await stream.WriteAsync(payload.AsMemory(0, 17));
        await stream.WriteAsync(payload.AsMemory(17));
        wire.Position = 0;
        var decoded = new byte[payload.Length];

        await stream.ReadExactlyAsync(decoded.AsMemory(0, 5));
        await stream.ReadExactlyAsync(decoded.AsMemory(5));

        Assert.Equal(payload, decoded);
    }
}
