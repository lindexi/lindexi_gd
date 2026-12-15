using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace FFmpeg.Core;

internal static class LocalMediaFile
{
    private const string ExtendedPrefix = @"\\?\";
    private const string ExtendedUncPrefix = @"\\?\UNC\";
    private const int FileTypeDisk = 1;

    internal static FileStream Open(string path, out string fullPath)
    {
        string stage = "path";
        try
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(path);
            if (path.Contains("://", StringComparison.Ordinal))
                throw new NotSupportedException("Select a media file, not a URL.");

            // Validate both forms so normalization cannot turn a device path into an ordinary-looking path or vice versa.
            RejectDevicePath(path.Replace('/', '\\'));
            fullPath = Path.GetFullPath(path);
            RejectDevicePath(fullPath);

            stage = "file.open";
            var handle = File.OpenHandle(fullPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            try
            {
                stage = "file.type";
                int type = GetFileType(handle);
                int error = Marshal.GetLastPInvokeError();
                if (type == 0 && error != 0) throw new Win32Exception(error);
                if (type != FileTypeDisk) throw new NotSupportedException("Device endpoints are not supported as media files.");

                stage = "file.stream";
                var stream = new FileStream(handle, FileAccess.Read);
                Trace.TraceInformation("FFmpeg input.file.open: fileType=disk");
                return stream;
            }
            catch
            {
                handle.Dispose();
                throw;
            }
        }
        catch (Exception error) when (error is ArgumentException or IOException or UnauthorizedAccessException or NotSupportedException or Win32Exception)
        {
            // FileStream exceptions can embed the selected path. Get the system message from the error code instead.
            int? win32 = error is Win32Exception native ? native.NativeErrorCode
                : (error.HResult & unchecked((int)0xFFFF0000)) == unchecked((int)0x80070000) ? error.HResult & 0xFFFF : null;
            string message = win32 is int code ? new Win32Exception(code).Message : error switch
            {
                NotSupportedException when stage is "path" or "file.type" => error.Message,
                ArgumentException => "Invalid media file path.",
                _ => "Could not open the selected media file."
            };
            Trace.TraceError("FFmpeg input.{0}: exception={1} hresult=0x{2:X8} win32={3} message={4}",
                stage, error.GetType().Name, error.HResult, win32?.ToString() ?? "n/a", message);
            throw;
        }
    }

    private static void RejectDevicePath(string path)
    {
        if (path.StartsWith(@"\\.\", StringComparison.Ordinal) || path.StartsWith(@"\??\", StringComparison.Ordinal))
            throw new NotSupportedException("Device endpoints are not supported as media files.");

        ReadOnlySpan<char> unc;
        if (path.StartsWith(ExtendedUncPrefix, StringComparison.OrdinalIgnoreCase))
            unc = path.AsSpan(ExtendedUncPrefix.Length);
        else if (path.StartsWith(ExtendedPrefix, StringComparison.Ordinal))
        {
            ReadOnlySpan<char> tail = path.AsSpan(ExtendedPrefix.Length);
            if (tail is [var drive, ':', '\\', ..] && char.IsAsciiLetter(drive)) return;
            int separator = tail.IndexOf('\\');
            if (separator == 44 && tail.StartsWith("Volume{", StringComparison.OrdinalIgnoreCase) && tail[43] == '}' &&
                Guid.TryParseExact(tail.Slice(7, 36), "D", out _)) return;
            throw new NotSupportedException("Device endpoints are not supported as media files.");
        }
        else if (path.StartsWith(@"\\", StringComparison.Ordinal))
            unc = path.AsSpan(2);
        else return;

        // Named pipes and mailslots also use UNC syntax; do not pass those endpoints to FileStream.
        int serverEnd = unc.IndexOf('\\');
        if (serverEnd < 0) return;
        ReadOnlySpan<char> share = unc[(serverEnd + 1)..].TrimStart('\\');
        int shareEnd = share.IndexOf('\\');
        if (shareEnd >= 0) share = share[..shareEnd];
        share = share.TrimEnd(" .");
        if (share.Equals("pipe", StringComparison.OrdinalIgnoreCase) || share.Equals("mailslot", StringComparison.OrdinalIgnoreCase) ||
            share.Equals("IPC$", StringComparison.OrdinalIgnoreCase))
            throw new NotSupportedException("Device endpoints are not supported as media files.");
    }

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    private static extern int GetFileType(SafeFileHandle handle);
}
