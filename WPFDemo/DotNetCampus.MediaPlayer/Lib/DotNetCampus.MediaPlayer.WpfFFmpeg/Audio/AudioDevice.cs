using System;
using System.Runtime.InteropServices;

namespace DotNetCampus.MediaPlayer.WpfFFmpeg;

/// <summary>单线程使用。计数单位是设备帧，Write 返回前必须复制输入。</summary>
internal abstract class AudioDevice : IDisposable
{
    internal const int Rate = 48000;
    internal const int BlockFrames = Rate / 50;
    protected const int BlockAlign = 2 * sizeof(short);
    protected const int BufferCount = 4;

    internal abstract int WritableFrames { get; }
    internal abstract long PlayedFrames { get; }
    internal abstract void Write(ReadOnlySpan<short> samples);
    internal abstract void Start();
    internal abstract void Stop();
    internal abstract void Reset();

    /// <summary>在创建设备的线程释放。</summary>
    public abstract void Dispose();

    [StructLayout(LayoutKind.Sequential, Pack = 2)]
    protected struct WaveFormat
    {
        internal ushort FormatTag, Channels;
        internal uint SamplesPerSecond, BytesPerSecond;
        internal ushort FrameBytes, BitsPerSample, ExtraSize;
    }

    protected static WaveFormat Format => new()
    {
        FormatTag = 1, Channels = 2, SamplesPerSecond = Rate, BytesPerSecond = Rate * BlockAlign,
        FrameBytes = BlockAlign, BitsPerSample = 16
    };
}
