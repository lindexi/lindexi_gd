# 小希输入法图形资源生成工具

独立的 WPF 工具，使用 Windows 和 .NET 10 SDK。工具不加入产品解决方案，生成结果写入各自的可执行文件目录。

在本目录按需运行：

| 命令 | 输入 | 输出 |
| --- | --- | --- |
| `dotnet run --project XiIcon` | `Program.cs` 中的手绘矢量路径 | `Icons/XiaoXiIme.ico`、`Icons/XiaoXiIme.png` |
| `dotnet run --project KeyboardArt` | `KeyboardArt/Source.png` | `Output/ControlCenter/Keyboard.png` |

检查各输出目录中的 `Preview.png` 后，将选用的资源按相对路径从 `Icons/` 或 `Output/` 复制到 `src/XiaoXiIme.ImeUi.Avalonia/Assets/`。
