using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace FFmpeg.Core;

/// <summary>在默认 WASAPI 共享端点播放本地 MP4 的 AAC 音频。所有成员须在同一调度线程调用。</summary>
public sealed class AudioPlayback : IDisposable
{
    private const int PumpWorkLimit = 128;
    private readonly AacPcmDecoder _decoder;
    private readonly AudioClient? _client;
    private readonly AudioRenderClient? _render;
    private readonly AudioStreamVolume? _streamVolume;
    private readonly short[] _pcm = new short[2048 * AacPcmDecoder.Channels];
    private readonly float[] _levels = new float[AacPcmDecoder.Channels];
    private readonly int _bufferFrames;
    private long _submittedFrames;
    private long _playedFrames;
    private double _volume = 1;
    private bool _muted;
    private bool _playing;
    private bool _running;
    private bool _disposed;

    /// <summary>打开本地 MP4，从相对于文件起点的指定位置开始。初始状态为暂停。</summary>
    public AudioPlayback(string localMp4Path, TimeSpan startPosition)
    {
        _decoder = new AacPcmDecoder(localMp4Path, startPosition);
        if (!_decoder.HasAudio) return;

        try
        {
            using var enumerator = new MMDeviceEnumerator();
            using var endpoint = enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
            _client = endpoint.AudioClient;
            var format = new WaveFormat(AacPcmDecoder.SampleRate, 16, AacPcmDecoder.Channels);
            _client.Initialize(AudioClientShareMode.Shared,
                AudioClientStreamFlags.AutoConvertPcm | AudioClientStreamFlags.SrcDefaultQuality,
                TimeSpan.FromMilliseconds(100).Ticks, 0, format, Guid.Empty);
            _bufferFrames = _client.BufferSize;
            _render = _client.AudioRenderClient;
            _streamVolume = _client.AudioStreamVolume;
            ApplyVolume(_volume, _muted);
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    /// <summary>文件是否含有可打开的 AAC 音轨；没有音轨时不会打开音频端点。</summary>
    public bool HasAudio => _decoder.HasAudio;

    /// <summary>音轨已耗尽且端点没有待播放的 PCM。</summary>
    public bool IsFinished => _decoder.IsFinished && !_playing;

    /// <summary>相对于请求起点的已播放时间；暂停、缓冲用尽或播放结束时停止前进。</summary>
    public TimeSpan Position
    {
        get
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_running && _client is { } client) UpdatePosition(client.CurrentPadding);
            return TimeSpan.FromSeconds((double)_playedFrames / AacPcmDecoder.SampleRate);
        }
    }

    /// <summary>流音量，范围为 0 到 1，默认 1；静音不会更改此值。</summary>
    public double Volume
    {
        get => _volume;
        set
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (!double.IsFinite(value) || value < 0 || value > 1)
                throw new ArgumentOutOfRangeException(nameof(value));
            ApplyVolume(value, _muted);
            _volume = value;
        }
    }

    /// <summary>是否将此流静音。静音不影响播放时间。</summary>
    public bool IsMuted
    {
        get => _muted;
        set
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            ApplyVolume(_volume, value);
            _muted = value;
        }
    }

    /// <summary>开始或恢复播放，并尝试预填缓冲区；随后须定期调用 <see cref="Pump"/>。</summary>
    public void Play()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_playing || _client is null) return;
        _playing = true;
        Pump();
    }

    /// <summary>暂停播放并保留端点中尚未播放的 PCM。</summary>
    public void Pause()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _playing = false;
        if (_running && _client is { } client)
        {
            client.Stop();
            _running = false;
            UpdatePosition(client.CurrentPadding);
        }
    }

    /// <summary>供调度计时器定期调用（建议 10–20 毫秒）；解码和设备错误直接抛出。</summary>
    public unsafe void Pump()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!_playing || _client is not { } client || _render is not { } render) return;

        int padding = client.CurrentPadding;
        UpdatePosition(padding);
        int available = _bufferFrames - padding;
        int work = PumpWorkLimit;
        while (available > 0)
        {
            int frames = _decoder.Read(_pcm.AsSpan(0, Math.Min(_pcm.Length, available * AacPcmDecoder.Channels)), ref work);
            if (frames == 0) break;

            nint buffer = render.GetBuffer(frames);
            int samples = frames * AacPcmDecoder.Channels;
            _pcm.AsSpan(0, samples).CopyTo(new Span<short>((void*)buffer, samples));
            render.ReleaseBuffer(frames, AudioClientBufferFlags.None);
            available -= frames;
            _submittedFrames += frames;
        }

        if (!_running && available < _bufferFrames && (available == 0 || _decoder.IsFinished))
        {
            client.Start();
            _running = true;
        }
        else if (_decoder.IsFinished && client.CurrentPadding == 0)
        {
            if (_running) client.Stop();
            _running = false;
            _playing = false;
            UpdatePosition(0);
        }
    }

    /// <summary>停止播放并释放 WASAPI 和 FFmpeg 资源。</summary>
    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        try
        {
            if (_running) _client?.Stop();
        }
        finally
        {
            try
            {
                _client?.Dispose();
            }
            finally
            {
                _decoder.Dispose();
            }
        }
    }

    private void ApplyVolume(double volume, bool muted)
    {
        if (_streamVolume is null) return;
        Array.Fill(_levels, muted ? 0f : (float)volume);
        _streamVolume.SetAllVolumes(_levels);
    }

    private void UpdatePosition(int padding) => _playedFrames = Math.Max(_playedFrames, _submittedFrames - padding);
}
