namespace GraphStudio;

internal static class EdgeOrientation
{
    // 外围点为行，中层点为列。1 表示外围点指向中层点。
    internal static IEnumerable<bool[,]> Enumerate(int m, int n, CancellationToken token)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(m);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(n);
        int rows = checked(m + n), width = rows - 1;
        int low = Math.Min(m, n), high = Math.Max(m, n);
        var matrix = new string[rows];
        var degrees = new int[width];
        return Visit(0, Enumerable.Repeat(string.Empty, width).ToArray());

        IEnumerable<bool[,]> Visit(int row, string[] columns)
        {
            token.ThrowIfCancellationRequested();
            if (row == rows)
            {
                var result = new bool[rows, width];
                for (int i = 0; i < rows; i++)
                    for (int j = 0; j < width; j++)
                        result[i, j] = matrix[i][j] == '1';
                yield return result;
                yield break;
            }

            int offset = row < m ? 0 : 1;
            int left = rows - row - 1;
            var bits = new char[width];
            foreach (var pattern in Patterns(0, 0))
            {
                if (row != 0 && row != m && string.CompareOrdinal(matrix[row - 1], pattern) > 0) continue;
                matrix[row] = pattern;
                if (!IsCanonical(matrix, row + 1, m, width, token)) continue;
                var next = new string[width];
                for (int j = 0; j < width; j++)
                {
                    degrees[j] += pattern[j] - '0';
                    next[j] = columns[j] + pattern[j];
                }
                foreach (var result in Visit(row + 1, next)) yield return result;
                for (int j = 0; j < width; j++) degrees[j] -= pattern[j] - '0';
            }

            IEnumerable<string> Patterns(int j, int ones)
            {
                token.ThrowIfCancellationRequested();
                if (!CanReach(ones + offset, width - j)) yield break;
                if (j == width)
                {
                    yield return new string(bits);
                    yield break;
                }
                // 已处理行上相同的列可以互换，组内只生成先 0 后 1 的排列。
                int first = j > 0 && columns[j] == columns[j - 1] ? bits[j - 1] - '0' : 0;
                for (int bit = first; bit <= 1; bit++)
                {
                    if (!CanReach(degrees[j] + bit, left)) continue;
                    bits[j] = (char)('0' + bit);
                    foreach (var pattern in Patterns(j + 1, ones + bit)) yield return pattern;
                }
            }
        }

        bool CanReach(int total, int free) => (total <= low && low <= total + free) ||
                                               (total <= high && high <= total + free);
    }

    // 每个前缀只保留同层行置换、任意列置换下字典序最小的矩阵。
    // 若前缀可以变小，保持后续行的位置不变也能使整张图变小。
    private static bool IsCanonical(string[] matrix, int count, int m, int width, CancellationToken token)
    {
        var used = new bool[count];
        return !HasSmaller(0, Enumerable.Repeat(string.Empty, width).ToArray());

        bool HasSmaller(int depth, string[] prefixes)
        {
            if (depth == count) return false;
            string? previous = null;
            for (int i = depth < m ? 0 : m; i < (depth < m ? Math.Min(m, count) : count); i++)
            {
                token.ThrowIfCancellationRequested();
                if (used[i] || matrix[i] == previous) continue;
                previous = matrix[i];
                var next = new string[width];
                for (int j = 0; j < width; j++) next[j] = prefixes[j] + matrix[i][j];
                // 固定行顺序时，按列前缀排序就得到最小表示。
                var sorted = (string[])next.Clone();
                Array.Sort(sorted, StringComparer.Ordinal);
                int comparison = 0;
                for (int j = 0; j < width && comparison == 0; j++)
                    comparison = sorted[j][depth] - matrix[depth][j];
                if (comparison < 0) return true;
                if (comparison > 0) continue;
                used[i] = true;
                if (HasSmaller(depth + 1, next)) return true;
                used[i] = false;
            }
            return false;
        }
    }
}
