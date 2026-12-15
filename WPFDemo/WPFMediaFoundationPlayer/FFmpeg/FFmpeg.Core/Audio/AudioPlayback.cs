using System.Diagnostics;
using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace FFmpeg.Core;

/// <summary>在默认 WASAPI 共享端点播放本地文件的音频。所有成员须在同一调度线程调用。</summary>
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

    /// <summary>打开本地媒体文件，从相对于文件起点的指定位置开始。初始状态为暂停。</summary>
    public AudioPlayback(string localMp4Path, TimeSpan startPosition)
        : this(localMp4Path, startPosition, 1)
    {
    }

    internal AudioPlayback(string localMp4Path, TimeSpan startPosition, double playbackRate)
    {
        int outputRate = GetOutputRate(playbackRate);
        _decoder = new AacPcmDecoder(localMp4Path, startPosition);
        if (!_decoder.HasAudio) return;

        string stage = "create-enumerator";
        try
        {
            using var enumerator = new MMDeviceEnumerator();
            stage = "get-default-endpoint";
            using var endpoint = enumerator.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia);
            stage = "activate-audio-client";
            _client = endpoint.AudioClient;
            TraceEndpoint(endpoint, _client);
            // Each submitted frame still represents one 48 kHz media frame. WASAPI converts
            // this stream rate to the endpoint mix rate, so changing it also changes pitch.
            var format = new WaveFormat(outputRate, 16, AacPcmDecoder.Channels);
            stage = "initialize-shared";
            Trace.TraceInformation("FFmpeg wasapi.initialize-shared: endpoint=default-render-multimedia encoding={0} sampleRate={1} bits={2} channels={3}",
                format.Encoding, format.SampleRate, format.BitsPerSample, format.Channels);
            _client.Initialize(AudioClientShareMode.Shared,
                AudioClientStreamFlags.AutoConvertPcm | AudioClientStreamFlags.SrcDefaultQuality,
                TimeSpan.FromMilliseconds(100).Ticks, 0, format, Guid.Empty);
            stage = "get-buffer-size";
            _bufferFrames = _client.BufferSize;
            stage = "get-render-client";
            _render = _client.AudioRenderClient;
            stage = "get-stream-volume";
            try
            {
                _streamVolume = _client.AudioStreamVolume;
                stage = "set-initial-volume";
                ApplyVolume(_volume, _muted);
            }
            catch (COMException error) when ((uint)error.HResult is 0x80004002 or 0x80004001)
            {
                Trace.TraceWarning("FFmpeg wasapi.{0}: using PCM volume hresult=0x{1:X8}", stage, error.HResult);
                _streamVolume = null;
            }
            stage = "release-endpoint-resources";
            Trace.TraceInformation("FFmpeg wasapi.ready: bufferFrames={0}", _bufferFrames);
        }
        catch (Exception error) when (ExceptionBoundary.IsManagedFailure(error))
        {
            Trace.TraceError("FFmpeg wasapi.{0}: exception={1} hresult=0x{2:X8}", stage, error.GetType().Name, error.HResult);
            Exception? failure = error;
            ExceptionBoundary.Capture(ref failure, Dispose);
            if (failure != error) ExceptionBoundary.ThrowIfAny(failure);
            throw;
        }
    }

    [Conditional("TRACE")]
    private static void TraceEndpoint(MMDevice endpoint, AudioClient client)
    {
        // Endpoint names and IDs can be user-specific; log only the Windows form-factor category.
        string formFactor = "unknown";
        try
        {
            var key = PropertyKeys.PKEY_AudioEndpoint_FormFactor;
            formFactor = endpoint.Properties[key]?.Value switch
            {
                0u => "remote-network",
                1u => "speakers",
                2u => "line-level",
                3u => "headphones",
                4u => "microphone",
                5u => "headset",
                6u => "handset",
                7u => "digital-passthrough",
                8u => "spdif",
                9u => "digital-display",
                _ => "unknown"
            };
        }
        catch (Exception error) when (ExceptionBoundary.IsManagedFailure(error))
        {
            Trace.TraceWarning("FFmpeg wasapi.endpoint-form-factor: exception={0} hresult=0x{1:X8}", error.GetType().Name, error.HResult);
        }
        Trace.TraceInformation("FFmpeg wasapi.endpoint: type=default-render-multimedia formFactor={0}", formFactor);

        try
        {
            var mix = client.MixFormat;
            Trace.TraceInformation("FFmpeg wasapi.mix-format: encoding={0} sampleRate={1} bits={2} channels={3}",
                mix.Encoding, mix.SampleRate, mix.BitsPerSample, mix.Channels);
        }
        catch (Exception error) when (ExceptionBoundary.IsManagedFailure(error))
        {
            Trace.TraceWarning("FFmpeg wasapi.mix-format: exception={0} hresult=0x{1:X8}", error.GetType().Name, error.HResult);
        }
    }

    /// <summary>文件是否含有可解码的音轨；没有时不会打开音频端点。</summary>
    public bool HasAudio => _decoder.HasAudio;

    internal TimeSpan Duration => _decoder.Duration;

    /// <summary>音轨已耗尽且端点没有待播放的 PCM。</summary>
    public bool IsFinished => _decoder.IsFinished && !_playing && _playedFrames >= _submittedFrames;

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
            int capacity = Math.Min(_pcm.Length / AacPcmDecoder.Channels, available);
            int frames = _decoder.Read(_pcm.AsSpan(0, capacity * AacPcmDecoder.Channels), ref work);
            if (frames == 0) break;

            var samples = _pcm.AsSpan(0, checked(frames * AacPcmDecoder.Channels));
            nint buffer = render.GetBuffer(frames);
            try
            {
                if (buffer == 0) throw new InvalidOperationException("WASAPI returned an empty render buffer.");
                var destination = new Span<short>((void*)buffer, samples.Length);
                if (_streamVolume != null || (!_muted && _volume == 1)) samples.CopyTo(destination);
                else if (_muted || _volume == 0) destination.Clear();
                else
                    for (int i = 0; i < samples.Length; i++) destination[i] = (short)Math.Round(samples[i] * _volume);
            }
            catch (Exception error)
            {
                Exception? failure = error;
                ExceptionBoundary.Capture(ref failure, () => render.ReleaseBuffer(0, AudioClientBufferFlags.None));
                ExceptionBoundary.ThrowIfAny(failure);
                throw;
            }
            render.ReleaseBuffer(frames, AudioClientBufferFlags.None);
            available -= frames;
            _submittedFrames += frames;
        }

        if (!_running && available < _bufferFrames)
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
        Exception? failure = null;
        if (_client is { } client)
        {
            if (_running) ExceptionBoundary.Capture(ref failure, client.Stop);
            ExceptionBoundary.Capture(ref failure, client.Dispose);
        }
        ExceptionBoundary.Capture(ref failure, _decoder.Dispose);
        ExceptionBoundary.ThrowIfAny(failure);
    }

    internal static int GetOutputRate(double playbackRate) => playbackRate switch
    {
        0.5 or 1 or 1.5 or 2 => (int)(AacPcmDecoder.SampleRate * playbackRate),
        _ => throw new ArgumentOutOfRangeException(nameof(playbackRate))
    };

    private void ApplyVolume(double volume, bool muted)
    {
        if (_streamVolume is null) return;
        Array.Fill(_levels, muted ? 0f : (float)volume);
        _streamVolume.SetAllVolumes(_levels);
    }

    private void UpdatePosition(int padding) => _playedFrames = Math.Max(_playedFrames, _submittedFrames - padding);
}
