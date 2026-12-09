# XiaoXiIme.Dictionary

发布只构建一份 `Dictionaries/Shared`：`lexicon.bin` 保存按规范读音排序的词条、文本、基础频率和显式词条别名，`symbols.bin` 保存符号，`manifest.json` 用于校验与诊断。不存储各方案的编码键、精确表或前缀表。Moqi 形码单独位于 `Dictionaries/Shape/Moqi/shapes.bin`，供双拼方案共用；全拼不加载也不使用形码。

全拼与六种双拼只切换输入投影。Core 按位置解码、扩展模糊音，将得到的规范音节集合交给有序读音范围查询。候选保留原始输入消费范围；形码在音匹配后按字过滤。基础词频随发布词库保存；用户选词次数、个人词条和学习状态保存在独立用户词典，不写回发布文件。运行时根据基础频率、用户频率和匹配证据排序。

三类 TSV 支持可选的 `---` … `...` YAML 元数据头部；`ParseDocument` 返回元数据及词条，元数据不写入运行时词库。项目术语源为 `data/dictionaries/phonetic/xiaoxiime-project-terms.phonetic.tsv`。

离线构建使用 CLI 的 `dictionary-build-packages <source-directory> <release-output-directory>`；`dictionary-inspect <release-output-directory>/Dictionaries/Shared` 验证并显示共享包计数及 SeWZC 署名。将输出作为完整发布负载替换，不在现有安装内混装或单独更新词库。
