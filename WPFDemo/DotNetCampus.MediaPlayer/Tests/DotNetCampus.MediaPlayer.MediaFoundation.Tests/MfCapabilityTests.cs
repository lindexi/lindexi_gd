using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Win32;

namespace DotNetCampus.MediaPlayer.MediaFoundation.Tests;

[TestClass]
[DoNotParallelize]
public class MfCapabilityTests
{
    /// <summary>调查本机源解析及解码器注册情况，不启动播放。</summary>
    [TestMethod]
    public void RecordCapabilities()
    {
        var root = GetRoot();
        var directory = Path.Combine(root, "Assets", "Video", "Video1");
        string[] samples = Directory.Exists(directory) ? Directory.GetFiles(directory, "*.*") : [];
        if (samples.Length == 0) Assert.Inconclusive($"[MfCapabilities][FindSamples] Path={directory}");
        Array.Sort(samples, StringComparer.OrdinalIgnoreCase);
        var output = Directory.CreateDirectory(Path.Combine(root, "artifacts", "compatibility"));
        using var report = new StreamWriter(Path.Combine(output.FullName, "mf-capabilities.txt")) { AutoFlush = true };
        report.WriteLine($"[MfCapabilities][Start] Os={Environment.OSVersion} Architecture={RuntimeInformation.ProcessArchitecture} Samples={samples.Length}");
        try
        {
            Marshal.ThrowExceptionForHR(MFStartup(0x20070, 0));
            try
            {
                foreach (var path in samples)
                {
                    Resolve(report, path, false);
                    Resolve(report, path, true);
                }
                foreach (var code in new[] { "RV30", "RV40", "FLV1", "S263", "H263", "U263", "I263", "GIF ", "GIF\0", "GIF8" })
                    ProbeFourCc(report, code, false);
                foreach (var code in new[] { "COOK", "MP3 ", "MP3\0", ".mp3" })
                    ProbeFourCc(report, code, true);
                ProbeDecoder(report, "MP3/WaveFormat", new Guid("00000055-0000-0010-8000-00aa00389b71"), true);
                ProbeDecoder(report, "GIF/WicContainer", new Guid("1f8a5601-7d4d-4cbd-9c82-1bc8d4eeb9a5"), false);
                RecordHandlers(report);
            }
            finally { Marshal.ThrowExceptionForHR(MFShutdown()); }
        }
        catch (SystemException ex)
        {
            report.WriteLine($"[MfCapabilities][ProbeFailed] Path={directory} Exception={ex}");
            throw;
        }
    }

    private static string GetRoot([CallerFilePath] string source = "") =>
        Path.GetFullPath(Path.Combine(Path.GetDirectoryName(source)!, "../.."));

    private static unsafe void Resolve(TextWriter report, string path, bool fromStream)
    {
        var action = fromStream ? "CreateObjectFromByteStream" : "CreateObjectFromUrl";
        nint resolver = 0, stream = 0, result = 0, source = 0;
        try
        {
            Marshal.ThrowExceptionForHR(MFCreateSourceResolver(out resolver));
            if (fromStream)
            {
                var open = MFCreateFile(1, 0, 0, path, out stream);
                report.WriteLine($"[MfCapabilities][CreateFile] Path={path} HResult=0x{open:X8}");
                if (open < 0) return;
            }
            int kind = -1;
            int hr;
            const uint mediaSource = 1;
            fixed (char* url = path)
            {
                var table = *(void***)resolver;
                hr = fromStream
                    ? ((delegate* unmanaged[Stdcall]<nint, nint, char*, uint, nint, int*, nint*, int>)table[4])
                        (resolver, stream, url, mediaSource, 0, &kind, &result)
                    : ((delegate* unmanaged[Stdcall]<nint, char*, uint, nint, int*, nint*, int>)table[3])
                        (resolver, url, mediaSource, 0, &kind, &result);
            }
            report.WriteLine($"[MfCapabilities][{action}] Path={path} HResult=0x{hr:X8} ObjectType={kind}");
            if (hr < 0) return;
            var iid = new Guid("279a808d-aec7-40c8-9c6b-a6b492c78a66");
            Marshal.ThrowExceptionForHR(Marshal.QueryInterface(result, in iid, out source));
            // IMFMediaSource::Shutdown 必须先于源和输入流的 Release。
            var shutdown = (delegate* unmanaged[Stdcall]<nint, int>)(*(void***)source)[12];
            Marshal.ThrowExceptionForHR(shutdown(source));
        }
        catch (SystemException ex)
        {
            report.WriteLine($"[MfCapabilities][{action}] Path={path} HResult=0x{ex.HResult:X8} Exception={ex}");
            throw;
        }
        finally
        {
            if (source != 0) Marshal.Release(source);
            if (result != 0) Marshal.Release(result);
            if (stream != 0) Marshal.Release(stream);
            if (resolver != 0) Marshal.Release(resolver);
        }
    }

    private static void ProbeFourCc(TextWriter report, string code, bool audio)
    {
        foreach (var tag in new[] { code.ToUpperInvariant(), code.ToLowerInvariant() })
        {
            var value = BinaryPrimitives.ReadUInt32LittleEndian(Encoding.ASCII.GetBytes(tag));
            var subtype = new Guid($"{value:x8}-0000-0010-8000-00aa00389b71");
            ProbeDecoder(report, tag.Replace("\0", "\\0"), subtype, audio);
        }
    }

    private static unsafe void ProbeDecoder(TextWriter report, string label, Guid subtype, bool audio)
    {
        var category = audio ? new Guid("9ea73fb4-ef7a-4559-8d5d-719d8f0426c7") : new Guid("d6c02d4b-6833-45b4-971a-05a4b04bab91");
        var major = audio ? new Guid("73647561-0000-0010-8000-00aa00389b71") : new Guid("73646976-0000-0010-8000-00aa00389b71");
        var input = new RegisterType(major, subtype);
        const uint allTransforms = 0x3f;
        var hr = MFTEnumEx(category, allTransforms, in input, 0, out var array, out var count);
        try
        {
            report.WriteLine($"[MfCapabilities][MftEnumEx] Codec='{label}' Subtype={subtype} HResult=0x{hr:X8} Count={count}");
            Marshal.ThrowExceptionForHR(hr);
            for (uint i = 0; i < count; i++)
            {
                var activate = ((nint*)array)[i];
                var key = new Guid("314ffbae-5b41-4c95-9c19-4e7d586face3");
                var getName = (delegate* unmanaged[Stdcall]<nint, Guid*, nint*, uint*, int>)(*(void***)activate)[13];
                nint name = 0;
                try
                {
                    uint length;
                    var status = getName(activate, &key, &name, &length);
                    report.WriteLine($"[MfCapabilities][DecoderName] Codec='{label}' HResult=0x{status:X8} Name={Marshal.PtrToStringUni(name)}");
                }
                finally { Marshal.FreeCoTaskMem(name); }
            }
        }
        finally
        {
            if (array != 0)
            {
                for (uint i = 0; i < count; i++) Marshal.Release(((nint*)array)[i]);
                Marshal.FreeCoTaskMem(array);
            }
        }
    }

    private static void RecordHandlers(TextWriter report)
    {
        const string path = @"SOFTWARE\Microsoft\Windows Media Foundation\ByteStreamHandlers";
        foreach (var hive in new[] { Registry.LocalMachine, Registry.CurrentUser })
        {
            using var handlers = hive.OpenSubKey(path);
            report.WriteLine($"[MfCapabilities][ByteStreamHandlers] Path={hive.Name}\\{path} Count={handlers?.SubKeyCount ?? 0}");
            if (handlers == null) continue;
            foreach (var key in handlers.GetSubKeyNames())
            {
                using var handler = handlers.OpenSubKey(key);
                if (handler == null) continue;
                foreach (var id in handler.GetValueNames())
                    report.WriteLine($"[MfCapabilities][ByteStreamHandler] Type={key} Clsid={id} Name={handler.GetValue(id)}");
            }
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private readonly struct RegisterType(Guid major, Guid subtype)
    {
        internal readonly Guid Major = major;
        internal readonly Guid Subtype = subtype;
    }

    [DllImport("mfplat.dll")]
    private static extern int MFStartup(uint version, uint flags);
    [DllImport("mfplat.dll")]
    private static extern int MFShutdown();
    [DllImport("mf.dll")]
    private static extern int MFCreateSourceResolver(out nint resolver);
    [DllImport("mfplat.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int MFCreateFile(int access, int mode, int flags, string path, out nint stream);
    [DllImport("mfplat.dll")]
    private static extern int MFTEnumEx(Guid category, uint flags, in RegisterType input, nint output, out nint array, out uint count);
}
