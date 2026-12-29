using XiaoXiIme.Foundation;

namespace XiaoXiIme.ImeCore;

internal sealed class WordCreationFunction() : ImeSpecialInputFunction("/zzc", "/ck", "/zc")
{
    internal const string Title = "自造词";
    private readonly IReadOnlyList<ImeCandidate> _candidates = Array.AsReadOnly<ImeCandidate>([new(Title, "/zzc")]);

    /// <inheritdoc />
    public override IReadOnlyList<ImeCandidate> QueryCandidates(int maxCount) => _candidates;

    /// <inheritdoc />
    public override ImeProcessResult Confirm(ImeContext context, ImeCandidate selected) => context.BeginWordCreation();
}
