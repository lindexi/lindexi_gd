namespace VirtualFileExplorer.Core;

/// <summary>由起点和有序名称段组成的不可变逻辑路径。</summary>
public readonly struct VirtualPath : IEquatable<VirtualPath>
{
    private readonly string[]? _segments;

    private VirtualPath(bool isAbsolute, string[]? segments, int depth)
    {
        IsAbsolute = isAbsolute;
        _segments = segments;
        Depth = depth;
    }

    public static VirtualPath Root { get; } = new(true, null, 0);
    public static VirtualPath RelativeRoot => default;
    public bool IsAbsolute { get; }
    public bool IsRoot => Depth == 0;
    public int Depth { get; }
    public string? Name => IsRoot ? null : this[Depth - 1];
    public VirtualPath? Parent => IsRoot ? null : new VirtualPath(IsAbsolute, _segments, Depth - 1);

    public string this[int index] => (uint)index < (uint)Depth
        ? Segments[index]
        : throw new ArgumentOutOfRangeException(nameof(index));

    private ReadOnlySpan<string> Segments => _segments.AsSpan(0, Depth);

    /// <summary>追加一个名称段，不对名称做规范化。</summary>
    public VirtualPath Append(string name)
    {
        ArgumentNullException.ThrowIfNull(name);
        if (!IsName(name.AsSpan()))
            throw new ArgumentException(Messages.Get("InvalidName"), nameof(name));

        var segments = new string[Depth + 1];
        Segments.CopyTo(segments);
        segments[Depth] = name;
        return new VirtualPath(IsAbsolute, segments, segments.Length);
    }

    /// <summary>将相对路径解析到此绝对路径下。</summary>
    public VirtualPath Resolve(VirtualPath relativePath)
    {
        if (!IsAbsolute)
            throw new InvalidOperationException(Messages.Get("AbsolutePathRequired"));
        if (relativePath.IsAbsolute)
            throw new ArgumentException(Messages.Get("RelativePathRequired"), nameof(relativePath));
        if (relativePath.IsRoot)
            return this;

        var segments = new string[Depth + relativePath.Depth];
        Segments.CopyTo(segments);
        relativePath.Segments.CopyTo(segments.AsSpan(Depth));
        return new VirtualPath(true, segments, segments.Length);
    }

    /// <summary>当此绝对路径是目标的完整段前缀时，返回目标的相对位置。</summary>
    public bool TryGetRelativePath(VirtualPath path, out VirtualPath relativePath)
    {
        relativePath = RelativeRoot;
        if (!IsAbsolute || !path.IsAbsolute || Depth > path.Depth ||
            !Segments.SequenceEqual(path.Segments[..Depth]))
            return false;

        if (Depth < path.Depth)
        {
            var segments = path.Segments[Depth..].ToArray();
            relativePath = new VirtualPath(false, segments, segments.Length);
        }
        return true;
    }

    /// <summary>解析使用正斜杠或反斜杠的逻辑路径。</summary>
    public static VirtualPath Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);
        return TryParse(text, out var path) ? path : throw new FormatException(Messages.Get("InvalidPath"));
    }

    /// <summary>解析路径并折叠点段；无效输入返回 false。</summary>
    public static bool TryParse(string? text, out VirtualPath path)
    {
        path = RelativeRoot;
        if (string.IsNullOrEmpty(text))
            return false;

        var absolute = IsSeparator(text[0]);
        var segments = new List<string>();
        var start = absolute ? 1 : 0;
        for (var end = start; end <= text.Length; end++)
        {
            if (end < text.Length && !IsSeparator(text[end]))
                continue;
            if (end == start)
            {
                if (end != text.Length)
                    return false;
                break;
            }

            var segment = text.AsSpan(start, end - start);
            if (segment.SequenceEqual(".."))
            {
                if (segments.Count == 0)
                    return false;
                segments.RemoveAt(segments.Count - 1);
            }
            else if (!segment.SequenceEqual("."))
            {
                if (!IsName(segment))
                    return false;
                segments.Add(segment.ToString());
            }
            start = end + 1;
        }

        path = segments.Count == 0
            ? absolute ? Root : RelativeRoot
            : new VirtualPath(absolute, segments.ToArray(), segments.Count);
        return true;
    }

    /// <inheritdoc />
    public bool Equals(VirtualPath other) => IsAbsolute == other.IsAbsolute && Segments.SequenceEqual(other.Segments);

    /// <inheritdoc />
    public override bool Equals(object? obj) => obj is VirtualPath other && Equals(other);

    /// <inheritdoc />
    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(IsAbsolute);
        foreach (var segment in Segments)
            hash.Add(segment, StringComparer.Ordinal);
        return hash.ToHashCode();
    }

    public static bool operator ==(VirtualPath left, VirtualPath right) => left.Equals(right);
    public static bool operator !=(VirtualPath left, VirtualPath right) => !left.Equals(right);

    /// <summary>返回使用正斜杠的规范表示。</summary>
    public override string ToString()
    {
        var prefix = IsAbsolute ? "/" : "./";
        return _segments is null ? prefix : prefix + string.Join("/", _segments, 0, Depth);
    }

    private static bool IsSeparator(char value) => value is '/' or '\\';

    private static bool IsName(ReadOnlySpan<char> value) =>
        !value.IsEmpty && !value.SequenceEqual(".") && !value.SequenceEqual("..") &&
        value.IndexOfAny('/', '\\', '\0') < 0 &&
        !(value.Length >= 2 && value[1] == ':' && (value[0] is >= 'A' and <= 'Z' or >= 'a' and <= 'z'));
}
