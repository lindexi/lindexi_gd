using System.Diagnostics;
using System.IO;

namespace DotNetCampus.MediaPlayer.MediaFoundation;

/// <summary>仅在系统拒绝原始字节流后，为当前会话生成可定位的本地媒体。</summary>
internal sealed class CompatibilitySource(SynchronizationContext context) : IDisposable
{
    private readonly CancellationTokenSource _stop = new();
    private string? _temporaryFile;
    private bool _disposed;

    internal async void Prepare(string source, Action<string?> ready, Action<Exception> failed)
    {
        var token = _stop.Token;
        string? result = null;
        try
        {
            result = await Task.Run(() => ConvertFile(source, token), token).ConfigureAwait(false);
            if (token.IsCancellationRequested)
            {
                Delete(result);
                return;
            }

            context.Post
            (
                _ =>
                {
                    if (_disposed)
                    {
                        Delete(result);
                        return;
                    }

                    _temporaryFile = result;
                    try
                    {
                        ready(result);
                    }
                    catch (Exception error)
                    {
                        failed(error);
                    }
                }, null
            );
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            Delete(result);
        }
        catch (Exception error)
        {
            Delete(result);
            if (token.IsCancellationRequested)
            {
                return;
            }

            try
            {
                context.Post
                (
                    _ =>
                    {
                        if (!_disposed)
                        {
                            failed(error);
                        }
                    }, null
                );
            }
            catch (Exception postError)
            {
                Trace.TraceError($"[CompatibilitySource][Post] Source={source} Error={error} PostError={postError}");
            }
        }
    }

    private static string? ConvertFile(string path, CancellationToken token)
    {
        Span<byte> signature = stackalloc byte[6];
        using (var input = File.OpenRead(path))
        {
            if (input.ReadAtLeast(signature, signature.Length, false) != signature.Length)
            {
                return null;
            }
        }

        var gif = signature.SequenceEqual("GIF89a"u8) || signature.SequenceEqual("GIF87a"u8);
        if (!gif && !signature.StartsWith("FLV"u8) && !signature.StartsWith("FWS"u8) && !signature.StartsWith("CWS"u8))
        {
            return null;
        }

        var target = Path.Combine(Path.GetTempPath(), $"{Guid.NewGuid():N}.mp4");
        try
        {
            if (gif)
            {
                using var reader = new AnimatedGifReader(path);
                using var writer = new CompatibilityVideoWriter(target, reader.Width, reader.Height);
                var pixels = new byte[checked(reader.Width * reader.Height * 4)];
                for (var i = 0; i < reader.Count; i++)
                {
                    token.ThrowIfCancellationRequested();
                    writer.WriteFrame(pixels, reader.ReadFrame(i, pixels));
                }

                writer.Complete();
            }
            else
            {
                SparkConverter.Convert(path, target, token);
            }

            return target;
        }
        catch
        {
            Delete(target);
            throw;
        }
    }

    private static void Delete(string? path)
    {
        if (path == null)
        {
            return;
        }

        try
        {
            File.Delete(path);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            Trace.TraceWarning($"[CompatibilitySource][Delete] Path={path} Error={error}");
        }
    }

    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;
        _stop.Cancel();
        _stop.Dispose();
        Delete(_temporaryFile);
    }
}
