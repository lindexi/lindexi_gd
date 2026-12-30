using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace DotNetCampus.MediaPlayer.MediaFoundation.Tests;

[TestClass, DoNotParallelize]
public class CompatibilityAudioTests
{
    private const uint AudioStream = 0xFFFFFFFD;
    private static readonly Guid Subtype = new("F7E34C9A-42E8-4714-B74B-CB29D72C35E5");
    private static readonly Guid Pcm = new("00000001-0000-0010-8000-00AA00389B71");

    /// <summary>验证兼容转换最终交付的 MP4，而非中间提取的 MP3。</summary>
    [TestMethod]
    [DataRow("8.flv")]
    [DataRow("12.swf")]
    public void ConvertedMovieContainsAudibleAac(string name)
    {
        var path = SamplePath(name);
        if (!File.Exists(path)) Assert.Inconclusive($"Missing sample: {path}");
        var type = typeof(MediaEngineSession).Assembly.GetType("DotNetCampus.MediaPlayer.MediaFoundation.CompatibilitySource", true)!;
        var convert = type.GetMethod("ConvertFile", BindingFlags.Static | BindingFlags.NonPublic)!
            .CreateDelegate<Func<string, CancellationToken, string?>>();
        var output = convert(path, CancellationToken.None);
        Assert.IsNotNull(output);
        try
        {
            Check(MFStartup(0x20070, 0));
            try
            {
                Check(MFCreateSourceReaderFromURL(output, 0, out var reader));
                try { VerifyAudio(reader, name); }
                finally { Marshal.Release(reader); }
            }
            finally { Check(MFShutdown()); }
        }
        finally { File.Delete(output); }
    }

    private static string SamplePath(string name, [CallerFilePath] string file = "") =>
        Path.GetFullPath(Path.Combine(file, "../../..", "Assets", "Video", "Video1", name));

    private static void VerifyAudio(nint reader, string name)
    {
        Check(Method<GetNativeType>(reader, 5)(reader, AudioStream, 0, out var native));
        try
        {
            Check(Method<GetGuid>(native, 10)(native, Subtype, out var codec));
            Assert.AreEqual(new Guid("00001610-0000-0010-8000-00AA00389B71"), codec);
        }
        finally { Marshal.Release(native); }

        var select = Method<SelectStream>(reader, 4);
        Check(select(reader, 0xFFFFFFFE, 0));
        Check(select(reader, AudioStream, 1));
        Check(MFCreateMediaType(out var pcm));
        try
        {
            var set = Method<SetGuid>(pcm, 24);
            Check(set(pcm, new Guid("48EBA18E-F8C9-4687-BF11-0A74C9F96A8F"), new Guid("73647561-0000-0010-8000-00AA00389B71")));
            Check(set(pcm, Subtype, Pcm));
            Check(Method<SetType>(reader, 7)(reader, AudioStream, 0, pcm));
        }
        finally { Marshal.Release(pcm); }

        Check(Method<GetTypeAtStream>(reader, 6)(reader, AudioStream, out var decoded));
        uint bytesPerSecond;
        try
        {
            var get = Method<GetUInt32>(decoded, 7);
            Check(get(decoded, new Guid("F2DEB57F-40FA-4764-AA33-ED4F2D1FF669"), out var bits));
            Assert.AreEqual(16u, bits);
            Check(get(decoded, new Guid("1AAB75C8-CFEF-451C-AB95-AC034B8E1731"), out bytesPerSecond));
            Assert.IsGreaterThan(0u, bytesPerSecond);
        }
        finally { Marshal.Release(decoded); }

        var read = Method<ReadSample>(reader, 9);
        long bytes = 0, end = 0;
        int peak = 0;
        short[] samples = [];
        while (true)
        {
            Check(read(reader, AudioStream, 0, out _, out var flags, out var time, out var sample));
            if (sample != 0)
            {
                try
                {
                    Check(Method<GetBuffer>(sample, 41)(sample, out var buffer));
                    try
                    {
                        Check(Method<LockBuffer>(buffer, 3)(buffer, out var data, out _, out var length));
                        try
                        {
                            int count = checked((int)length) / 2;
                            if (samples.Length < count) samples = new short[count];
                            Marshal.Copy(data, samples, 0, count);
                            for (int i = 0; i < count; i++) peak = Math.Max(peak, Math.Abs((int)samples[i]));
                            bytes += length;
                            end = time + length * TimeSpan.TicksPerSecond / bytesPerSecond;
                        }
                        finally { Check(Method<UnlockBuffer>(buffer, 4)(buffer)); }
                    }
                    finally { Marshal.Release(buffer); }
                }
                finally { Marshal.Release(sample); }
            }
            Assert.AreEqual(0u, flags & 0x21);
            if ((flags & 2) != 0) break;
        }
        double seconds = (double)bytes / bytesPerSecond;
        Console.WriteLine($"[CompatibilityAudio][Decode] File={name} Codec=AAC Seconds={seconds:F3} End={TimeSpan.FromTicks(end)} Peak={peak}");
        Assert.IsGreaterThan(32, peak);
        Assert.IsGreaterThan(0.1, seconds);
        Assert.AreEqual(seconds, TimeSpan.FromTicks(end).TotalSeconds, 0.1);
    }

    // SDK 虚表槽位包括 IUnknown 和继承的 IMFAttributes，独立于产品互操作声明。
    private static T Method<T>(nint instance, int slot) where T : Delegate =>
        Marshal.GetDelegateForFunctionPointer<T>(Marshal.ReadIntPtr(Marshal.ReadIntPtr(instance), slot * IntPtr.Size));

    private static void Check(int hr, [CallerArgumentExpression(nameof(hr))] string operation = "")
    {
        if (hr < 0) throw new COMException($"{operation}: 0x{hr:X8}", hr);
    }

    private delegate int SelectStream(nint self, uint stream, int selected);
    private delegate int GetNativeType(nint self, uint stream, uint index, out nint type);
    private delegate int GetTypeAtStream(nint self, uint stream, out nint type);
    private delegate int SetType(nint self, uint stream, nint reserved, nint type);
    private delegate int ReadSample(nint self, uint stream, uint control, out uint actual, out uint flags, out long time, out nint sample);
    private delegate int GetGuid(nint self, in Guid key, out Guid value);
    private delegate int SetGuid(nint self, in Guid key, in Guid value);
    private delegate int GetUInt32(nint self, in Guid key, out uint value);
    private delegate int GetBuffer(nint self, out nint buffer);
    private delegate int LockBuffer(nint self, out nint data, out uint capacity, out uint length);
    private delegate int UnlockBuffer(nint self);

    [DllImport("mfplat.dll")] private static extern int MFStartup(uint version, uint flags);
    [DllImport("mfplat.dll")] private static extern int MFShutdown();
    [DllImport("mfplat.dll")] private static extern int MFCreateMediaType(out nint type);
    [DllImport("mfreadwrite.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int MFCreateSourceReaderFromURL(string url, nint attributes, out nint reader);
}
