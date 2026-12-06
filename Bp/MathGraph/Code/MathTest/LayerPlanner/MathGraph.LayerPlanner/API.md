# LayerPlanner API

- `LayerPlannerOptions(P, Q, LayerCount, AllowedDegrees = null, FixedWidths = null)`：`P` 和 `Q` 是相互独立的度一输入、输出边界节点数，必须为正；`LayerCount` 是真实层数（0–128）。`AllowedDegrees` 为 `IReadOnlyCollection<LayerDegree>`，会话创建时去重并快照。省略或传 `null` 默认允许 `(1,1)` 和 `(2,1)`；如需分叉，显式传 `[new(1, 1), new(2, 1), new(1, 2)]`。空集合不允许任何真实层节点。度对的两个分量均须为正整数。
- `LayerPlanner.GetChoices(options, limits)` 返回首层候选；`LayerPlanner.TryCreatePlan(options, limits)` 自动求解。零真实层时仅 `P == Q` 能直接接线。
- `LayerPlannerSession.GetChoices()` 按宽度升序返回当前层所有局部可接的组合。`LayerChoice` 包含 `Width`、`DegreeCounts`、`OutgoingEdges`（`long`）、`IsGloballyFeasible`。`DegreeCounts` 是非零项列表，每项由 `LayerDegreeCount(Degree, Count)` 表示，`Degree` 的字段为 `InputDegree` 和 `OutputDegree`。同宽可有多行，不能用宽度作为行标识。不可补全的选项也会返回；所有层提交后返回空列表。
- `SelectChoice(choice)` 精确提交该度对计数组合，例如把选中行的原始 `LayerChoice` 传回会话。`SelectWidth(width)` 提交该宽度下任一可补全组合。两者都返回实际提交的组合；失败不推进 `SelectedLayerCount`。
- `TryComplete()` 保留前缀、补全并返回 `LayerPlan`，不推进会话；只有证明无解时返回 `null`。`InputBoundary`、`Layers`、`OutputBoundary` 和 `Connections` 的结构不变。连线仅跨相邻层，端口为零基编号，连接按源层、源节点、源端口排序。同一节点对最多一条边；不再提供平行边开关。
- `LayerPlannerLimits` 分别限制累计搜索状态、累计候选搜索分支、单截面边数以及单次生成的总边数。搜索按需进行，超限抛出 `LayerPlannerBudgetExceededException`（含 `Budget`、`Limit`），并不意味着无解。若只需自动方案，直接调用 `TryComplete()`，不必先枚举全部候选。

## 先编辑，再一次生成

1. `LayerPlanner.GetFeasibleLayerCounts(options, limits: null, cancellationToken: token)` 查询 `0..128` 内的可行真实层数。它忽略 `options.LayerCount`，保留所有固定宽度；短于最后一个固定层的层数不会返回。还未选层数时可先传 `LayerCount: 0`。
2. 用选中的层数更新 `options.LayerCount`。`FixedWidths` 是可省略的 `IReadOnlyList<int?>`，从第一真实层开始，`null` 或省略项表示自动，正整数表示固定；可以用 `options with { FixedWidths = ... }` 添加、替换或清除约束。表最多 128 项，超出当前层数的尾部只能含 `null`（查询层数时不受当前层数限制）。
3. `LayerPlanner.GetFeasibleWidths(options, layerIndex, limits: null, cancellationToken: token)` 查询任意真实层的全局可行宽度。`layerIndex` 从 1 开始。为允许改回旧设置，查询暂时忽略该层本身的固定值，其他层的固定值全部保留。选择一个返回值写回 `FixedWidths` 后，再刷新其他层；不同查询各自可行的选项不能当成可任意组合。
4. 用最终的同一份 `options` 调用 `LayerPlanner.TryCreatePlan(options, cancellationToken: token)` 一次生成，无须逐层提交。查询与生成检查同一套简单图和固定宽度约束。

两个查询都返回升序、互不相交的 `IReadOnlyList<LayerRange>`，每个区间的 `Min`、`Max` 均包含；空列表表示已证明无解。自定义度对会保留中间缺口，不能只读取全局最小值与最大值。默认度对通过正推和反推区间求解，不枚举宽度。自定义度对搜索按调用共享预算；预算超限和取消分别抛出 `LayerPlannerBudgetExceededException` 和 `OperationCanceledException`，不会返回不完整范围。范围表示结构可行性，不保证搜索或图输出能在指定预算内完成。实时调用可在后台执行，并在输入变化时取消上一请求。

会话构造时快照宽度约束。要撤回已提交的组合，调用 `ResetToLayer(selectedLayerCount)`，例如 `ResetToLayer(0)` 清除所有已提交层；固定宽度不会清除。修改固定宽度请传更新后的 `options` 创建新会话，或使用上面的无状态接口。

## UI 回归用例

默认 `P=10, Q=6, LayerCount=2`，两层自动时首层可填 `6..10`；固定第一层为 `8` 后，第二层只可填 `6`。如果第一层固定为 `5`，第二层的查询为空；重新查询第一层仍可得到可编辑的范围。默认 `P=100, Q=1`、全部自动时，可行层数为 `7..128`。

| 参数 | 预期 |
| --- | --- |
| 默认度对，`P=10, Q=6, LayerCount=1` | 可完成；唯一可行组合为 2 个 `(1,1)`、4 个 `(2,1)`。 |
| 默认度对，`P=100, Q=1, LayerCount=7` | 可完成；6 层不可完成。 |
| 度对 `[(1,1),(1,2)]`，`P=2, Q=3, LayerCount=1` | 3 个候选均宽 2，出边数分别为 2、3、4；只有出边数为 3 的组合可完成。`SelectWidth(2)` 和选择该组合的 `SelectChoice` 均应成功。 |
| 度对 `[(1,1),(1,2),(1,3),(2,1)]`，`P=2, Q=2, LayerCount=2` | 首层有两个宽 2、出边数 4 的组合。两个 `(1,2)` 可完成；`(1,1)` 和 `(1,3)` 各一个不可完成，因为下一层至多两点，不能接入同一源节点的三条边。 |
| 度对 `[(2,2)]`，`P=2, Q=2, LayerCount=2` | 无解：两个单节点真实层之间不能接两条独立边。 |
