using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows.Interop;
using MediaFoundation.Controls;
using MediaFoundation.Core;
using Windows.Win32;
using Windows.Win32.Graphics.Direct3D;
using Windows.Win32.Graphics.Direct3D11;

namespace MediaFoundation.PlayerDemo;

internal static class PlaybackFailureProbe
{
    internal static async Task RunAsync(Uri source, VideoRenderingMode failedMode, CancellationToken token)
    {
        var alternateMode = failedMode == VideoRenderingMode.D3DImage
            ? VideoRenderingMode.Hwnd
            : VideoRenderingMode.D3DImage;
        string prefix = $"AutoProbe {Guid.NewGuid():N}";
        Log($"begin failedMode={failedMode} {SourceDiagnostics.Describe(source)}");
        try
        {
            if (!source.IsFile)
            {
                Log("skipped: automatic reopen is limited to local files");
                return;
            }

            await ProbeAlternateModeAsync(source, alternateMode, Log, token);
            await ProbeResolverAsync(source, false, Log, token);
            await ProbeResolverAsync(source, true, Log, token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            Log("canceled");
        }
        finally
        {
            Log("end");
        }

        void Log(string message) => Trace.WriteLine($"{prefix} {message}", "Demo.Diagnostics");
    }

    internal static async Task<bool> ProbeMediaEngineLocalPathAsync(Uri source, Action<string> log)
    {
        string stage = "D3D11CreateDevice";
        try
        {
            using var device = CreateMediaEngineDevice();
            stage = "MediaEngineSession.Initialize";
            using var session = new MediaEngineSession(device.Pointer) { IsMuted = true };
            var opened = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            session.MediaOpened += (_, _) => opened.TrySetResult();
            session.Failed += (_, e) => opened.TrySetException(e.Error);
            stage = "MediaEngine.SetSource/Play/LoadedData";
            session.OpenLocalPathForDiagnostics(source);
            await opened.Task.WaitAsync(TimeSpan.FromSeconds(6));
            log
            (
                $"stage={stage} outcome=opened hasVideo={session.HasVideo} hasAudio={session.HasAudio} presentation=not-tested audioOutput=not-tested"
            );
            return true;
        }
        catch (Exception error) when (error is ExternalException or InvalidOperationException or TimeoutException)
        {
            LogFailure(log, stage, error);
            return false;
        }
    }

    private static unsafe MediaEngineDevice CreateMediaEngineDevice()
    {
        ID3D11Device* device = null;
        PInvoke.D3D11CreateDevice
        (
            null, D3D_DRIVER_TYPE.D3D_DRIVER_TYPE_HARDWARE, default,
            D3D11_CREATE_DEVICE_FLAG.D3D11_CREATE_DEVICE_BGRA_SUPPORT |
            D3D11_CREATE_DEVICE_FLAG.D3D11_CREATE_DEVICE_VIDEO_SUPPORT,
            null, 0, PInvoke.D3D11_SDK_VERSION, &device, null, null
        ).ThrowOnFailure();
        return new MediaEngineDevice(device);
    }

    private sealed unsafe class MediaEngineDevice(ID3D11Device* device) : IDisposable
    {
        internal nint Pointer => (nint)device;

        public void Dispose() => device->Release();
    }

    internal static async Task<bool> ProbeAlternateModeAsync
    (
        Uri source, VideoRenderingMode mode, Action<string> log, CancellationToken token, bool useLocalPath = false,
        bool verifyFrame = false, VideoScalingMode scalingMode = VideoScalingMode.MixerOutput
    )
    {
        token.ThrowIfCancellationRequested();
        string stage = $"alternateMode={mode}";
        log($"{stage} begin (open only, no playback)");
        try
        {
            // A hidden HWND keeps the trial separate from the visible player and its D3DImage.
            using var window = new HwndSource
            (
                new HwndSourceParameters("MediaFoundation diagnostic")
                    { WindowStyle = unchecked((int)0x80000000), Width = 1, Height = 1 }
            );
            using var session = mode == VideoRenderingMode.Hwnd
                ? new MediaPlaybackSession(window.Handle)
                : MediaPlaybackSession.CreateD3DImageSession(scalingMode);
            if (mode == VideoRenderingMode.D3DImage)
            {
                log($"{stage} scaling={scalingMode}");
            }

            var opened = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            session.MediaOpened += (_, _) => opened.TrySetResult();
            session.Failed += (_, e) => opened.TrySetException(e.Error);
            if (useLocalPath)
            {
                session.OpenLocalPathForDiagnostics(source);
            }
            else
            {
                session.Open(source);
            }

            await opened.Task.WaitAsync(TimeSpan.FromSeconds(6), token);
            log($"{stage} outcome=opened input={(useLocalPath ? "local-path" : "byte-stream")}");
            if (verifyFrame)
            {
                if (!session.HasVideo)
                {
                    log("renderFrame outcome=skipped reason=no-video");
                    return true;
                }

                session.RequestVideoTarget(640, 360);
                session.IsMuted = true;
                session.Failed += (_, e) => LogFailure(log, "renderFrame", e.Error);
                session.Play();
                var elapsed = Stopwatch.StartNew();
                while (elapsed.Elapsed < TimeSpan.FromSeconds(3) && session.State != PlaybackState.Failed)
                {
                    if (session.CopyLatestFrame(static (_, _, _, _) => { }))
                    {
                        log("renderFrame outcome=pass evidence=EVR-to-D3D9-surface-copy wpfPresentation=not-tested");
                        return true;
                    }

                    await Task.Delay(25, token);
                }

                log($"renderFrame outcome=failed reason=no-frame-copied {session.DescribeVideoPipeline()}");
                return false;
            }

            return true;
        }
        catch (TimeoutException)
        {
            log($"{stage} outcome=timeout");
        }
        catch (Exception error) when (IsProbeFailure(error))
        {
            LogFailure(log, stage, error);
        }

        return false;
    }

    private static async Task ProbeResolverAsync
        (Uri source, bool useFileUrl, Action<string> log, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        string stage = useFileUrl ? "resolver=file-url" : "resolver=byte-stream";
        log($"{stage} begin");
        try
        {
            string report = await MediaProbe.RunAsync(source, token, useFileUrl);
            log($"{stage} result{Environment.NewLine}{report}");
        }
        catch (Exception error) when (IsProbeFailure(error))
        {
            LogFailure(log, stage, error);
        }
    }

    private static bool IsProbeFailure(Exception error) =>
        error is ExternalException or IOException or UnauthorizedAccessException or ArgumentException
            or InvalidOperationException;

    private static void LogFailure(Action<string> log, string stage, Exception error) =>
        log
        (
            $"{stage} outcome=failed HRESULT=0x{error.HResult:X8}{Environment.NewLine}{PlaybackDiagnostics.Sanitize(error.ToString())}"
        );
}