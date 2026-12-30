using System.Diagnostics;
using System.IO;

namespace DotNetCampus.MediaPlayer.MediaFoundation;

/// <summary>两个原生会话共用的打开策略；仅当本地字节流不受支持时准备一次兼容源。</summary>
internal sealed class CompatibilityOpen
    (SynchronizationContext context, Action<string> retryOpen, Action<Exception> fail) : IDisposable
{
    private const int UnsupportedByteStream = unchecked((int)0xC00D36C4);
    private string? _path;
    private CompatibilitySource? _source;
    private Exception? _original;
    private bool _retry;

    internal string Resolve(string source)
    {
        if (!Path.IsPathRooted(source) && Uri.TryCreate(source, UriKind.Absolute, out var uri))
        {
            if (!uri.IsFile)
            {
                return uri.AbsoluteUri;
            }

            source = uri.LocalPath;
        }

        var path = Path.GetFullPath(source);
        if (!new Uri(path).IsUnc)
        {
            _path = path;
        }

        return path;
    }

    // 转换期间忽略旧媒体项的通知；新媒体项只接收重开后的通知。
    internal bool IsCurrent(bool retry) => retry ? _retry : _source == null;

    internal bool TryPrepare(Exception error)
    {
        if (_path == null || _source != null || error.HResult != UnsupportedByteStream)
        {
            return false;
        }

        _original = error;
        _source = new CompatibilitySource(context);
        Trace.WriteLine($"[CompatibilityOpen][Prepare] Source={_path} Error={error}");
        _source.Prepare
        (
            _path, result =>
            {
                if (result == null)
                {
                    fail(error);
                    return;
                }

                _retry = true;
                retryOpen(result);
            }, failure => fail(Combine(failure))
        );
        return true;
    }

    internal Exception Combine(Exception error) => _original == null ? error : new AggregateException(_original, error);

    public void Dispose() => _source?.Dispose();
}
