# XiaoXiIme.Cli

`XiaoXiIme.Cli` 提供安装、卸载、诊断、系统测试和词库维护命令。以下 PowerShell 示例从包含 `XiaoXiIme.slnx` 的仓库根目录开始。

## 发布完整发行包

```powershell
dotnet run --project .\src\XiaoXiIme.Builder\XiaoXiIme.Builder.csproj -c Release -- --output .\artifacts\release-001
```

### 安装

```powershell
// 管理员权限
cd artifacts\release-001
.\XiaoXiIme.exe install
```

## 运行方式

在本仓库根目录，可用非破坏性命令查看当前支持的选项及系统测试计划：

```powershell
dotnet run --project src/XiaoXiIme.Cli/XiaoXiIme.Cli.csproj -- --help
dotnet run --project src/XiaoXiIme.Cli/XiaoXiIme.Cli.csproj -- system-test-plan --json
```

`system-test-plan` 只输出计划，不执行测试。使用已发布的 CLI 时，将示例中的 `dotnet run --project src/XiaoXiIme.Cli/XiaoXiIme.Cli.csproj --` 换成 `.\artifacts\cli\XiaoXiIme.Cli.exe`。

## 在测试 VM 安装和卸载

只在有快照、可还原的 x64 Windows 测试 VM 中以管理员权限执行。已安装旧版时，先从旧版实际安装目录运行 `XiaoXiIme.exe uninstall`，确认成功再安装新版。卸载默认保留用户学习词库；只有明确需要删除时才使用 `--purge-user-data`。

通过沙箱推送的文件是临时的。将新版整包复制到任务目录之外，在新包根目录执行：

```powershell
.\XiaoXiIme.exe install .
```

`install` 会注册双架构 IME、启动产品 UI 并等待 IPC 就绪。退出码为 `0` 不代表真实应用已加载新版或输入验收通过。另行比对安装目录的双架构模块与 `System32`（x64）、`SysWOW64`（x86）中的对应文件，再验证实际输入与退出。测试结束后按需卸载：

```powershell
.\XiaoXiIme.exe uninstall
```

## 在测试 VM 执行集成验证

在整包根目录的管理员 PowerShell 中执行传统 IMM32 集成验证：

```powershell
.\XiaoXiIme.exe integration-run . --skip-tsf --report .\results\integration.json
```

`integration-run` 会修改系统：先卸载旧版，再部署测试负载并尝试在结束后清理。它不用于保留安装，也不恢复此前安装的版本；请使用专用、可还原的测试 VM，并检查报告中的清理结果。`--skip-tsf` 表示本次没有验证 TSF；移除它才会加入 TSF ABI 和 COM 激活检查。`system-test-run` 另有自身的 `--confirm` 参数；不要将旧版确认参数添加到 `install`、`uninstall` 或 `integration-run`。

保留完整控制台输出和 JSON 报告，记录本批次、进程退出码以及安装、输入、清理各阶段的结果。局部冒烟不能替代目标应用、x64/x86、焦点切换和生命周期验收。历史记录见 [IMM32 状态与验证交接](../../Docs/IMM32-Handoff.md)及 [VM 安装诊断记录](../../Docs/VM-Ime-Installation-Diagnostics.md)。

## 词库命令

`dictionary-convert-sewzc` 转换源数据；`dictionary-build-packages <source-directory> <release-output-directory>` 离线构建完整的共享词库和独立 Moqi 形码目录；`dictionary-inspect <release-output-directory>/Dictionaries/Shared` 校验共享词库。请使用干净的发布输出目录。这些命令不安装输入法，也不更新现有安装内的词库。

命令建模与解析约定见 [DotNetCampus.CommandLine 使用记录](./Docs/DotNetCampus.CommandLine.md)。
