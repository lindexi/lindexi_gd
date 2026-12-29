using System.Collections.Frozen;

namespace XiaoXiIme.ImeCore;

/// <summary>Immutable exact code bindings shared across input sessions.</summary>
public sealed class ImeSpecialInputCatalog
{
    internal static ImeSpecialInputCatalog BuiltIn { get; } = new([new DateInputFunction(), new WordCreationFunction()]);

    private readonly FrozenDictionary<string, ImeSpecialInputFunction> _bindings;

    /// <summary>Validates and indexes all aliases before a session starts.</summary>
    public ImeSpecialInputCatalog(IEnumerable<ImeSpecialInputFunction> functions)
    {
        ArgumentNullException.ThrowIfNull(functions);
        var bindings = new Dictionary<string, ImeSpecialInputFunction>(StringComparer.Ordinal);
        foreach (var function in functions)
        {
            ArgumentNullException.ThrowIfNull(function);
            foreach (var code in function.Codes)
            {
                if (string.IsNullOrWhiteSpace(code) || code.Length == 1 || !IsValidInput(code))
                {
                    throw new ArgumentException($"Invalid special input code: '{code}'.", nameof(functions));
                }

                bindings.Add(code.ToLowerInvariant(), function);
            }
        }

        _bindings = bindings.ToFrozenDictionary(bindings.Comparer);
    }

    internal ImeSpecialInputFunction? Find(string code) => _bindings.GetValueOrDefault(code);

    internal static bool IsValidInput(string input)
    {
        if (!input.StartsWith('/') || input.Length > 64)
        {
            return false;
        }

        foreach (var character in input.AsSpan(1))
        {
            if (!char.IsAsciiLetterOrDigit(character))
            {
                return false;
            }
        }

        return true;
    }
}
