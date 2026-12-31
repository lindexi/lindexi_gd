# Knowledge Base

该目录用于沉淀可复用的开发经验。阅读时先找“当前问题属于哪一类”，再进入对应文档，不需要一次性通读全部内容。

## 快速入口

| 我想了解什么 | 先看哪篇 |
|---|---|
| Copilot 聊天历史 XML 如何按会话落盘 | `Design/Copilot-Chat-History-Xml.md` |
| Copilot 聊天日志如何注入与按会话落盘 | `Design/Copilot-Chat-Logging.md` |
| Copilot 如何同时维护人类会话和 AgentSession | `Design/Copilot-AgentSession-And-HumanSession-Split.md` |
| Copilot 如何延迟序列化 AgentSession 并写入日志 | `Design/Copilot-AgentSession-State-Provider-And-Logging.md` |
| Copilot SendMessage 如何拆成可立即返回的分阶段结果 | `Design/Copilot-SendMessage-Staged-Result.md` |
| Copilot 流式思考、工具调用和正文为何改成消息片段集合 | `Design/Copilot-Streaming-Message-Items-And-Workspace-Tools-Async.md` |
| Copilot 工具调用如何接入人工审批按钮与执行等待 | `Design/Copilot-Streaming-Message-Items-And-Workspace-Tools-Async.md` |
| 编辑模式如何扩展 Ctrl+/ 和其他可选能力 | `Design/Document-Editing-Mode-Strategies.md` |
| 代码着色三分类与扩展名路由如何工作 | `Avalonia/Code-Highlighting-Categories-And-Extensions.md` |
| Markdown 输入卡顿如何调查与自动化测量 | `Avalonia/Markdown-Highlighting-Performance.md` |
| 如何在其他项目复用文本着色性能优化经验 | `Workflow/Text-Highlighting-Performance-Optimization-Playbook.md` |
| Copilot 派生命令为什么会进入新会话 | `Design/Copilot-New-Session-Command-Behavior.md` |
| Copilot 如何拿到当前工作路径默认工具 | `Design/Copilot-Workspace-Default-Tools.md` |
| Copilot 主副工作区路径如何协同 | `Design/Copilot-Workspace-Primary-And-Secondary-Paths.md` |
| 编辑器右键命令模式与本地转换能力如何扩展 | `Design/Command-Pattern-And-Local-Transform.md` |
| 左侧文件夹树与文件夹查找怎么接进来 | `Avalonia/Folder-Explorer-And-Folder-Find.md` |
| 目录树如何跟随当前文档并适配深色主题 | `Avalonia/Folder-TreeView-Selection-And-Theme.md` |
| 编辑器选区如何发送到 Copilot 聊天 | `Design/TextEditor-Selection-To-Copilot-ContextMenu.md` |
| 回车自动缩进策略与语言感知 | `Design/Auto-Indent-Strategy.md` |
| 聊天气泡模板与 MVVM 边界怎么拆 | `Design/MVVM-Layer-Responsibilities-And-ChatTemplateSelector.md` |
| Markdown 链接为何能高亮并支持命中测试 | `Avalonia/Markdown-Url-Highlighting.md` |
| Markdown 粘贴图片如何保存与插入引用 | `Design/Markdown-Image-Paste.md` |
| 默认快捷键和文件选择器在哪里接入 | `Avalonia/Shortcut-Defaults-And-FilePicker.md` |
| 标签页右键菜单如何定位到文件资源管理器 | `Avalonia/TabBar-ContextMenu-And-Explorer.md` |
| 标签关闭前如何提示未保存内容并写入临时快照 | `Avalonia/Unsaved-Tab-Close-And-Temp-Autosave.md` |
| XAML 命名有哪些额外约束 | `Avalonia/Xaml-Naming-Notes.md` |
| 编辑器行号如何渲染与同步 | `Avalonia/Line-Number-Renderer.md` |
| 功能开发完成后如何自检 | `Workflow/Feature-Delivery-Checklist.md` |

## 分类索引

### `Avalonia/`

| 文档 | 主题 | 适用场景 |
|---|---|---|
| `Code-Highlighting-Categories-And-Extensions.md` |
| `Find-Replace-Panel.md` | 查找替换面板与搜索选项组织方式 | 扩展查找栏、正则选项、文件夹搜索结果展示时 |
| `Folder-Explorer-And-Folder-Find.md` | 左侧文件夹树与文件夹查找的组织方式 | 增加资源管理器、扩展文件夹查找、排查结果定位链路时 |
| `Folder-TreeView-Selection-And-Theme.md` | 目录树跟随当前文档与深色主题样式 | 调整目录树联动、选中态、Chevron 配色时 |
| `Line-Number-Renderer.md` | 编辑器行号渲染与跨行处理 | 需要显示行号、处理自动换行跨行、优化行号绘制性能时 |
| `Markdown-Url-Highlighting.md` |
| `Shortcut-Defaults-And-FilePicker.md` | 快捷键默认方案与文件选择器注入 | 新增命令、调整快捷键、接入打开/保存对话框时 |
| `TabBar-ContextMenu-And-Explorer.md` | 标签栏右键菜单与文件资源管理器联动 | 扩展标签交互入口、定位文件时 |
| `Unsaved-Tab-Close-And-Temp-Autosave.md` | 标签关闭确认与临时快照自动保存 | 需要避免草稿丢失、扩展关闭确认或恢复策略时 |
| `Xaml-Naming-Notes.md` | XAML 命名补充约束 | 新增或重构视图、补 `x:Name` 时 |

### `Design/`

| 文档 | 主题 | 适用场景 |
|---|---|---|
| `Auto-Indent-Strategy.md` | 回车自动缩进策略与语言感知 | 实现或调整回车换行时的智能缩进行为、扩展新语言支持时 |
| `Command-Pattern-And-Local-Transform.md` | 编辑器右键命令模式与 Copilot 本地转换 | 扩展右键菜单能力、增加 URL/命令/编码转换处理时 |
| `Copilot-AgentSession-And-HumanSession-Split.md` | Copilot 人类会话与 AgentSession 分层 | 需要让模型上下文改走 `AgentSession`、恢复机器记忆、准备对话压缩时 |
| `Copilot-AgentSession-State-Provider-And-Logging.md` | Copilot AgentSession 延迟序列化与日志边界 | 调整日志接口、排查 `AgentSessionState` 落盘时机、准备独立会话恢复能力时 |
| `Copilot-SendMessage-Staged-Result.md` | Copilot SendMessage 分阶段返回结果 | 需要让调用方立即拿到消息对象、聊天客户端创建任务与最终运行任务时 |
| `Copilot-Chat-History-Xml.md` | Copilot 聊天历史 XML 落盘约定 | 需要查会话归档结构、补历史浏览或反序列化读取时 |
| `Copilot-Chat-Logging.md` | Copilot 聊天日志注入与按会话文件落盘 | 需要替换日志实现、调整日志目录、排查某个会话记录时 |
| `Copilot-New-Session-Command-Behavior.md` | Copilot 派生命令的新会话策略 | 调整右键发送、翻译、润色、本地展示结果的会话归属时 |
| `Copilot-Streaming-Message-Items-And-Workspace-Tools-Async.md` | Copilot 流式消息片段、人工审批工具与工作区工具异步化 | 调整思考/工具/正文交错输出、接入人工审批工具、排查工具执行卡顿时 |
| `Copilot-Workspace-Default-Tools.md` | Copilot 默认工作路径工具接入方式 | 扩展默认只读工具、排查打开文件夹后的仓库查阅能力时 |
| `Copilot-Workspace-Primary-And-Secondary-Paths.md` | Copilot 主副工作区路径协同规则 | 需要区分目录工作区与当前文档目录、排查相对路径解析时 |
| `Markdown-Image-Paste.md` | 粘贴策略模式与 Markdown 图片粘贴 | 扩展粘贴行为、支持剪贴板图片保存与引用插入、自定义保存路径模板时 |
| `MVVM-Layer-Responsibilities-And-ChatTemplateSelector.md` | 聊天消息模板选择与 MVVM 职责边界 | 调整 Copilot 聊天 UI、梳理 Model/View/ViewModel 责任时 |
| `TextEditor-Selection-To-Copilot-ContextMenu.md` | 文本选区发送到 Copilot 聊天的完整链路 | 理解编辑器与 Copilot 侧栏的协作边界时 |

### `Workflow/`

| 文档 | 主题 | 适用场景 |
|---|---|---|
| `Feature-Delivery-Checklist.md` | 功能交付检查清单 | 实现完成后做构建、自测、回归与文档收口时 |
| `AgentLib-Tests-Coverage-And-MSTest-Notes.md` | AgentLib 单元测试覆盖与 MSTest 注意事项 | 重新搭建 AgentLib.Tests、补纯逻辑测试、排查 MSTest 常见实现问题时 |

## 阅读建议

1. 先读与当前问题直接相关的那一篇。
2. 如果改动跨越 UI、ViewModel、交互流程，再补读同分类下的关联文档。
3. 如果文档约定和代码现状不一致，以代码当前实现为准，并补充更新文档。
