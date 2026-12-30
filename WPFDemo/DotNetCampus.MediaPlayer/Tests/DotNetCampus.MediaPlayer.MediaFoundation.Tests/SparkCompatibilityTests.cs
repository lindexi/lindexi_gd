using System.Buffers.Binary;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace DotNetCampus.MediaPlayer.MediaFoundation.Tests;

[TestClass, DoNotParallelize]
public unsafe class SparkCompatibilityTests
{
    private sealed record Picture(long Time, int Width, int Height, string Mode, byte[] Raw, byte[] Converted);
    private TextWriter _report = TextWriter.Null;

    /// <summary>以独立的 Mpeg4s MFT 实例比较 Spark 原包和仅替换图像头的包。</summary>
    [TestMethod]
    public void RecordSparkCompatibility()
    {
        var root = Root();
        var directory = Directory.CreateDirectory(Path.Combine(root, "artifacts", "compatibility"));
        using var report = new StreamWriter(Path.Combine(directory.FullName, "spark.txt")) { AutoFlush = true };
        _report = report;
        try
        {
            var pictures = ReadPictures(Path.Combine(root, "Assets", "Video", "Video1", "8.flv"));
            Assert.IsTrue(pictures.Count >= 2);
            Check("MfStartup", MFStartup(0x20070, 0));
            try
            {
                foreach (var convert in new[] { false, true })
                {
                    var attempted = false;
                    foreach (var codec in new[] { "H263", "h263", "MP4V" })
                        attempted |= Probe(pictures, codec, convert);
                    Assert.IsTrue(attempted, "No ProcessInput attempt");
                }
            }
            finally { Check("MfShutdown", MFShutdown()); }
        }
        catch (SystemException ex)
        {
            Log("ProbeFailed", ex.ToString());
            throw;
        }
    }

    private static string Root([CallerFilePath] string file = "") => Path.GetFullPath(Path.Combine(file, "../../.."));

    private void Log(string operation, string data)
    {
        var message = $"[Spark][{operation}] {data}";
        Trace.WriteLine(message);
        _report.WriteLine(message);
    }

    private List<Picture> ReadPictures(string path)
    {
        Log("Open", $"Path={path} Os={Environment.OSVersion} Architecture={RuntimeInformation.ProcessArchitecture}");
        using var stream = File.OpenRead(path);
        Span<byte> tag = stackalloc byte[11];
        stream.ReadExactly(tag[..9]);
        if (!tag[..3].SequenceEqual("FLV"u8)) throw new InvalidDataException();
        stream.Position = BinaryPrimitives.ReadUInt32BigEndian(tag[5..]);
        var pictures = new List<Picture>();
        while (pictures.Count < 12 && stream.Position + 4 < stream.Length)
        {
            stream.Position += 4;
            stream.ReadExactly(tag);
            var size = BinaryPrimitives.ReadInt32BigEndian(tag) & 0xffffff;
            if (stream.Position + size > stream.Length) throw new EndOfStreamException();
            if (tag[0] != 9 || size < 2) { stream.Position += size; continue; }
            var flags = stream.ReadByte();
            if ((flags & 15) != 2 || flags >> 4 == 5) { stream.Position += size - 1; continue; }
            var time = (BinaryPrimitives.ReadUInt32BigEndian(tag[4..]) >> 8) | ((uint)tag[7] << 24);
            var raw = new byte[size - 1];
            stream.ReadExactly(raw);
            pictures.Add(ConvertHeader(raw, time));
        }
        return pictures;
    }

    private Picture ConvertHeader(byte[] raw, long time)
    {
        var output = new byte[raw.Length + 12];
        int read = 0, written = 0;
        int Read(int count)
        {
            if (read + count > raw.Length * 8) throw new InvalidDataException();
            var value = 0;
            while (count-- > 0) value = (value << 1) | ((raw[read / 8] >> (7 - read++ % 8)) & 1);
            return value;
        }
        void Write(int value, int count)
        {
            while (count-- > 0)
            {
                output[written / 8] |= (byte)(((value >> count) & 1) << (7 - written % 8));
                written++;
            }
        }

        if (Read(17) != 1) throw new InvalidDataException();
        int version = Read(5), reference = Read(8);
        var (width, height) = Read(3) switch
        {
            0 => (Read(8), Read(8)), 1 => (Read(16), Read(16)), 2 => (352, 288),
            3 => (176, 144), 4 => (128, 96), 5 => (320, 240), 6 => (160, 120),
            _ => throw new InvalidDataException()
        };
        int type = Read(2), filter = Read(1), quantizer = Read(5);
        while (Read(1) != 0) Read(8);
        if (type == 3 || quantizer == 0 || version > 1) throw new InvalidDataException();
        var format = (width, height) switch
        {
            (128, 96) => 1, (176, 144) => 2, (352, 288) => 3, (704, 576) => 4, (1408, 1152) => 5, _ => 7
        };
        var mode = format == 7 ? "H263Plus" : "Baseline";
        Write(32, 22);
        Write(reference, 8);
        Write(128 | format, 8); // PTYPE marker and source format; no optional coding tools.
        if (format == 7)
        {
            if (width is < 4 or > 2048 || height is < 4 or > 2044 || (width | height) % 4 != 0)
                throw new NotSupportedException($"{width}x{height}");
            Write(1, 3); // UFEP, OPPTYPE, MPPTYPE, CPM, CPFMT.
            Write((6 << 15) | 8, 18);
            Write((type == 0 ? 0 : 64) | 1, 9);
            Write(0, 1);
            Write(1, 4);
            Write(width / 4 - 1, 9);
            Write(1, 1);
            Write(height / 4, 9);
        }
        else Write(type == 0 ? 0 : 16, 5);
        Write(quantizer, 5);
        Write(0, format == 7 ? 1 : 2); // PEI; baseline also has CPM after PQUANT.
        Log("PictureHeader", $"TimeMs={time} Size={width}x{height} Version={version} Type={type} Filter={filter} Quantizer={quantizer} Mode={mode} Bits={read}->{written} Payload=Unchanged");
        while (read < raw.Length * 8) Write(Read(1), 1);
        return new(time * 10000, width, height, mode, raw, output[..((written + 7) / 8)]);
    }

    private bool Probe(List<Picture> pictures, string codec, bool convert)
    {
        var first = pictures[0];
        var mode = convert ? first.Mode : "Raw";
        Log("Start", $"Mode={mode} Codec={codec}");
        nint decoder = 0, input = 0;
        int attempts = 0, accepted = 0, frames = 0;
        try
        {
            Check("CoCreateInstance", CoCreateInstance(new("5686a0d9-fe39-409f-9dff-3fdbc849f9f5"), 0, 1,
                new("bf94c121-5b05-4e6f-8000-ba598961414d"), out decoder));
            Check("CreateMediaType", MFCreateMediaType(out input));
            var set = (delegate* unmanaged[Stdcall]<nint, Guid*, Guid*, int>)Table(input)[24];
            var major = new Guid("48eba18e-f8c9-4687-bf11-0a74c9f96a8f");
            var video = new Guid("73646976-0000-0010-8000-00aa00389b71");
            var subtype = new Guid("f7e34c9a-42e8-4714-b74b-cb29d72c35e5");
            var fourCc = BinaryPrimitives.ReadUInt32LittleEndian(Encoding.ASCII.GetBytes(codec));
            var compression = new Guid($"{fourCc:x8}-0000-0010-8000-00aa00389b71");
            Check("SetMajorType", set(input, &major, &video));
            Check("SetSubtype", set(input, &subtype, &compression));
            var size = new Guid("1652c33d-d6b2-4012-b834-72030849a37d");
            var rate = new Guid("c459a2e8-3d2c-4e44-b132-fee5156c7bb0");
            var duration = Math.Max(1, pictures[1].Time - first.Time);
            var pair = (delegate* unmanaged[Stdcall]<nint, Guid*, long, int>)Table(input)[22];
            Check("SetFrameSize", pair(input, &size, ((long)first.Width << 32) | (uint)first.Height));
            Check("SetFrameRate", pair(input, &rate, (1000L << 32) | Math.Max(1, duration / 10000)));
            var table = Table(decoder);
            Check("SetInputType", ((delegate* unmanaged[Stdcall]<nint, int, nint, int, int>)table[15])(decoder, 0, input, 0));
            SetOutput(decoder);
            var message = (delegate* unmanaged[Stdcall]<nint, int, nint, int>)table[23];
            Check("BeginStreaming", message(decoder, 0x10000000, 0));
            Check("StartOfStream", message(decoder, 0x10000003, 0));
            foreach (var picture in pictures)
            {
                var bytes = convert ? picture.Converted : picture.Raw;
                var sample = CreateSample(bytes.Length, 0, bytes);
                try
                {
                    Check("SetSampleTime", ((delegate* unmanaged[Stdcall]<nint, long, int>)Table(sample)[36])(sample, picture.Time));
                    Check("SetSampleDuration", ((delegate* unmanaged[Stdcall]<nint, long, int>)Table(sample)[38])(sample, duration));
                    attempts++;
                    Check("ProcessInput", ((delegate* unmanaged[Stdcall]<nint, int, nint, int, int>)table[24])(decoder, 0, sample, 0));
                    accepted++;
                }
                finally { Release(sample); }
                Receive(decoder, first, ref frames);
            }
            Check("EndOfStream", message(decoder, 0x10000002, 0));
            Check("Drain", message(decoder, 1, 0));
            Receive(decoder, first, ref frames);
        }
        catch (COMException ex) { Log("Rejected", ex.Message); }
        finally
        {
            Release(input);
            Release(decoder);
            Log("Result", $"Mode={mode} Codec={codec} Attempts={attempts} Accepted={accepted} NonUniformFrames={frames}");
        }
        return attempts > 0;
    }

    private void SetOutput(nint decoder)
    {
        nint type = 0;
        try
        {
            Check("GetOutputAvailableType", ((delegate* unmanaged[Stdcall]<nint, int, int, nint*, int>)Table(decoder)[14])(decoder, 0, 0, &type));
            Check("SetOutputType", ((delegate* unmanaged[Stdcall]<nint, int, nint, int, int>)Table(decoder)[16])(decoder, 0, type, 0));
        }
        finally { Release(type); }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Output { internal int Id; internal nint Sample; internal int Status; internal nint Events; }

    private void Receive(nint decoder, Picture first, ref int frames)
    {
        int* info = stackalloc int[3];
        for (var i = 0; i < 32; i++)
        {
            Check("GetOutputStreamInfo", ((delegate* unmanaged[Stdcall]<nint, int, int*, int>)Table(decoder)[7])(decoder, 0, info));
            var supplied = (info[0] & 0x300) != 0 ? 0 : CreateSample(info[1], info[2], null);
            var output = new Output { Sample = supplied };
            nint buffer = 0;
            try
            {
                int status;
                var hr = ((delegate* unmanaged[Stdcall]<nint, int, int, Output*, int*, int>)Table(decoder)[25])(decoder, 0, 1, &output, &status);
                Log("ProcessOutput", $"HResult=0x{hr:X8} Status=0x{output.Status:X8}");
                if (hr == unchecked((int)0xc00d6d72)) return;
                if (hr == unchecked((int)0xc00d6d61)) { SetOutput(decoder); continue; }
                if (hr < 0) throw new COMException("ProcessOutput", hr);
                if (output.Sample == 0 || (output.Status & 0x300) == 0x300) return;
                Check("ConvertToContiguousBuffer", ((delegate* unmanaged[Stdcall]<nint, nint*, int>)Table(output.Sample)[41])(output.Sample, &buffer));
                byte* data;
                int length;
                Check("LockOutput", ((delegate* unmanaged[Stdcall]<nint, byte**, int*, int*, int>)Table(buffer)[3])(buffer, &data, null, &length));
                try
                {
                    var pixels = checked(first.Width * first.Height);
                    var y = new ReadOnlySpan<byte>(data, Math.Min(length, pixels));
                    var valid = length >= pixels * 3 / 2 && y.ContainsAnyExcept(y[0]);
                    Log("Frame", $"Bytes={length} NonUniformLuma={valid}");
                    if (valid) frames++;
                }
                finally { Unlock(buffer); }
            }
            finally
            {
                Release(buffer);
                Release(output.Events);
                if (output.Sample != supplied) Release(output.Sample);
                Release(supplied);
            }
        }
        throw new InvalidOperationException("ProcessOutput loop");
    }

    private nint CreateSample(int size, int alignment, byte[]? bytes)
    {
        nint sample = 0, buffer = 0;
        try
        {
            Check("CreateSample", MFCreateSample(out sample));
            Check("CreateBuffer", MFCreateAlignedMemoryBuffer(size, alignment, out buffer));
            if (bytes != null)
            {
                nint data;
                Check("LockInput", ((delegate* unmanaged[Stdcall]<nint, nint*, int*, int*, int>)Table(buffer)[3])(buffer, &data, null, null));
                try { Marshal.Copy(bytes, 0, data, size); }
                finally { Unlock(buffer); }
                Check("SetCurrentLength", ((delegate* unmanaged[Stdcall]<nint, int, int>)Table(buffer)[6])(buffer, size));
            }
            Check("AddBuffer", ((delegate* unmanaged[Stdcall]<nint, nint, int>)Table(sample)[42])(sample, buffer));
            return sample;
        }
        catch { Release(sample); throw; }
        finally { Release(buffer); }
    }

    private void Unlock(nint buffer) => Check("Unlock", ((delegate* unmanaged[Stdcall]<nint, int>)Table(buffer)[4])(buffer));
    private static void** Table(nint value) => *(void***)value;
    private static void Release(nint value) { if (value != 0) Marshal.Release(value); }
    private void Check(string operation, int hr)
    {
        Log(operation, $"HResult=0x{hr:X8}");
        if (hr < 0) throw new COMException(operation, hr);
    }

    [DllImport("ole32.dll")] private static extern int CoCreateInstance(in Guid clsid, nint outer, int context, in Guid iid, out nint instance);
    [DllImport("mfplat.dll")] private static extern int MFStartup(int version, int flags);
    [DllImport("mfplat.dll")] private static extern int MFShutdown();
    [DllImport("mfplat.dll")] private static extern int MFCreateMediaType(out nint type);
    [DllImport("mfplat.dll")] private static extern int MFCreateSample(out nint sample);
    [DllImport("mfplat.dll")] private static extern int MFCreateAlignedMemoryBuffer(int size, int alignment, out nint buffer);
}
