# FourierTokens：从文本预测闭合轮廓

`FourierTokens.csproj` 是面向 `net10.0-windows` 的 CLI。它复用 MiniMind 的 BPE 分词器，但**不加载 MiniMind 预训练权重**：新训练按种子随机初始化骨干和回归头权重，回归头初始偏置取训练集标签均值。它预测 24 阶傅里叶轮廓系数，不生成 SVG 源码，也不是通用绘图模型。

真实语料流程仅供本地非商业研究复现；数据来源、署名和分发限制见 [DATA-NOTICE.md](DATA-NOTICE.md)。

## 在 Windows 上用 PowerShell 复现

需要 .NET 10 SDK。先从 **Git 仓库根目录**（同时包含 `MathGraph/`、`minimind_dataset/` 和 `minimind_model/`）执行：

```powershell
Set-Location .\MathGraph\Code\MathTest\FourierContour\FourierTokens
```

之后所有命令均在 **`FourierTokens` 目录**下执行，每行可单独复制；请在同一 PowerShell 会话按顺序运行。每条 `dotnet` 命令（含管道）结束后可用 `$LASTEXITCODE` 检查退出码；非零时不要继续该来源的后续步骤。`..\..\..\..\..` 返回仓库根目录。输入必须是真实 SFT JSONL 文件而非 Git LFS 指针；若尚未获取，从 [MiniMind 数据集文件页](https://huggingface.co/datasets/gongjy/minimind_dataset/tree/main) 获取并放到根目录的 `minimind_dataset/`。扫描会流式读取整个文件，full 约 14 GB。

### 1. 准备清单并分别切分

```powershell
dotnet publish .\FourierTokens.csproj -c Release -o .\artifacts\cli
$cli = '.\artifacts\cli\FourierTokens.dll'; $repo = '..\..\..\..\..'; $tok = "$repo\minimind_model"; $run = ".\artifacts\cli-$([guid]::NewGuid().ToString('N'))"; New-Item -ItemType Directory -Path "$run\full", "$run\mini" | Out-Null
dotnet $cli prepare --source "$repo\minimind_dataset\sft_t2t.jsonl" --tokenizer $tok --out "$run\full\pairs.jsonl" --max-length 192 | Out-File -LiteralPath "$run\full\prepare.json" -Encoding utf8
dotnet $cli prepare --source "$repo\minimind_dataset\sft_t2t_mini.jsonl" --tokenizer $tok --out "$run\mini\pairs.jsonl" --max-length 192 | Out-File -LiteralPath "$run\mini\prepare.json" -Encoding utf8
dotnet $cli split --data "$run\full\pairs.jsonl" --out "$run\full\split" --seed 42
```

`split` 要求去重后至少有三个独立组。已核验的 mini 清单为空，只归档提取结果，不继续训练或评估。若换了数据快照，可用下面的命令单独检查 mini 切分；对上面的快照，预期返回非零退出码，不会生成有效切分。不要把 mini 拼到 full、借用 full 的测试样本，或重用同一组来凑足切分。

```powershell
dotnet $cli split --data "$run\mini\pairs.jsonl" --out "$run\mini\split" --seed 42
```

### 2. 训练、续训和独立评估 full

```powershell
dotnet $cli train --train "$run\full\split\train.jsonl" --validation "$run\full\split\validation.jsonl" --out "$run\full\training" --tokenizer $tok --epochs 1 --hidden 16 --layers 1 --batch 8 --seed 42 --lr 0.001 --max-length 192
dotnet $cli train --train "$run\full\split\train.jsonl" --validation "$run\full\split\validation.jsonl" --out "$run\full\training" --tokenizer $tok --epochs 2 --hidden 16 --layers 1 --batch 8 --seed 42 --lr 0.001 --max-length 192 --resume
dotnet $cli evaluate --test "$run\full\split\test.jsonl" --model "$run\full\training\model.bin" --tokenizer $tok | Out-File -LiteralPath "$run\full\evaluate.json" -Encoding utf8
```

- `last.checkpoint` 保存末个**已完成轮次**的权重、优化器状态和历史。`--resume` 从同一个 `--out` 目录恢复，要求相同的训练/验证数据、分词器指纹、隐藏宽度、层数、最大长度、种子、批大小和学习率。`--epochs` 是**目标累计轮数**：从 1 改为 2 只追加一轮；等于已完成轮数时不再训练，可重新发布产物；小于已完成轮数会报错。新训练请用新目录，不覆盖旧归档。
- `model.bin` 是已完成轮次中**验证损失最低**的推理权重，不一定是末轮；`metrics.json` 记录每轮损失、基线和选中的轮次。测试集不参与训练或选模；在训练方案定下后再评估，查看 `evaluate.json` 的损失、边界 RMS 和训练集标签均值基线。
- 训练损失降低只说明对训练数据的拟合；验证集用于选模，不能充当独立测试。full 的留出结果也只描述这份小规模、严格筛选的语料，**不能据此声称对未见形状、提示词或其他语料具有泛化能力**。最新训练数值以对应运行的报告为准。

### 3. 导出预测并用 WPF 查看

`--text` 使用同一 BPE 编码；`--tokens` 接受有序的 JSON 整数数组。两者必须二选一，输入不能超出模型的词表或长度上限。下面的文本是自拟示例；token 示例直接取当前 full 测试清单的第一条，不公开原始提示词。

```powershell
dotnet $cli predict --model "$run\full\training\model.bin" --tokenizer $tok --text 'Draw a simple SVG circle centered in a square canvas.' --out "$run\full\prediction-text.json"
$sample = Get-Content -LiteralPath "$run\full\split\test.jsonl" -TotalCount 1 | ConvertFrom-Json; $tokens = ConvertTo-Json -InputObject @($sample.tokenIds) -Compress; dotnet $cli predict --model "$run\full\training\model.bin" --tokenizer $tok --tokens $tokens --out "$run\full\prediction-tokens.json"
```

两个导出文件都只有 `coefficients`（98 个有限数值）和 `formula`（字符串）；省略 `--out` 时写到标准输出。可运行任一二维 WPF 工具，然后点击 **“导入 prediction.json”**，选择 `prediction-text.json` 或 `prediction-tokens.json`。窗口只读取预测 JSON，不加载 `model.bin` 或 checkpoint，也不直接接收文本或 token。

```powershell
dotnet run --project ..\FourierEpicycles.Wpf\FourierEpicycles.Wpf.csproj
dotnet run --project ..\FourierProjections.Wpf\FourierProjections.Wpf.csproj
```

## 配对清单与切分约定

- `PairData.Read` 逐行读取 UTF-8 JSONL，解析前限制每行最多 256 KiB（计入未知字段、首行 UTF-8 BOM 和行尾 CR，不计入 LF）。每行须有非空的 `id`、`groupId`、`tokenIds`（最多 1024 个，调用方可设更低上限），以及二选一的 `coefficients` 或 `contourImage`。保留 token 顺序；超长、越界、空行或无效记录均报错，不跳过或截断。
- 标签按同一规则验证：98 个有限系数，每项绝对值不超过 2。归一化坐标的均值和二倍谐波投影满足此保守上限，因此允许负系数。`contourImage` 必须是清单目录内的相对路径，在转换或复制像素前检查第一帧原始尺寸，总像素不超过 16,777,216。拒绝设备路径、网络共享、备用数据流和重解析点；清单和图片必须是普通文件。
- `SftContourExtractor.Extract` 一次扫描一个 MiniMind SFT JSONL，仅接受 `conversations` 中相邻的 `user → assistant`；只对原始 `user.content` 调用 BPE，不加入历史、不截断。它使用字节预筛和 2 MiB 单行上限；取消或扫描失败不会发布部分结果。返回统计包含运行参数、扫描字节/行数、候选行数、SVG 应答数、写入数和拒绝原因。拒绝原因按阶段分别统计行或应答，不能直接相加作为丢弃行数；未通过字节预筛的行不做 JSON 验证。
- 仅接受一个 SVG 或一个独立图元，支持 `circle`、`ellipse`、普通或圆角 `rect`、`polygon` 及单子路径、显式 `Z` 闭合的 `path`（`M/L/H/V/C/S/Q/T`，含相对命令）。拒绝自交、多个图元、变换、裁剪、样式表、外部引用和 DTD。`viewBox` 支持 `meet` 和 `none`；标签忽略描边宽度，按图像坐标顺时针、从最上方的最左点开始等弧长采样。有视口时分别除以视口宽高；独立图元以外接框左上角为原点、最长边为单位。`groupId` 对量化后相同的相对几何保持一致，不区分平移、等比缩放和配色；不保证任意近似轮廓都归在同一组。
- `prepare` 不导出提示词原文。每条清单记录有 `id`（`sft-<记录 SHA-256>-<字节偏移>-<assistant 轮次>`）和 `source`（`file`、从 1 开始的 `line`、从 0 开始的 `byteOffset`、`byteLength`、`sha256`、从 0 开始的 `userTurn` 和 `assistantTurn`）。记录哈希只排除行尾 LF，保留 CR 和存在的 BOM。追查时先核对源文件的整文件 SHA-256，再按字节范围定位并验证记录哈希，最后取对应轮次；跨 full/mini 引用须带数据快照及 `source.file`，不要只用 `id` 作为全局来源键。
- `CorpusTokenizer` 读取模型目录中的 `tokenizer.json`、`tokenizer_config.json`，例如仓库根目录的 `minimind_model`。`Encode` 直接调用 MiniMind 的真实 BPE，不加聊天模板、填充或长度限制。`Identity` 是两个加载文件的带版本号 SHA-256 指纹。
- `DatasetSplit.Split` 把共享 `groupId`、完全相同的有序 token 序列或完全相同的浮点标签视为连通关系；不做近似几何匹配。相同 token 和标签的配对保留首条，其余记录仍参与组连接；同 ID 内容或组不同则报错。同 token 不同标签、同标签不同 token 均保留，但不得跨集合。
- 按种子和每个连通组的最小 `groupId` 排序，验证集和测试集各取约 10% 的独立组、至少一组，其余进入训练集。独立组不足三组时报错。输出将图片标签转换为 `coefficients`，且保留每条入选记录完整的 `source` 对象（包括 SHA-256 和行号）；被去重的记录不另行输出。划分接受最多 1024 个非负 Int32 token ID；模型词表和更低的序列长度上限应由读取方通过 `PairData.Read` 指定。

## 训练产物兼容性

`model.bin` 和 `last.checkpoint` 已升级为 v2，持久化训练与验证的 `groupId`、`id`、有序 token 和精确系数四类 SHA-256 排除指纹。正式划分之外提供的清单也受相同的跨集合检查；同一清单内相同 ID 的分组、token 或系数冲突会报错。训练与验证合计支持最多 250,000 个唯一 ID。回归头初始偏置仅取训练集标签均值。

v1 归档仍可作为初测记录保留，但 v2 不加载 v1 推理模型或检查点。真实语料复测请用原清单重新训练到新的输出目录，不要续训或覆盖旧归档。

## 本地真实语料审计与归档

以下是本地归档 `artifacts/real-run/a3c1af629833401a8db82a2748245c22/` 的**数据计数**，不是模型指标。计数来自该运行 `full/`、`mini/` 下的 `prepare.json`、`split.json` 或 `audit.json`；提取最大长度为 192，划分种子为 42。

| 输入 | 源记录行 | 候选行 | SVG 应答 | 写入配对 | 去重配对 | 几何组 / 独立组 | 训练 / 验证 / 测试样本（组） |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | --- |
| full：`sft_t2t.jsonl` | 5,109,432 | 391,727 | 1,845 | 10 | 10 | 5 / 5 | 5 / 1 / 4（3 / 1 / 1 组） |
| mini：`sft_t2t_mini.jsonl` | 905,718 | 17,344 | 100 | 0 | 0 | 0 / 0 | 未切分 |

从 `FourierTokens` 运行以下命令可生成新的独立审计归档；正式 v2 审计固定为 24 轮、隐藏宽度 32、1 层、种子 42，只用验证集选模，选定后才评估测试集。成功运行由 `artifacts/real-run/latest.json` 指向。

```powershell
dotnet test .\Tests\FourierTokens.Tests.csproj -c Release --filter 'TestCategory=RealCorpus'
```

测试通过正式程序集分别处理 full 和 mini，在 `artifacts/real-run/<运行 ID>/` 下保留 `settings.json`、`overlap.json`，以及各输入独立的目录。`prepare.json` 含源文件和配对清单的 SHA-256；成功切分时 `split.json` 含各集合的样本数、组数及文件 SHA-256；成功训练和评估后查 `training/metrics.json`、`evaluate.json` 和 `result.json`（含预测样本 ID）。`overlap.json` 记录提取结果中按记录哈希与 assistant 轮次匹配的来源重叠，以及精确配对重叠；它不证明原始文件彼此独立。Full 必须成功完成训练、评估和预测。Mini 不足 3 个独立组时，测试验证正式拆分器明确拒绝且没有模型，并在 `mini/audit.json` 记录原因（零配对为 `no eligible pairs`）。其他错误仍会使测试失败；不会合并或重用数据。

本地用 `$run` 手动运行时同样按运行 ID、`full/` 和 `mini/` 分开归档，留存 `prepare.json`、配对/切分清单、对应的训练及评估报告；引用指标时标明运行 ID、数据快照、划分及预算，不混用不同运行数值。快速测试可跳过全量扫描：

```powershell
dotnet test .\Tests\FourierTokens.Tests.csproj -c Release --filter 'TestCategory!=RealCorpus'
```
