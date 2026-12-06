这是一个垃圾！


# 分层图规划器

[WPF 应用](MathGraph.LayerPlanner.Wpf/MathGraph.LayerPlanner.Wpf.csproj) 根据整图的输入、输出端口数和允许的内部节点度对，实时显示能完成接线的层数与各层点数。输入边界和输出边界不计入真实层数。连接只跨相邻层，每对节点最多连接一次。

## 使用示例

1. 输入 `10` 入、`6` 出，使用默认的直通（1 入 1 出）和汇合（2 入 1 出）节点。在程序支持范围内可取 `1–128` 个真实层。
2. 选 `2` 层时，第一层可填 `6–10` 个点，第二层必须是 `6` 个点。各层可留空由算法选择，也可指定第一层为 `8`；改变一项约束后，其他范围自动更新。
3. 点击一次“开始”即可查看分层图和端口接线表。若配置自定义度对，合法点数可能不连续；以显示的区间集合为准。

[界面说明](MathGraph.LayerPlanner.Wpf/README.md) · [独立 .NET 算法库 API 与预算说明](MathGraph.LayerPlanner/API.md) · [算法测试](MathGraph.LayerPlanner.Tests/MathGraph.LayerPlanner.Tests.csproj)
