# 小希输入法 NativeAOT 构建器

在 Windows x64 上，GUI 线程退出时，IMM32 可能在原版 NativeAOT 已分离该线程后调用 `ImeSelect(FALSE)`，以取消选中输入法。此时 NativeAOT 会在进入 C# 方法体前终止整个宿主进程。为避免这一崩溃，构建器为小希输入法生成定制 SDK，让 `ImeSelect` 在原生入口检测到线程已分离时直接返回 `FALSE`。

上游问题：[dotnet/runtime#139986](https://github.com/dotnet/runtime/issues/139986)

在 Windows x64 上从本目录运行，默认输出到仓库同级的 `DotNetSDK`。

```powershell
dotnet run Builder/Build.cs
```
