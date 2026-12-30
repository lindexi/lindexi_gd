using System;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace DotNetCampus.MediaPlayer.WpfFFmpeg;

/// <summary>由播放线程独占。所有采样计数均以双声道采样帧为单位。</summary>
internal sealed class AudioOutput : IDisposable
{
    private readonly string _path;
    private readonly AudioDecoder _decoder;
    private readonly AudioDevice _device;
    private bool _disposed;
    private bool _playing;
    private long _submitted;
    private double _volume = 1;

    internal AudioOutput(string path)
    {
        _path = path;
        _decoder = new AudioDecoder(path);
        try
        {
            _device = OpenDevice();
            Trace.WriteLine
            (
                $"[AudioOutput][Open] Path={path} Stream={_decoder.StreamIndex} Duration={Duration} Device={_device.GetType().Name}"
            );
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    private AudioDevice OpenDevice()
    {
        try
        {
            return new WasapiDevice(_path);
        }
        catch (Exception wasapi) when (wasapi is ExternalException or TypeLoadException or InvalidCastException)
        {
            Trace.WriteLine($"[AudioOutput][Fallback] Device=WaveOut Path={_path} Error={wasapi}");
            try
            {
                return new WaveOutDevice(_path);
            }
            catch (Exception waveOut) when (waveOut is ExternalException or TypeLoadException)
            {
                throw new AggregateException($"IAudioClient / waveOutOpen: Path={_path}", wasapi, waveOut);
            }
        }
    }

    internal TimeSpan? Duration => _decoder.Duration;
    internal bool HasSubmittedSamples => _submitted > 0;
    internal bool IsMuted { get; set; }

    internal double Volume
    {
        get => _volume;
        set => _volume = Math.Clamp(value, 0, 1);
    }

    // 上层暂停后设置，随后 Seek 使新比例与新缓冲同时生效。
    internal double PlaybackRate
    {
        get;
        set
        {
            var rate = Math.Round(AudioDevice.Rate / value);
            if (!double.IsFinite(rate) || rate < 1 || rate > int.MaxValue)
            {
                throw new ArgumentOutOfRangeException(nameof(value), value, nameof(PlaybackRate));
            }

            field = value;
            if (!HasSubmittedSamples)
            {
                _decoder.SetInitialRate((int)rate);
            }
        }
    } = 1;

    internal TimeSpan Position
    {
        get
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            // 按实际重采样率换算，先取整到媒体采样帧，再取整到 tick。
            var played = Rescale(_device.PlayedFrames, AudioDevice.Rate, _decoder.ResampleRate);
            return TimeSpan.FromTicks
                (Rescale(_decoder.StartSample + played, TimeSpan.TicksPerSecond, AudioDevice.Rate));
        }
    }

    private static long Rescale(long value, long numerator, int denominator) =>
        (long)(((Int128)value * numerator + denominator / 2) / denominator);

    internal void Play()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (!_playing)
        {
            _device.Start();
            _playing = true;
        }
    }

    internal void Pause()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_playing)
        {
            _device.Stop();
            _playing = false;
        }
    }

    internal void Seek(TimeSpan position)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        Trace.WriteLine($"[AudioOutput][Seek] Path={_path} Position={position}");
        _device.Reset();
        if (_playing)
        {
            _device.Start();
        }

        _submitted = 0;
        _decoder.Seek(position, (int)Math.Round(AudioDevice.Rate / PlaybackRate));
    }

    internal bool Pump()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        if (_playing && !_decoder.Ended)
        {
            var writable = _device.WritableFrames;
            Span<short> block = stackalloc short[AudioDevice.BlockFrames * 2];
            // 限制单次读取量，长 GOP、损坏包或定位后的预滚不能占住播放线程。
            var budget = 128;
            while (!_decoder.Ended && writable > 0 && budget > 0)
            {
                var capacity = Math.Min(writable, AudioDevice.BlockFrames);
                var count = _decoder.Read(block[..(capacity * 2)], _submitted, ref budget);
                if (count == 0)
                {
                    break;
                }

                var samples = block[..(count * 2)];
                ApplyVolume(samples);
                _device.Write(samples);
                _submitted += count;
                writable -= count;
            }
        }

        return !_decoder.Ended || _device.PlayedFrames < _submitted;
    }

    private void ApplyVolume(Span<short> samples)
    {
        if (IsMuted || Volume == 0)
        {
            samples.Clear();
        }
        else if (Volume != 1)
        {
            foreach (ref var sample in samples)
            {
                sample = (short)(sample * Volume);
            }
        }
    }

    /// <summary>先收回设备持有的缓冲区，再释放解码资源。</summary>
    public void Dispose()
    {
        _disposed = true;
        try
        {
            _device?.Dispose();
        }
        finally
        {
            _decoder.Dispose();
        }
    }
}
