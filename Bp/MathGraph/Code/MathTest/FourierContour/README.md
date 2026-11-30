# FourierContour：从图片预测闭合轮廓

在 Windows 上使用 .NET 9 SDK，打开 `FourierContour.slnx`。以下命令均从本目录执行。

| 操作 | 命令 |
| --- | --- |
| 运行真实训练并保存权重 | `dotnet run --project FourierNet -- train` |
| 通过 MSTest 运行同一训练器 | `dotnet test FourierNet.Tests --filter TestCategory=Training` |
| 仅运行快速单测，不写训练权重 | `dotnet test FourierNet.Tests --filter "TestCategory!=Training"` |
| 用模型预测并导出数值、公式 | `dotnet run --project FourierNet -- predict --image Assets/a.png --output prediction.json` |
| 可视化 | `dotnet run --project FourierNet.Wpf` |

默认从 `Assets/` 训练，权重写入 `artifacts/contour-model.bin`。WPF 窗口选择该权重文件和一张图片，即可看到预测轮廓叠在原图上，以及参数表和公式。CLI 可通过 `--model` 指定其他权重；`train --help` 查看数据目录、轮数及随机种子选项。重复训练会替换目标权重。

## 数据与输出约定

- 输入是图片，不是轮廓点。训练、推理共用 32×32 前景对比度特征。当前 Assets 的 5 张 PNG 没有人工标注，训练时从这些特征自动提取最大连通前景的外边界作为伪标签；不会标注其他分量或内部孔洞。
- 将有序边界按弧长重采样后计算 8 阶傅里叶描述子。34 个实数依次为 `[x0,y0,a1,b1,c1,d1,...,a8,b8,c8,d8]`。对第 k 阶，x 坐标加入 `ak*cos(2πkt)+bk*sin(2πkt)`，y 坐标加入 `ck*cos(2πkt)+dk*sin(2πkt)`。t 从 0 到 1 走过一圈。位置以原图左上角为原点，横纵坐标分别按图宽、图高归一化。
- CPU 回归网络先做 2×2 池化，再经 48 单元的 tanh 隐层输出系数。以训练集平均轮廓初始化，用反向传播和 Adam 学习残差。推理只执行网络前向计算，不提取伪标签。此实现是直接系数回归，不是 FourierNet 或 EFDTR 的论文复现。
- 先按原图划分，再仅对训练图做平移、亮度增强。默认种子 42、160 轮，按验证集系数均方误差选取权重。训练报告中的 `InitialTrainingLoss` 和 `InitialLoss` 分别是平均轮廓在训练集和验证集上的误差；`TrainingLoss`、`ValidationLoss` 对应已保存模型。4 张训练、1 张验证且验证图用于选模，没有独立测试集，不能据此推断自然照片上的轮廓精度。
