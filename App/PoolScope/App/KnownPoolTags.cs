using System.Collections.Frozen;
using System.IO;

namespace PoolScope;

internal static class KnownPoolTags
{
    private static readonly Dictionary<string, KnownTag> Overrides = new(StringComparer.Ordinal)
    {
        ["File"] = new("<unknown>", "File objects"),
        ["Toke"] = new("nt!se (ntoskrnl.exe)", "Token objects", "ntoskrnl.exe"),
        ["Cont"] = new("<unknown>", "Contiguous physical memory allocations for device drivers"),
        ["Pool"] = new("<unknown>", "Pool tables, etc."),
        ["MmCa"] = new("nt!mm (ntoskrnl.exe)", "Mm control areas for mapped files", "ntoskrnl.exe"),
        ["Proc"] = new("nt!ps (ntoskrnl.exe)", "Process objects", "ntoskrnl.exe"),
        ["Thre"] = new("nt!ps (ntoskrnl.exe)", "Thread objects", "ntoskrnl.exe"),
        ["Time"] = new("nt!ke (ntoskrnl.exe)", "Timer objects", "ntoskrnl.exe"),
        ["Adap"] = KernelTag("Windows 内核", "Adapter objects"),
        ["Devi"] = KernelTag("Windows 内核", "Device objects"),
        ["Dire"] = KernelTag("Windows 内核", "Directory objects"),
        ["Driv"] = KernelTag("Windows 内核", "Driver objects"),
        ["Even"] = KernelTag("Windows 内核", "Event objects"),
        ["Irp "] = KernelTag("Windows 内核", "Io, IRP packets"),
        ["Key "] = KernelTag("Windows 内核", "Key objects"),
        ["Mdl "] = KernelTag("Windows 内核", "I/O memory descriptor lists (MDLs)"),
        ["Wait"] = new("nt!io (ntoskrnl.exe)", "WaitCompletion Packets", "ntoskrnl.exe"),
        ["Muta"] = KernelTag("Windows 内核", "Mutant objects"),
        ["Port"] = KernelTag("Windows 内核", "Port objects"),
        ["Prof"] = KernelTag("Windows 内核", "Profile objects"),
        ["Sect"] = KernelTag("Windows 内核", "Section objects"),
        ["Sema"] = KernelTag("Windows 内核", "Semaphore objects"),
        ["Symb"] = KernelTag("Windows 内核", "Symbolic link objects"),
        ["Type"] = KernelTag("Windows 内核", "Type objects"),
    };

    private static KnownTag KernelTag(string component, string description) =>
        new($"{component} (ntoskrnl.exe)", description, "ntoskrnl.exe", "内核归属参考");

    private static readonly Lazy<FrozenDictionary<string, KnownTag>> CatalogEntries = new(BuildCatalogEntries);

    internal static DriverCandidate? Find(string tag)
    {
        if (!Overrides.TryGetValue(tag, out var entry) && !CatalogEntries.Value.TryGetValue(tag, out entry))
            return null;

        var path = string.Empty;
        if (entry.SystemRelativePath is { } relativePath)
        {
            var systemDirectory = Environment.GetFolderPath(Environment.SpecialFolder.System);
            if (Path.IsPathFullyQualified(systemDirectory))
            {
                var candidatePath = Path.Combine(systemDirectory, relativePath);
                if (File.Exists(candidatePath))
                    path = candidatePath;
            }
        }

        return new DriverCandidate(entry.Name, entry.Source, path, entry.Description);
    }

    private static FrozenDictionary<string, KnownTag> BuildCatalogEntries()
    {
        var entries = new Dictionary<string, KnownTag>(StringComparer.Ordinal);
        foreach (var group in PoolTagCatalog.All)
        {
            var paths = group.Select(entry => GetSystemRelativePath(entry.Binary))
                .Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
            // 不把归属不明或指向多个文件的标签当作已知归属。
            if (paths.Length != 1 || paths[0] is not { } path)
                continue;

            var name = string.Join("；", group.Select(entry => entry.Binary).Distinct(StringComparer.OrdinalIgnoreCase));
            if (path == "ntoskrnl.exe")
                name = $"{name} ({path})";

            var description = string.Join("；", group.Select(entry => entry.Description).Distinct(StringComparer.Ordinal));
            entries.Add(group.Key, new KnownTag(name, description, path));
        }

        return entries.ToFrozenDictionary(StringComparer.Ordinal);
    }

    private static string? GetSystemRelativePath(string binary)
    {
        if (binary.StartsWith("nt!", StringComparison.OrdinalIgnoreCase) && binary.Length > 3)
            return "ntoskrnl.exe";

        if (binary.EndsWith(".sys", StringComparison.OrdinalIgnoreCase) && binary.Length > 4 &&
            binary.All(character => char.IsAsciiLetterOrDigit(character) || character is '.' or '-' or '_'))
            return Path.Combine("drivers", binary);

        return null;
    }

    private sealed record KnownTag(string Name, string Description, string? SystemRelativePath = null, string Source = "Windows Kits 参考");
}
