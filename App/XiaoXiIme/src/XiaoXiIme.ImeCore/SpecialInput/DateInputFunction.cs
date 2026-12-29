using System.Globalization;
using XiaoXiIme.Foundation;

namespace XiaoXiIme.ImeCore;

internal sealed class DateInputFunction() : ImeSpecialInputFunction("/date")
{
    private static readonly string[] Formats =
    [
        "yyyy年M月d日",
        "HH:mm:ss",
        "yyyy年M月d日 HH:mm:ss",
        "yyyy-MM-dd",
        "yyyy/MM/dd",
        "yyyy.MM.dd",
        "yyyyMMdd"
    ];

    /// <inheritdoc />
    public override IReadOnlyList<ImeCandidate> QueryCandidates(int maxCount)
    {
        var now = DateTime.Now;
        var candidates = new ImeCandidate[Math.Min(maxCount, Formats.Length)];
        for (var index = 0; index < candidates.Length; index++)
        {
            candidates[index] = new(now.ToString(Formats[index], CultureInfo.InvariantCulture), Codes[0]);
        }

        return candidates;
    }

    /// <inheritdoc />
    public override ImeProcessResult Confirm(ImeContext context, ImeCandidate selected) =>
        new(context.Snapshot, selected.Text, true);
}
