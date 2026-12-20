# FourierTokens 数据来源与使用须知

## 来源与署名

FourierTokens 的真实样本从 [MiniMind Dataset（jingyaogong / gongjy）](https://huggingface.co/datasets/gongjy/minimind_dataset) 的 `sft_t2t.jsonl`（full）和 `sft_t2t_mini.jsonl`（mini）提取。[仓库内的数据集 README](../../../../../minimind_dataset/README.md) 将该数据集标为 [CC BY-NC 4.0](https://creativecommons.org/licenses/by-nc/4.0/)。数据集说明列出的上游包括匠数、Magpie-Align、R1-Distill-SFT、COIG、Step-3.5-Flash-SFT 等，并提到 Apache-2.0、CC BY-NC 2.0 等不同许可。该列表不是逐条归属证明；数据集声明也不替代各上游的许可、署名或其他限制。项目代码的许可不自动授予这些数据的使用权。

`prepare` 从相邻的 `user → assistant` 轮次筛出可独立理解的提示和支持的单轮廓 SVG。原提示文本经 MiniMind BPE 转为有序 `tokenIds`，SVG 轮廓经采样和傅里叶变换转成 `coefficients`；再做去重及分组切分。配对清单不写提示原文，但 token 不是匿名化或加密，可能还原提示；轮廓系数也可重建轮廓。提取不会移除原材料的署名或许可义务。

在报告中可用以下署名，并补上实际数据版本或整文件 SHA-256，以及可确认的上游署名及声明：

> 数据来源：jingyaogong / gongjy，[MiniMind Dataset](https://huggingface.co/datasets/gongjy/minimind_dataset)，`sft_t2t.jsonl` / `sft_t2t_mini.jsonl`。数据集标注 [CC BY-NC 4.0](https://creativecommons.org/licenses/by-nc/4.0/)，上游条款可能另有要求。FourierTokens 对原数据做了筛选、分词、SVG 轮廓转换、去重和分组切分。

## 本地运行、追溯与分发

- 本流程仅供本地非商业研究复现，**未完成逐条上游权利核查或商业授权清理**。不要把可运行、可下载或生成了模型权重视为商业使用许可。
- full 与 mini 分开归档；保留运行 ID、源文件及配对清单的 SHA-256、分词器指纹和切分报告。通过清单 `id` 和 `source` 的文件名、字节范围、记录哈希与轮次定位样本；这些字段用于追溯到 MiniMind 文件，不等同于确认原始作者或授权。未确认权利时不要公开提示词、来源样本或足以重建它们的内容。
- 默认不要提交或再分发原始 JSONL、提取提示、token/轮廓配对、切分清单、带样本的报告、模型权重、检查点或样本预测。需要共享时，先审查实际内容、适用的逐项许可和其他权利；仅在明确允许时分发，保留要求的署名、来源与许可链接、版权和其他声明，并标明改动。优先分享流程、汇总计数和不含样本内容的指标。

运行方式及计数口径见 [README.md](README.md)。
