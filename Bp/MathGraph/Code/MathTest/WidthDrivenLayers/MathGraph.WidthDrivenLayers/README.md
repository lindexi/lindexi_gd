# MathGraph.WidthDrivenLayers

独立 `net9.0` 算法库，无项目或 NuGet 依赖。`P` 个入口和 `Q` 个出口分别占一列，每个端口只接一条边。真实层按输入到输出排序；列内顶点从 0 编号。所有真实顶点都有入边和出边。

## API

- `WidthDrivenGraph.GetLayerCountRange(P, Q, budget)`：返回数学可行层数和预算内可行层数。预算范围只要求存在一种宽度方案；全 1 方案使正层图的顶点数和边数同时最小。
- `GetFixedWidthRange(P, Q, layerCount, budget)`：查询所有真实层共同使用同一宽度时的范围。
- `GetLayerWidthRange(P, Q, layerCount, layerIndex, budget)`：查询某个真实层的宽度范围，`layerIndex` 从 0 开始。预算区间假定其余层均取 1；不能把各层的预算上界拼起来当作一组可行宽度。
- `Build(P, Q, layerCount, fixedWidth: ..., budget: ...)`：指定层数；省略 `fixedWidth` 则自动选宽。`Build(P, Q, layerWidths, budget)` 可显式指定每层宽度。两种显式指定方式都不会被自动缩小。
- `LayerGraph.LayerWidths`、`Edges` 为只读结果；`GetColumnWidth(column)` 查询列宽，`GetDegree(column, index)` 返回实际入度和出度。图中的列 `0` 是入口，列 `ColumnCount - 1` 是出口；边从 `SourceColumn` 连到 `SourceColumn + 1`。

## 可行性与预算

端口数为非负整数。零层仅当 `P == Q` 时可行，此时同索引端口直接配对（`0 == 0` 时为空图）；正层要求两端均非空。正层的首层宽度最多 `P`，末层最多 `Q`，单层最多 `min(P,Q)`；中间层可取任意正宽。查询结果的空区间表示不可行，区间的空上界表示数学上无界；API 参数使用 `int`，预算上界另受数组容量限制。

每对相邻列宽为 `a,b` 时，依序生成 `i % a → i % b`（`0 <= i < max(a,b)`）。较宽列每点出现一次，较窄列中任意两点的度数在该侧至多差 1；因较宽列一侧的索引不重复，边无重复。构图时间与空间为 `O(顶点数 + 边数)`，不包含自动选宽的搜索。

自动方案从较大端到较小端做整数线性插值：将最靠近较小端的真实层设为 `min(P,Q)`，把端点差分散到其余间隔，宽度向较小端取整。端点相等时保持等宽；扩张时将收缩序列反转。例如两层时 `10 → 6` 得到 `[8, 6]`，`6 → 10` 得到 `[6, 8]`。若理想序列超预算，则对各层统一截顶，二分选择能满足预算的最大宽度上限；若全 1 仍不可行，则拒绝构图。自动方案不会扩张到超过较大端；需要这种形状时请显式指定。

默认预算为 1,024 个真实层、1,000,000 个顶点（包括端口）、2,000,000 条边，可传入 `GraphBudget` 调整。计数采用 `long`，在分配图数组前校验预算；超预算抛出 `InvalidOperationException`，非法参数抛出参数异常。预算检查不能保证系统有足够内存分配数组。
