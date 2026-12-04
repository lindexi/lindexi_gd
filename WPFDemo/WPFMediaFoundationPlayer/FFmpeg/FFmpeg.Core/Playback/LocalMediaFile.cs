using System.Buffers.Binary;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace FFmpeg.Core;

internal static unsafe class LocalMediaFile
{
    private const string ExtendedPrefix = @"\\?\";
    private const string NtDosPrefix = @"\??\";
    private const string VolumePrefix = @"\\?\Volume{";
    private const uint FileReadData = 0x1;
    private const uint FileReadAttributes = 0x80;
    private const uint Synchronize = 0x00100000;
    private const int OpenExisting = 3;
    private const int BackupSemantics = 0x02000000;
    private const int FileTypeDisk = 1;
    private const int FileAttributeTagInfoClass = 9;
    private const uint FileOpen = 1;
    private const uint FileSynchronousIoNonalert = 0x20;
    private const uint FileOpenReparsePoint = 0x00200000;
    private const uint FileOpenNoRecall = 0x00400000;
    private const uint ObjCaseInsensitive = 0x40;
    private const uint ObjDontReparse = 0x1000;
    private const int StatusInvalidParameter = unchecked((int)0xC000000D);
    private const int ErrorInvalidHandle = 6;
    private const uint VolumeNameGuid = 1;
    private const uint FsctlGetReparsePoint = 0x000900A8;
    private const uint MountPointTag = 0xA0000003;
    private const uint SymlinkTag = 0xA000000C;
    private const uint CloudTag = 0x9000001A;
    private const FileAttributes RecallAttributes = FileAttributes.Offline | (FileAttributes)0x00440000;

    internal static FileStream Open(string path, out string fullPath)
    {
        if (string.IsNullOrWhiteSpace(path))
            Trace.TraceWarning("FFmpeg input.path: reason=empty-path");
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        if (path.Length >= 2 && path[0] is ('\\' or '/') && path[1] is ('\\' or '/'))
            throw Reject("path", "unc-or-device-prefix");
        fullPath = Normalize(path);
        string resolved = fullPath;

        for (int links = 0; links <= 63; links++)
        {
            ValidateLocalPath(resolved);
            if (resolved[^1] == '\\') throw Reject("path", "trailing-directory-separator");
            var parent = OpenRoot(resolved[..3]);
            try
            {
                // Open each component relative to the directory handle, not by traversing the checked path again.
                int start = 3;
                while (start < resolved.Length)
                {
                    int separator = resolved.IndexOf('\\', start);
                    bool isLeaf = separator < 0;
                    string component = isLeaf ? resolved[start..] : resolved[start..separator];
                    SafeFileHandle? child = OpenChild(parent, component, isLeaf);
                    try
                    {
                        var info = ReadInfo(child, isLeaf ? "leaf" : "directory");
                        if (info.ReparseTag is SymlinkTag or MountPointTag)
                        {
                            string target = ReadLink(child, info, resolved[..start]);
                            resolved = isLeaf ? target : Normalize(Path.Join(target, resolved[separator..]));
                            break;
                        }

                        ValidateAttributes(info, isLeaf, isLeaf ? "leaf" : "directory");
                        if (isLeaf)
                        {
                            TraceResolvedFile(child, info, links);
                            var stream = new FileStream(child, FileAccess.Read);
                            child = null;
                            return stream;
                        }

                        parent.Dispose();
                        parent = child;
                        child = null;
                        start = separator + 1;
                    }
                    finally { child?.Dispose(); }
                }
            }
            finally { parent.Dispose(); }
        }

        throw Reject("reparse", "link-limit-exceeded");
    }

    private static string Normalize(string path, string? basePath = null)
    {
        try { return basePath == null ? Path.GetFullPath(path) : Path.GetFullPath(path, basePath); }
        catch (Exception error) when (error is ArgumentException or NotSupportedException or IOException)
        {
            Trace.TraceWarning("FFmpeg input.normalize: exception={0} hresult=0x{1:X8}", error.GetType().Name, error.HResult);
            throw;
        }
    }

    private static UnsupportedLocalMediaPathException Reject(string stage, string reason, AttributeTagInfo info = default)
    {
        Trace.TraceWarning("FFmpeg input.{0}: rejected reason={1} attributes=0x{2:X8} reparseTag=0x{3:X8}",
            stage, reason, (uint)info.Attributes, info.ReparseTag);
        return new UnsupportedLocalMediaPathException();
    }

    [Conditional("TRACE")]
    private static void TraceResolvedFile(SafeFileHandle handle, AttributeTagInfo info, int links)
    {
        long? size = GetFileSizeEx(handle, out long bytes) ? bytes : null;
        int error = size.HasValue ? 0 : Marshal.GetLastPInvokeError();
        Trace.TraceInformation("FFmpeg input.resolved: bytes={0} attributes=0x{1:X8} reparseTag=0x{2:X8} links={3} sizeWin32={4}",
            size?.ToString() ?? "unknown", (uint)info.Attributes, info.ReparseTag, links, error);
    }

    private static SafeFileHandle OpenRoot(string root)
    {
        var handle = CreateFileW(ExtendedPrefix + root, FileReadAttributes, FileShare.ReadWrite | FileShare.Delete,
            IntPtr.Zero, OpenExisting, BackupSemantics | (int)FileOpenReparsePoint, IntPtr.Zero);
        if (handle.IsInvalid)
        {
            int error = Marshal.GetLastPInvokeError();
            handle.Dispose();
            throw Win32Failure("root.open", error);
        }

        try
        {
            var info = ReadInfo(handle, "root");
            if ((info.Attributes & FileAttributes.ReparsePoint) != 0) throw Reject("root", "reparse-root", info);
            ValidateAttributes(info, isLeaf: false, "root");

            // A local volume GUID root, with no subdirectory suffix, excludes remote and redirected roots.
            var path = new StringBuilder(64);
            uint length = GetFinalPathNameByHandleW(handle, path, (uint)path.Capacity, VolumeNameGuid);
            if (length != VolumePrefix.Length + 38 || !path.ToString().StartsWith(VolumePrefix, StringComparison.OrdinalIgnoreCase) ||
                path[(int)length - 2] != '}' || path[(int)length - 1] != '\\' ||
                !Guid.TryParseExact(path.ToString(VolumePrefix.Length, 36), "D", out _))
            {
                if (length == 0)
                    Trace.TraceWarning("FFmpeg input.root.volume-name: win32={0}", Marshal.GetLastPInvokeError());
                throw Reject("root", "not-local-volume-root", info);
            }
            return handle;
        }
        catch
        {
            handle.Dispose();
            throw;
        }
    }

    private static SafeFileHandle OpenChild(SafeFileHandle parent, string component, bool isLeaf)
    {
        string stage = isLeaf ? "leaf" : "directory";
        // FILE_OPEN_REPARSE_POINT only covers the final component. Do not accept a path here.
        if (component is "" or "." or ".." || component.AsSpan().ContainsAny('\\', '/', ':') || component.Contains('\0'))
            throw Reject(stage + ".open", "invalid-component");
        if (parent.IsInvalid || parent.IsClosed) throw Reject(stage + ".open", "invalid-parent-handle");

        ushort length = checked((ushort)(component.Length * sizeof(char)));
        const uint options = FileSynchronousIoNonalert | FileOpenReparsePoint | FileOpenNoRecall;
        uint access = Synchronize | FileReadAttributes | (isLeaf ? FileReadData : 0);
        FileShare share = isLeaf ? FileShare.Read : FileShare.ReadWrite | FileShare.Delete;
        fixed (char* buffer = component)
        {
            var name = new UnicodeString { Length = length, MaximumLength = length, Buffer = buffer };
            var attributes = new ObjectAttributes
            {
                Length = sizeof(ObjectAttributes), RootDirectory = parent.DangerousGetHandle(), ObjectName = &name,
                Attributes = ObjCaseInsensitive | ObjDontReparse
            };
            for (int attempt = 1; ; attempt++)
            {
                int status = NtCreateFile(out var child, access, &attributes, out _, IntPtr.Zero, 0, share, FileOpen,
                    options, IntPtr.Zero, 0);
                GC.KeepAlive(parent);
                if (status >= 0 && !child.IsInvalid)
                {
                    if (attempt == 2)
                        Trace.TraceInformation("FFmpeg input.{0}.open: api=NtCreateFile attempt={1} ntstatus=0x{2:X8} " +
                            "objectAttributes=0x{3:X8} createOptions=0x{4:X8}", stage, attempt, status, attributes.Attributes, options);
                    return child;
                }

                child.Dispose();
                int error = status < 0 ? (int)RtlNtStatusToDosError(status) : ErrorInvalidHandle;
                // Build 10240 rejects OBJ_DONT_REPARSE. Limit the retry to early Windows 10 builds.
                bool retry = attempt == 1 && status == StatusInvalidParameter &&
                    OperatingSystem.IsWindowsVersionAtLeast(10) && !OperatingSystem.IsWindowsVersionAtLeast(10, 0, 15063);
                Trace.TraceWarning("FFmpeg input.{0}.open: api=NtCreateFile attempt={1} ntstatus=0x{2:X8} win32={3} " +
                    "objectAttributes=0x{4:X8} createOptions=0x{5:X8} access=0x{6:X8} share=0x{7:X} legacyRetry={8}",
                    stage, attempt, status, error, attributes.Attributes, options, access, (uint)share, retry);
                if (!retry) throw new Win32Exception(error);

                // Retry the same relative name with both create options intact; the caller still inspects the handle.
                attributes.Attributes = ObjCaseInsensitive;
            }
        }
    }

    private static string ReadLink(SafeFileHandle handle, AttributeTagInfo info, string parentPath)
    {
        uint tag = info.ReparseTag;
        Span<byte> buffer = stackalloc byte[16 * 1024];
        int count;
        fixed (byte* data = buffer)
        {
            if (!DeviceIoControl(handle, FsctlGetReparsePoint, IntPtr.Zero, 0, data, buffer.Length, out count, IntPtr.Zero))
                throw Win32Failure("reparse.read", Marshal.GetLastPInvokeError(), tag);
        }

        int pathStart = tag == SymlinkTag ? 20 : 16;
        if (count < pathStart || BinaryPrimitives.ReadUInt32LittleEndian(buffer) != tag ||
            BinaryPrimitives.ReadUInt16LittleEndian(buffer[4..]) + 8 != count)
            throw Reject("reparse", "invalid-reparse-header", info);
        int offset = BinaryPrimitives.ReadUInt16LittleEndian(buffer[8..]);
        int size = BinaryPrimitives.ReadUInt16LittleEndian(buffer[10..]);
        if ((offset & 1) != 0 || size == 0 || (size & 1) != 0 || pathStart + offset + size > count)
            throw Reject("reparse", "invalid-target-range", info);

        // The substitute name, not the display name, is the actual link target.
        string target = Encoding.Unicode.GetString(buffer.Slice(pathStart + offset, size));
        if (target.Contains('\0')) throw Reject("reparse", "target-contains-null", info);
        bool relative = tag == SymlinkTag && BinaryPrimitives.ReadUInt32LittleEndian(buffer[16..]) == 1;
        if (relative)
        {
            if (Path.IsPathRooted(target) || target.Contains(':')) throw Reject("reparse", "invalid-relative-target", info);
            return Normalize(target, parentPath);
        }

        if (!target.StartsWith(NtDosPrefix, StringComparison.Ordinal)) throw Reject("reparse", "non-dos-absolute-target", info);
        target = target[NtDosPrefix.Length..];
        ValidateLocalPath(target, info);
        return Normalize(target);
    }

    private static void ValidateLocalPath(string path, AttributeTagInfo info = default)
    {
        string stage = info.ReparseTag == 0 ? "path" : "reparse.target";
        if (path.Length < 3 || !char.IsAsciiLetter(path[0]) || path[1] != ':' || path[2] != '\\')
            throw Reject(stage, "not-drive-absolute", info);
        if (path.AsSpan(3).Contains(':')) throw Reject(stage, "alternate-stream-or-colon", info);

        var device = new StringBuilder(1024);
        // Reject DOS drive aliases (e.g. SUBST) and mapped network drives before opening the root.
        if (QueryDosDeviceW(path[..2], device, (uint)device.Capacity) == 0)
        {
            Trace.TraceWarning("FFmpeg input.{0}.query-dos-device: win32={1}", stage, Marshal.GetLastPInvokeError());
            throw Reject(stage, "drive-query-failed", info);
        }
        if (!device.ToString().StartsWith(@"\Device\", StringComparison.OrdinalIgnoreCase))
            throw Reject(stage, "dos-drive-alias", info);
        var driveType = new DriveInfo(path[..3]).DriveType;
        if (driveType is not (DriveType.Fixed or DriveType.Removable or DriveType.CDRom or DriveType.Ram))
        {
            Trace.TraceWarning("FFmpeg input.{0}.drive: type={1}", stage, driveType);
            throw Reject(stage, "unsupported-drive-type", info);
        }
    }

    private static void ValidateAttributes(AttributeTagInfo info, bool isLeaf, string stage)
    {
        // Hydrated Cloud Files placeholders can retain their tag. Offline or recall-required entries cannot be read here.
        if ((info.Attributes & FileAttributes.Device) != 0) throw Reject(stage, "device-attribute", info);
        if ((info.Attributes & RecallAttributes) != 0) throw Reject(stage, "offline-or-recall-required", info);
        if (info.Attributes.HasFlag(FileAttributes.Directory) == isLeaf)
            throw Reject(stage, isLeaf ? "leaf-is-directory" : "expected-directory", info);
        if (info.Attributes.HasFlag(FileAttributes.ReparsePoint) && (info.ReparseTag & 0xFFFF0FFF) != CloudTag)
            throw Reject(stage, "unsupported-reparse-tag", info);
    }

    private static AttributeTagInfo ReadInfo(SafeFileHandle handle, string stage)
    {
        int type = GetFileType(handle);
        if (type != FileTypeDisk)
        {
            Trace.TraceWarning("FFmpeg input.{0}.file-type: type={1}", stage, type);
            throw Reject(stage, "not-disk-file");
        }
        if (!GetFileInformationByHandleEx(handle, FileAttributeTagInfoClass, out var info, (uint)sizeof(AttributeTagInfo)))
            throw Win32Failure(stage + ".attributes", Marshal.GetLastPInvokeError());
        return info;
    }

    private static Win32Exception Win32Failure(string stage, int error, uint tag = 0)
    {
        Trace.TraceWarning("FFmpeg input.{0}: win32={1} reparseTag=0x{2:X8}", stage, error, tag);
        return new Win32Exception(error);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct AttributeTagInfo
    {
        internal FileAttributes Attributes;
        internal uint ReparseTag;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct UnicodeString
    {
        internal ushort Length;
        internal ushort MaximumLength;
        internal char* Buffer;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ObjectAttributes
    {
        internal int Length;
        internal IntPtr RootDirectory;
        internal UnicodeString* ObjectName;
        internal uint Attributes;
        internal IntPtr SecurityDescriptor;
        internal IntPtr SecurityQualityOfService;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct IoStatusBlock
    {
        internal IntPtr Status;
        internal UIntPtr Information;
    }

    [DllImport("kernel32.dll", ExactSpelling = true, CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string path, uint access, FileShare shareMode,
        IntPtr security, int disposition, int flags, IntPtr template);

    [DllImport("ntdll.dll", ExactSpelling = true)]
    private static extern int NtCreateFile(out SafeFileHandle handle, uint access, ObjectAttributes* attributes,
        out IoStatusBlock statusBlock, IntPtr allocationSize, uint fileAttributes, FileShare shareMode,
        uint disposition, uint options, IntPtr eaBuffer, uint eaLength);

    [DllImport("ntdll.dll", ExactSpelling = true)]
    private static extern uint RtlNtStatusToDosError(int status);

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool DeviceIoControl(SafeFileHandle handle, uint controlCode, IntPtr input, int inputSize,
        byte* output, int outputSize, out int bytesReturned, IntPtr overlapped);

    [DllImport("kernel32.dll", ExactSpelling = true)]
    private static extern int GetFileType(SafeFileHandle handle);

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileSizeEx(SafeFileHandle handle, out long size);

    [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandleEx(SafeFileHandle handle, int informationClass,
        out AttributeTagInfo info, uint size);

    [DllImport("kernel32.dll", ExactSpelling = true, CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetFinalPathNameByHandleW(SafeFileHandle handle, StringBuilder path, uint size, uint flags);

    [DllImport("kernel32.dll", ExactSpelling = true, CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint QueryDosDeviceW(string deviceName, StringBuilder targetPath, uint size);
}

/// <summary>The selected path does not identify a supported, locally available media file.</summary>
public sealed class UnsupportedLocalMediaPathException : NotSupportedException
{
    internal UnsupportedLocalMediaPathException() : base("Only locally available regular files are supported as local media.") { }
}
