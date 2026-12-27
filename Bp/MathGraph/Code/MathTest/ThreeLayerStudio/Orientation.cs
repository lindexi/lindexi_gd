namespace GraphStudio;

internal static class EdgeOrientation
{
    // 行是首、末层的点，列是中层的点。true 表示外围点指向中层点。
    internal static bool[,] Solve(int m, int n)
    {
        int rows = m + n, columns = rows - 1;
        int low = Math.Min(m, n), high = Math.Max(m, n);
        // 两种行和只相差 high-low，故只需记录选择较大行和的次数。
        // 末层有一个外部输出，内部行和需减一。
        var cost = new int[rows + 1, rows + 1];
        var larger = new bool[rows + 1, rows + 1];
        for (int i = 0; i < rows; i++)
        {
            for (int k = 0; k <= i + 1; k++)
            {
                int offset = i < m ? 0 : 1;
                int small = k <= i ? cost[i, k] + Math.Abs(2 * (low - offset) - columns) : int.MaxValue;
                int big = k > 0 ? cost[i, k - 1] + Math.Abs(2 * (high - offset) - columns) : int.MaxValue;
                cost[i + 1, k] = Math.Min(small, big);
                larger[i + 1, k] = big < small;
            }
        }

        // 行和总计必须等于列和总计。优先选择外围各点内边方向最均衡的方案。
        foreach (int k in Enumerable.Range(0, rows + 1).OrderBy(k => cost[rows, k]))
        {
            int extra = low + k * (high - low) - n;
            if (high != low && (extra < 0 || extra % (high - low) != 0)) continue;
            int highColumns = high == low ? 0 : extra / (high - low);
            if (highColumns > columns) continue;
            int[] targets = new int[rows];
            int count = k;
            for (int i = rows - 1; i >= 0; i--)
            {
                bool big = larger[i + 1, count];
                targets[i] = (big ? high : low) - (i < m ? 0 : 1);
                if (big) count--;
            }

            int[] remaining = Enumerable.Range(0, columns).Select(j => j < highColumns ? high : low).ToArray();
            var result = new bool[rows, columns];
            // 二部图 Havel-Hakimi：优先填剩余需求最大的列，同需求时循环错开。
            for (int i = 0; i < rows; i++)
            {
                int start = i * targets[i] % columns;
                var order = Enumerable.Range(0, columns).OrderByDescending(j => remaining[j])
                    .ThenBy(j => (j - start + columns) % columns).Take(targets[i]).ToArray();
                foreach (int j in order)
                {
                    result[i, j] = true;
                    remaining[j]--;
                }
            }
            if (remaining.All(value => value == 0)) return result;
        }
        throw new InvalidOperationException(Strings.Get("InvalidDocument"));
    }
}
