using XiaoXiIme.Foundation;

namespace XiaoXiIme.ImeCore;

/// <summary>Defines a special input function shared by all its codes and input sessions.</summary>
public abstract class ImeSpecialInputFunction
{
    protected ImeSpecialInputFunction(params ReadOnlySpan<string> codes)
    {
        ArgumentOutOfRangeException.ThrowIfZero(codes.Length);
        Codes = Array.AsReadOnly(codes.ToArray());
    }

    public IReadOnlyList<string> Codes { get; }

    /// <summary>Returns display candidates without executing the function.</summary>
    public abstract IReadOnlyList<ImeCandidate> QueryCandidates(int maxCount);

    /// <summary>Confirms the displayed candidate after the special input code has been cleared.</summary>
    public abstract ImeProcessResult Confirm(ImeContext context, ImeCandidate selected);
}
