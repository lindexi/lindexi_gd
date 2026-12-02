# 可选生命周期诊断异常逃逸导出

独立复核后，将环境变量读取、原生查询和文件写入纳入诊断保护范围。对 IOException、UnauthorizedAccessException、ArgumentException、NotSupportedException、SecurityException、DllNotFoundException、EntryPointNotFoundException 写 Debug 诊断，避免预期诊断失败逃逸导出。不屏蔽业务失败，也不捕获所有异常。

`tests/XiaoXiIme.ImeModule.Tests/ImeLifecycleDiagnosticsTests.cs` 精确覆盖范围：ImeSetActiveContext 的 null/空/空白/非法路径与 active=0/1 共 6 例，并非完整笛卡尔积；ImeSelect(select=1) 的 null/非法路径共 2 例，HIMC=0。未直接注入磁盘满、权限拒绝、SecurityException、DLL/入口缺失，也未覆盖非零真实 HIMC 的异常路径。非 Windows 提前返回，不能算 Windows 文件错误覆盖。

最后一次专用日志回读：生命周期筛选 `ImeSetActiveContext|ImeSelect|ImeDestroy|ImeLifecycleDiagnosticsTests`，15/15，零失败、零跳过，exit 0，244 ms；不是 15 条真实 Windows 系统场景，归档时未重跑。诊断异常修复后的产品证据见 [run-05](./Run-05-Validation-Evidence.md)。
