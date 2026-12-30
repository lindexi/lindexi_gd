using System.Buffers.Binary;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.InteropServices.ComTypes;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using Microsoft.Win32;

namespace DotNetCampus.MediaPlayer.MediaFoundation.Tests;

[TestClass, DoNotParallelize]
public class WindowsCodecTests
{
    private static readonly Regex Candidate = new(
        @"real[ ._-]?(media|video|audio|player|networks|alternative|one)|helix|rv30|rv40|cook|sorenson|spark|flv|s263|rmvb|pncrt|drv[34]3260",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    /// <summary>只枚举注册声明，不实例化候选滤镜或解码器。</summary>
    [TestMethod]
    public void RecordWindowsCodecs()
    {
        var output = Directory.CreateDirectory(Path.Combine(Root(), "artifacts", "compatibility"));
        using var report = new StreamWriter(Path.Combine(output.FullName, "windows-codecs.txt")) { AutoFlush = true };
        report.WriteLine($"[WindowsCodecs][Start] Architecture={RuntimeInformation.ProcessArchitecture} RegistrationOnly=True");
        try
        {
            if (Environment.Is64BitOperatingSystem) Scan(report, RegistryView.Registry64);
            Scan(report, RegistryView.Registry32);
            var mapper = (IFilterMapper2)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("cda42200-bd88-11d0-bd4e-00a0c911ce86"), true)!)!;
            var startup = MFStartup(0x20070, 1);
            try
            {
                Marshal.ThrowExceptionForHR(startup);
                ProbeFilters(report, mapper, "RealMedia", new Guid("e436eb83-524f-11ce-9f53-0020af0ba770"),
                    new Guid("57428ec6-c2b2-44a2-901c-896098eff080"));
                foreach (var code in new[] { "RV30", "rv30", "RV40", "rv40", "cook", "COOK", "FLV1", "flv1", "S263", "s263", "H263" })
                {
                    var audio = code.Equals("cook", StringComparison.OrdinalIgnoreCase);
                    var major = new Guid(audio ? "73647561-0000-0010-8000-00aa00389b71" : "73646976-0000-0010-8000-00aa00389b71");
                    var fourCc = BinaryPrimitives.ReadUInt32LittleEndian(Encoding.ASCII.GetBytes(code));
                    var subtype = new Guid($"{fourCc:x8}-0000-0010-8000-00aa00389b71");
                    ProbeFilters(report, mapper, code, major, subtype);
                    ProbeTransforms(report, code, major, subtype, audio);
                }
            }
            finally
            {
                Marshal.ReleaseComObject(mapper);
                if (startup >= 0) Marshal.ThrowExceptionForHR(MFShutdown());
            }
        }
        catch (SystemException ex)
        {
            report.WriteLine($"[WindowsCodecs][ProbeFailed] Exception={ex}");
            throw;
        }
    }

    private static string Root([CallerFilePath] string file = "") => Path.GetFullPath(Path.Combine(file, "../../.."));

    private static void Scan(TextWriter report, RegistryView view)
    {
        using var classes = RegistryKey.OpenBaseKey(RegistryHive.ClassesRoot, view);
        ScanNames(classes, @"CLSID\{083863F1-70DE-11D0-BD40-00A0C911CE86}\Instance", "DirectShow", "FriendlyName", "CLSID");
        ScanNames(classes, @"Media Type\Extensions", "MediaType", "Source Filter", "SubType");
        ScanNames(classes, "", "MediaClass", "");
        foreach (var hive in new[] { RegistryHive.LocalMachine, RegistryHive.CurrentUser })
        {
            using var root = RegistryKey.OpenBaseKey(hive, view);
            ScanNames(root, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall", "InstalledProduct", "DisplayName", "Publisher");
            ScanNames(root, @"SOFTWARE\RealNetworks", "RealNetworks", "");
            using var drivers = root.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Drivers32");
            var entries = drivers?.GetValueNames().Where(name => name.StartsWith("vidc.", StringComparison.OrdinalIgnoreCase)
                || name.StartsWith("msacm.", StringComparison.OrdinalIgnoreCase)).ToArray() ?? [];
            report.WriteLine($"[WindowsCodecs][VfwDrivers] View={view} Hive={hive} Count={entries.Length}");
            foreach (var name in entries)
                report.WriteLine($"[WindowsCodecs][Driver] Name={name} Module={drivers?.GetValue(name)}");
        }

        void ScanNames(RegistryKey root, string path, string action, params string[] fields)
        {
            using var parent = root.OpenSubKey(path);
            var matches = 0;
            foreach (var name in parent?.GetSubKeyNames() ?? [])
            {
                if (path.Length == 0 && !Candidate.IsMatch(name)) continue;
                using var key = parent?.OpenSubKey(name);
                var data = string.Join(" ", fields.Select(field => key?.GetValue(field)));
                if (action != "RealNetworks" && name is not (".rm" or ".ra" or ".ram") && !Candidate.IsMatch(name + " " + data)) continue;
                report.WriteLine($"[WindowsCodecs][{action}] Key={name} Data={data}");
                if (key?.GetValue("Source Filter") is string id) DescribeClass(report, classes, id);
                matches++;
            }
            report.WriteLine($"[WindowsCodecs][ScanRegistry] View={view} Path={root.Name}\\{path} Matches={matches}");
        }
    }

    private static void DescribeClass(TextWriter report, RegistryKey classes, string id)
    {
        if (!Guid.TryParse(id, out var clsid)) return;
        using var key = classes.OpenSubKey($@"CLSID\{clsid:B}");
        using var server = key?.OpenSubKey("InprocServer32");
        report.WriteLine($"[WindowsCodecs][ResolveClass] View={classes.View} Clsid={clsid} Name={key?.GetValue(null)} Module={server?.GetValue(null)}");
    }

    private static void ProbeFilters(TextWriter report, IFilterMapper2 mapper, string code, Guid major, Guid subtype)
    {
        mapper.EnumMatchingFilters(out var filters, 0, true, 0, true, 1, [major, subtype], 0, 0, false, false, 0, 0, 0, 0);
        try
        {
            var items = new IMoniker[1];
            int hr, count = 0;
            while ((hr = filters.Next(1, items, 0)) == 0)
            {
                try
                {
                    items[0].GetDisplayName(null!, null, out var name);
                    report.WriteLine($"[WindowsCodecs][Filter] Type={code} Moniker={name}");
                    DescribeClass(report, Registry.ClassesRoot, name[(name.LastIndexOf('\\') + 1)..]);
                    count++;
                }
                finally { Marshal.ReleaseComObject(items[0]); }
            }
            Marshal.ThrowExceptionForHR(hr);
            report.WriteLine($"[WindowsCodecs][FilterMapper] Type={code} ExactMatches={count}");
        }
        finally { Marshal.ReleaseComObject(filters); }
    }

    private static void ProbeTransforms(TextWriter report, string code, Guid major, Guid subtype, bool audio)
    {
        var category = new Guid(audio ? "9ea73fb4-ef7a-4559-8d5d-719d8f0426c7" : "d6c02d4b-6833-45b4-971a-05a4b04bab91");
        Marshal.ThrowExceptionForHR(MFTEnum(category, 0, [major, subtype], 0, 0, out var ids, out var count));
        try
        {
            report.WriteLine($"[WindowsCodecs][MftEnum] Type={code} Count={count}");
            for (var i = 0; i < count; i++)
            {
                var id = Marshal.PtrToStructure<Guid>(ids + i * 16);
                using var key = Registry.ClassesRoot.OpenSubKey($@"CLSID\{id:B}");
                report.WriteLine($"[WindowsCodecs][Decoder] Type={code} Clsid={id} Name={key?.GetValue(null)}");
            }
        }
        finally { Marshal.FreeCoTaskMem(ids); }
    }

    [DllImport("mfplat.dll")]
    private static extern int MFStartup(uint version, uint flags);
    [DllImport("mfplat.dll")]
    private static extern int MFShutdown();
    [DllImport("mfplat.dll")]
    private static extern int MFTEnum(Guid category, uint flags, [In] Guid[] input, nint output, nint attributes, out nint ids, out int count);

    [ComImport, Guid("b79bb0b0-33c1-11d1-abe1-00a0c905f375"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IFilterMapper2
    {
        // 保留前三个 COM 槽位，仅调用枚举接口。
        void Reserved1();
        void Reserved2();
        void Reserved3();
        void EnumMatchingFilters(out IEnumMoniker filters, int flags, bool exact, int merit, bool inputNeeded,
            int inputCount, [In, MarshalAs(UnmanagedType.LPArray)] Guid[] inputTypes, nint inputMedium, nint inputCategory,
            bool render, bool outputNeeded, int outputCount, nint outputTypes, nint outputMedium, nint outputCategory);
    }
}
