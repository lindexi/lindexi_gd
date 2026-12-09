# 三入二出反馈翻转分形

独立的 .NET 9 WPF 拓扑查看器。见[模板与证明](../../../Docs/研究文档/三入二出反馈翻转模板.md)。不改变正反五点或其他示例。

## 运行

在支持 .NET 9 WPF 的 Windows 上打开 `MathGraph/MathGraph.slnx`，将 `MathGraph.FeedbackFractal.Wpf` 设为启动项目。也可在工作区根目录运行：

- 启动：`dotnet run --project MathGraph/Code/MathTest/MathGraph.FeedbackFractal.Wpf/MathGraph.FeedbackFractal.Wpf.csproj`
- 构建：`dotnet build MathGraph/Code/MathTest/MathGraph.FeedbackFractal.Wpf/MathGraph.FeedbackFractal.Wpf.csproj`
- 测试：`dotnet test MathGraph/Code/MathTest/MathGraph.FeedbackFractal.Wpf.Tests/MathGraph.FeedbackFractal.Wpf.Tests.csproj`

## 操作

- **左键真实叶**：按实际签名展开。试点 `A` 后得到正向 `3 / 4 / 2`，点 `D` 得到整体反向 `2 / 4 / 3`。任意真实子叶可继续展开；根固定正向。
- **左键模块空白或使用右侧路径列表**：查看模块或叶的完整路径、签名和有序入/出连接。选中的边高亮；侧栏以从 1 开始的端口号列出真实端点，先入边后出边。模块边界显示其当前真正暴露的叶，不显示到框的虚拟边。
- **右键模块空白或模块内叶**：收起最内层模块；也可选择模块后按「收起所选模块」。旁支保持不变。「重置」恢复初始完整模板并适应视图。
- 拖动平移，滚轮按鼠标位置缩放，按钮以视图中心缩放。「适应视图」重置平移和缩放。线条密集时可放大或选中路径查看。

## 拓扑与计数

初始展示 9 个真实叶、20 条内部边和 5 条边界边。外部 `I1–I3`、`O1–O2` 与模块框不是计算点，也没有 I/O 适配点。每次展开移除原叶，净增 8 个真实叶和 20 条实际边；任意边均根据原端口号逐端接到当前真实叶。收起恢复被替换的点和接口。`MathGraphs` 存储实际邻接；重建和布局仅递归遍历模块树，不沿图边递归。

蓝色实线为前向边，橙色虚线为回传边。例如 `A → F1 → D → R1 → A` 是真实有向环；交叉线不增添节点。列只表示各模块的局部层，不是全图拓扑排序；反馈仅定义拓扑，不定义求值时序、延迟或训练。严格自相似指有序有向拓扑，不指屏幕几何形状。手动展开无固定深度或次数预算；实际受内存、栈、视口和浮点精度限制。
