# VirtualFileExplorer 维护与验证

当前实现见[控件设计](Design.md)和[虚拟文件层设计](VirtualFileLayer.md)。验证时关注以下入口：

| 验证范围 | 入口 |
| --- | --- |
| 路径值、物理目录映射和访问边界 | [Core 单元测试](../../../Tests/VirtualFileExplorer.Core.Tests/VirtualFileExplorer.Core.Tests.csproj) |
| 管理器契约、浏览边界、导航失败或取消后的状态、选择恢复 | [浏览器集成测试](../../../Tests/VirtualFileExplorer.IntegrationTests/VirtualFileExplorer.IntegrationTests.csproj)，覆盖内存和物理管理器场景 |
| 默认控件、地址栏、选择器、模板和交互 | 在 Windows 上运行[示例应用](../../../App/YerrolemwaLearcaynarho/YerrolemwaLearcaynarho.csproj)。应用启动时在临时目录生成演示数据。 |

手工验证时，用地址栏打开子目录，尝试不存在的地址并确认原列表仍保留；切换平铺和详细视图，确认选择一致；最后用演示数据验证目标目录选择和递归删除确认。
