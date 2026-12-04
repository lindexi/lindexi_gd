using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;

namespace FFmpeg.Core;

internal static class ExceptionBoundary
{
    internal static bool IsManagedFailure(Exception error) => error is not (AccessViolationException or SEHException);

    internal static void Capture(ref Exception? failure, Action cleanup)
    {
        try { cleanup(); }
        catch (Exception error) when (IsManagedFailure(error))
        {
            failure = failure == null ? error : new AggregateException(failure, error);
        }
    }

    internal static void ThrowIfAny(Exception? failure)
    {
        if (failure != null) ExceptionDispatchInfo.Throw(failure);
    }
}
