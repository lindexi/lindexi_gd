# 文档编辑模式的可选能力

`DocumentEditingMode` 构造函数只接收名称和扩展名。通用代码模式额外需要高亮语言标识。缩进、粘贴、注释等可选能力通过 `init` 属性按需配置，不逐层转发可选构造参数。专用模式在自己的构造函数里赋值；通用模式在 `CodeDocumentEditingModes` 注册处使用对象初始化器。模式会被复用，策略不保存编辑器实例或选区状态。

`ShortcutManagerHelper` 统一注册 Ctrl+/，从当前编辑器的模式读取 `Comments`。未配置时不修改文本。新语言可直接复用 `LineCommentStrategy` 或 `BlockCommentStrategy`；特殊语法可派生 `CommentStrategy`。块注释按文本标记判断，不依赖高亮，也不解析嵌入语言。测试入口为 `DocumentEditingModeTests`。
