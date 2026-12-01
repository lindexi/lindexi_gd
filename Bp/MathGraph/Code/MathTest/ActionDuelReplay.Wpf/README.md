# 固定 E 的双候选试训回放（WPF）

在 Windows 上用 Visual Studio 打开 [MathGraph.slnx](../../../../../MathGraph/MathGraph.slnx)，将 `ActionDuelReplay.Wpf` 设为启动项目，按 F5。或在仓库根目录使用 .NET 9 SDK：

```text
dotnet run -c Release --project Bp/MathGraph/Code/MathTest/ActionDuelReplay.Wpf/ActionDuelReplay.Wpf.csproj
```

程序只回放已记录的实验，不在 UI 线程训练模型，也不补绘归档中没有的逐步损失曲线。构建或发布会把相邻 `RidgeActionDuel/results/duel.json` 和 `InteractionActionDuel/results/duel.json` 作为 `Data/ridge.json`、`Data/interaction.json` 复制到可执行文件旁，不引用训练或分析项目。分发时请保留 `Data` 目录。

## 试着回放三条不同路径

选择任务、检查点和种子，然后点“后一步”或直接点阶段。可用同一检查点的不同种子对照，切换记录会保留当前阶段。

- **ridge / 64 / 1163**：接班通过，双候选试训后保留五点展开；看原 E 如何被五个实际计算点替代。
- **interaction / 64 / 1163**：接班通过，决策样本上换算子的误差较低；续训已试过的换算子分支，但预算仍包括落选分支。
- **interaction / 64 / 1171**：接班 RMSE 超过 0.10，强制换算子。不进行试训，也不存在两个候选的决策 MSE。

在“续训 / 评估”可比较原图继续、固定换算子、固定尝试展开和双试训策略的验证/测试损失。K 表示所选动作在不同训练余额下的损失差，可以为负；R 表示所选满额动作与事后较优固定动作的差，G=K+R。留出损失不会用于前面的动作选择。完整实验定义见[双候选协议](../../../../../Docs/41-固定E换算子与五点直接试训.md)与[差额分解](../../../../../Docs/42-双候选试训的差额分解.md)。

自检：在启动命令末尾追加 `-- --self-test`。程序在 STA Dispatcher 上创建隐藏窗口，读取两份归档的全部 64 条决策，验证选择器和阶段切换、三类动作、图形与费用、负 K 及缺失归档的错误提示。可再传一个尚不存在的回执文件名（相对可执行文件目录）保存自检结果。
