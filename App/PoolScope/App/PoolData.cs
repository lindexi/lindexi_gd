#nullable enable

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security;
using System.Text;
using Microsoft.Win32;

namespace PoolScope;

internal readonly record struct PoolKey(string Tag, bool Paged);
internal readonly record struct PoolValue(long Bytes, uint Allocs, uint Frees);
internal sealed record DriverCandidate(string Name, string State, string Path, string Description = "");

[SupportedOSPlatform("windows")]
internal static class PoolData
{
    private const int SystemPoolTagInformation = 22;
    private const int StatusInfoLengthMismatch = unchecked((int)0xC0000004);
    private const int StatusBufferTooSmall = unchecked((int)0xC0000023);
    private const int MaxPoolBuffer = 16 * 1024 * 1024;
    private const uint DriverServiceTypes = 0x00000003;
    private const string UnknownState = "未知";

    internal static Dictionary<PoolKey, PoolValue> Read()
    {
        for (var capacity = 64 * 1024; ;)
        {
            var buffer = Marshal.AllocHGlobal(capacity);
            try
            {
                var status = NtQuerySystemInformation(SystemPoolTagInformation, buffer, capacity, out var length);
                if (status is StatusInfoLengthMismatch or StatusBufferTooSmall)
                {
                    if (length > MaxPoolBuffer || capacity == MaxPoolBuffer)
                        throw new InvalidOperationException($"内核池标签查询缓冲区已达上限（{MaxPoolBuffer} 字节，返回长度 {length}，NTSTATUS 0x{status:X8}）。");

                    capacity = Math.Min(MaxPoolBuffer, Math.Max(capacity * 2, length));
                    continue;
                }

                if (status < 0)
                    throw new InvalidOperationException($"NtQuerySystemInformation(22) 查询失败：NTSTATUS 0x{status:X8}。");

                return ParsePoolTags(buffer, capacity, length);
            }
            finally
            {
                Marshal.FreeHGlobal(buffer);
            }
        }
    }

    private static Dictionary<PoolKey, PoolValue> ParsePoolTags(nint buffer, int capacity, int length)
    {
        // 首个原生条目在计数之后按指针大小对齐。
        var offset = IntPtr.Size;
        if (length < offset || length > capacity)
            throw new InvalidDataException($"内核池标签响应长度无效：{length} 字节（缓冲区 {capacity} 字节）。");

        var size = Marshal.SizeOf<NativePoolTag>();
        var count = Marshal.ReadInt32(buffer);
        if (count < 0 || count > (length - offset) / size)
            throw new InvalidDataException($"内核池标签响应的条目数无效：{count}（响应长度 {length} 字节）。");

        var result = new Dictionary<PoolKey, PoolValue>();
        Span<byte> tagBytes = stackalloc byte[sizeof(uint)];
        for (var index = 0; index < count; index++)
        {
            var row = Marshal.PtrToStructure<NativePoolTag>(buffer + offset + index * size);
            BitConverter.TryWriteBytes(tagBytes, row.Tag);
            var tag = Encoding.Latin1.GetString(tagBytes);
            AddPoolValue(result, new PoolKey(tag, true), row.PagedBytes, row.PagedAllocs, row.PagedFrees);
            AddPoolValue(result, new PoolKey(tag, false), row.NonPagedBytes, row.NonPagedAllocs, row.NonPagedFrees);
        }

        return result;
    }

    private static void AddPoolValue(Dictionary<PoolKey, PoolValue> result, PoolKey key, nuint bytes, uint allocs, uint frees)
    {
        if (bytes == 0 && allocs == 0 && frees == 0)
            return;

        if ((ulong)bytes > long.MaxValue)
            throw new InvalidDataException($"内核池标签 {key.Tag} 的字节数超出 Int64 范围：{bytes}。");

        if (!result.TryAdd(key, new PoolValue((long)bytes, allocs, frees)))
            throw new InvalidDataException($"内核池标签响应包含重复条目：{key.Tag}（{(key.Paged ? "分页" : "非分页")}）。");
    }

    internal static IReadOnlyList<DriverCandidate> FindDrivers(string tag)
    {
        ArgumentNullException.ThrowIfNull(tag);
        if (tag.Length != sizeof(uint) || tag[0] > byte.MaxValue || tag[1] > byte.MaxValue ||
            tag[2] > byte.MaxValue || tag[3] > byte.MaxValue)
            throw new ArgumentException("池标签必须恰好包含四个可表示为单字节的字符。", nameof(tag));

        var known = PoolTagCatalog.Find(tag);
        // 这些标签的字节序列容易误命中，扫描结果不能作为归属线索。
        if (tag is "File" or "Toke" or "Cont" or "Pool" or "MmCa")
            return known is null ? [] : [known];

        var result = ScanDrivers(tag);
        if (known is not null)
            result.Insert(0, known);

        return result;
    }

    private static List<DriverCandidate> ScanDrivers(string tag)
    {
        var result = new List<DriverCandidate>();
        var states = ReadDriverStates();
        var needle = Encoding.Latin1.GetBytes(tag);
        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        var matches = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase);
        var scanBuffer = new byte[64 * 1024];
        try
        {
            using var services = Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Services", writable: false);
            if (services is null)
                return result;

            foreach (var name in services.GetSubKeyNames())
            {
                try
                {
                    using var driver = services.OpenSubKey(name, writable: false);
                    if (driver is null || driver.GetValue("Type") is not int type || (type & DriverServiceTypes) == 0)
                        continue;

                    var image = driver.GetValue("ImagePath") as string;
                    var path = ResolveImagePath(string.IsNullOrWhiteSpace(image) ? $@"System32\drivers\{name}.sys" : image, windows);
                    if (path is null)
                        continue;

                    if (!matches.TryGetValue(path, out var matched))
                    {
                        matched = ContainsTag(path, needle, scanBuffer);
                        matches.Add(path, matched);
                    }

                    // 字节序列也可能来自字符串或调试信息，不能据此确认分配者。
                    if (matched)
                        result.Add(new DriverCandidate(name, states.GetValueOrDefault(name, UnknownState), path));
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException or ArgumentException or NotSupportedException)
                {
                    Trace.TraceWarning("跳过驱动服务 {0}：{1}", name, ex.Message);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException)
        {
            Trace.TraceWarning("无法读取驱动服务注册表：{0}", ex.Message);
        }

        result.Sort((left, right) => StringComparer.OrdinalIgnoreCase.Compare(left.Name, right.Name));
        return result;
    }

    private static string? ResolveImagePath(string image, string windows)
    {
        image = Environment.ExpandEnvironmentVariables(image.Trim());
        if (image.StartsWith('"'))
        {
            var end = image.IndexOf('"', 1);
            if (end < 0)
                return null;
            image = image[1..end];
        }

        const string ntPrefix = @"\??\";
        const string systemRootPrefix = @"\SystemRoot\";
        if (image.StartsWith(ntPrefix, StringComparison.Ordinal))
        {
            image = image[ntPrefix.Length..];
            if (!Path.IsPathFullyQualified(image))
                return null;
        }
        if (image.StartsWith(systemRootPrefix, StringComparison.OrdinalIgnoreCase))
            image = image[systemRootPrefix.Length..];

        if (string.IsNullOrWhiteSpace(image) || !Path.IsPathFullyQualified(windows))
            return null;

        var path = Path.GetFullPath(image, windows);
        // 只读本地盘符路径，不打开 UNC 路径或设备命名空间。
        return path.Length >= 3 && char.IsAsciiLetter(path[0]) && path[1] == ':' && path[2] == '\\' ? path : null;
    }

    private static bool ContainsTag(string path, ReadOnlySpan<byte> needle, byte[] buffer)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete, bufferSize: 1, options: FileOptions.SequentialScan);
        var overlap = 0;
        int read;
        while ((read = stream.Read(buffer.AsSpan(overlap))) != 0)
        {
            var data = buffer.AsSpan(0, overlap + read);
            if (data.IndexOf(needle) >= 0)
                return true;

            overlap = Math.Min(needle.Length - 1, data.Length);
            data[^overlap..].CopyTo(buffer);
        }

        return false;
    }

    private static Dictionary<string, string> ReadDriverStates()
    {
        const uint enumerateService = 0x0004;
        const uint allStates = 0x0003;
        const int processInfo = 0;
        const int moreData = 234;
        const int capacity = 256 * 1024;
        var result = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var manager = OpenSCManagerW(0, 0, enumerateService);
        if (manager == 0)
        {
            Trace.TraceWarning("无法打开服务控制管理器：Win32 {0}", Marshal.GetLastPInvokeError());
            return result;
        }

        nint buffer = 0;
        try
        {
            buffer = Marshal.AllocHGlobal(capacity);
            var size = Marshal.SizeOf<ServiceEntry>();
            var resume = 0u;
            while (true)
            {
                var previousResume = resume;
                var ok = EnumServicesStatusExW(manager, processInfo, DriverServiceTypes, allStates,
                    buffer, capacity, out _, out var count, ref resume, 0);
                var error = ok ? 0 : Marshal.GetLastPInvokeError();
                if (error is not (0 or moreData) || count > capacity / size)
                {
                    Trace.TraceWarning("无法枚举驱动服务状态：Win32 {0}，返回条目数 {1}", error, count);
                    break;
                }

                for (var index = 0; index < count; index++)
                {
                    var entry = Marshal.PtrToStructure<ServiceEntry>(buffer + index * size);
                    if (Marshal.PtrToStringUni(entry.Name) is { } name)
                        result[name] = FormatState(entry.State);
                }

                if (ok || resume == 0 || resume == previousResume)
                    break;
            }
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
            CloseServiceHandle(manager);
        }

        return result;
    }

    private static string FormatState(uint state) => state switch
    {
        1 => "已停止",
        2 => "正在启动",
        3 => "正在停止",
        4 => "运行中",
        5 => "正在继续",
        6 => "正在暂停",
        7 => "已暂停",
        _ => UnknownState
    };

    [StructLayout(LayoutKind.Sequential)]
    private struct NativePoolTag
    {
        internal uint Tag, PagedAllocs, PagedFrees;
        internal nuint PagedBytes;
        internal uint NonPagedAllocs, NonPagedFrees;
        internal nuint NonPagedBytes;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ServiceEntry
    {
        internal nint Name, DisplayName;
        internal uint Type, State, ControlsAccepted, Win32ExitCode, ExitCode, CheckPoint, WaitHint, Pid, Flags;
    }

    [DllImport("ntdll.dll", ExactSpelling = true)]
    private static extern int NtQuerySystemInformation(int informationClass, nint buffer, int capacity, out int length);

    [DllImport("advapi32.dll", ExactSpelling = true, SetLastError = true)]
    private static extern nint OpenSCManagerW(nint machine, nint database, uint access);

    [DllImport("advapi32.dll", ExactSpelling = true, SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool EnumServicesStatusExW(nint manager, int level, uint type, uint state, nint buffer,
        int capacity, out uint bytesNeeded, out uint returned, ref uint resume, nint group);

    [DllImport("advapi32.dll", ExactSpelling = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool CloseServiceHandle(nint manager);
}
