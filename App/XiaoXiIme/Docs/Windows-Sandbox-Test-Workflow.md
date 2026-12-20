# Windows 沙箱中的源码构建与测试工作流

> 当前传统 IMM32 真实安装与自动按键排查进度见 [IMM32 排查交接](./IMM32-Handoff.md)。本文“已验证”是历史工作流记录，不是本次功能复验；具体 IMM32 批次结果和未覆盖项见[自动化增量验证报告](./IMM32-Automation-Validation-Report.md)。单独的沙箱探针仅证明基础设施可用，不证明下文源码构建或输入法业务验证。

本文给出 Windows 沙箱中验证托管源码的命令与证据要求，不是完整发行包的发布教程。示例 `dotnet` 命令需通过能执行 SDK 命令的沙箱入口运行；当前 `XiaoXiIme.SandboxRunner` 只提供专用场景，不是通用命令执行器。整包安装及集成验证见 [CLI 操作说明](../src/XiaoXiIme.Cli/README.md)。

## 已验证结论

已经实际验证以下流程可用：

1. 将整个 XiaoXiIme 仓库推送到 Windows 沙箱。
2. 通过仓库内的可执行入口启动子进程。
3. 在子进程中调用沙箱里的 `dotnet`。
4. 在仓库根目录执行等价于以下命令的操作：

   ```powershell
   dotnet run --project src/XiaoXiIme.Cli/XiaoXiIme.Cli.csproj -- system-test-plan --json
   ```

5. NuGet 还原、CLI 编译和 CLI 启动成功。
6. 命令退出码为 `0`，JSON 输出成功写入并拉回工作区。
7. 在沙箱中执行 `dotnet build XiaoXiIme.slnx -c Release` 也已成功。

因此，普通托管代码修改可以采用“推送完整源码，在沙箱内构建和运行”的模式，不必为每次修改重新生成完整的自包含集成测试负载。

## 为什么需要仓库内的启动入口

沙箱执行接口不是通用终端。它要求：

- 推送一个位于工作区内的目录；
- 指定该目录中的一个可执行文件作为入口；
- 入口文件必须随目录一起上传；
- 不能直接把 `dotnet run ...` 作为任意命令字符串交给沙箱执行。

因此，源码构建实验需要随任务上传一个支持 SDK 命令的启动器。历史实验使用了这种入口；当前 `tests/XiaoXiIme.SandboxRunner/` 并不实现通用 `dotnet` 转发。它只能执行其源码注册的场景，且应上传发布后的可执行文件及依赖，不是仅上传源码就能启动。

概念流程如下：

```text
工作区完整仓库
    ↓ 推送
Windows 沙箱任务目录
    ↓ 启动随任务上传的专用构建入口
构建入口（概念示例）
    ↓ ProcessStartInfo("dotnet")
dotnet build / dotnet test / dotnet run
    ↓
sandbox-output/
    ↓ 只拉回该目录
操作者指定的本地结果目录
```

## 推荐的启动器行为

正式的沙箱启动器应完成以下工作：

1. 根据自身位置定位仓库根目录，而不是依赖固定的绝对路径。
2. 使用 `ProcessStartInfo("dotnet")` 启动 SDK 命令。
3. 设置 `WorkingDirectory` 为仓库根目录。
4. 使用 `ArgumentList` 逐个传递参数，避免手工拼接和转义命令行。
5. 设置 `UseShellExecute = false`。
6. 重定向标准输出和标准错误。
7. 并行读取标准输出和标准错误，避免输出缓冲区造成进程阻塞。
8. 为命令设置超时；超时后终止整个进程树。
9. 将退出码、标准输出、标准错误和执行信息写入固定结果目录。
10. 将子进程的非零退出码传递给沙箱执行接口，避免失败被报告为成功。

推荐的结果目录结构：

```text
sandbox-output/
├── result.json
├── stdout.txt
├── stderr.txt
├── test-results/
│   └── *.trx
└── logs/
```

本地回收目录由操作者指定，不要让它与下一次推送的源码目录重叠。整仓拉回会把源码混入结果，掩盖 `result.json`、TRX 和退出码。启动器应写入沙箱内仓库根目录下的 `sandbox-output`，沙箱执行接口只拉回该目录。

`result.json` 至少应记录：

- 执行的操作；
- 项目或解决方案路径；
- 完整参数列表；
- 开始和结束时间；
- 退出码；
- 是否超时；
- 标准输出和标准错误文件的相对路径。

## 运行 `dotnet run`

用于验证 CLI 编译和启动的推荐命令为：

```powershell
dotnet run --project src/XiaoXiIme.Cli/XiaoXiIme.Cli.csproj -- system-test-plan --json
```

启动器应按以下方式构造参数，而不是将整行命令作为一个字符串：

```text
run
--project
<仓库根目录>\src\XiaoXiIme.Cli\XiaoXiIme.Cli.csproj
--
system-test-plan
--json
```

该命令是非破坏性的，适合作为沙箱环境的基础连通性检查。它可以验证：

- .NET 10 SDK 是否可用；
- NuGet 还原是否可用；
- CLI 是否能成功编译；
- AppHost 和托管运行时是否能启动；
- 中文及 JSON 输出是否能写入结果文件。

## 运行构建

沙箱中的完整 Release 构建命令为：

```powershell
dotnet build XiaoXiIme.slnx -c Release
```

已确认该命令能够在沙箱中完成整个解决方案的还原和构建，包括普通测试项目和 Windows 目标项目。

建议启动器将构建输出保存为文件，并保留非零退出码。后续可增加二进制日志：

```powershell
dotnet build XiaoXiIme.slnx -c Release -bl:sandbox-output/logs/build.binlog
```

## 运行测试

不要只根据 `dotnet test` 进程退出码判断测试已经执行。曾观察到对整个 `.slnx` 执行测试时退出码为 `0`，但输出中没有测试发现或测试执行摘要。这可能形成“假绿”。

更稳妥的方式是逐个执行测试项目，并生成 TRX：

```powershell
dotnet test tests/XiaoXiIme.Cli.Tests/XiaoXiIme.Cli.Tests.csproj --logger "trx;LogFileName=cli.trx" --results-directory sandbox-output/test-results
dotnet test tests/XiaoXiIme.Dictionary.Tests/XiaoXiIme.Dictionary.Tests.csproj --logger "trx;LogFileName=dictionary.trx" --results-directory sandbox-output/test-results
dotnet test tests/XiaoXiIme.ImeCore.Tests/XiaoXiIme.ImeCore.Tests.csproj --logger "trx;LogFileName=ime-core.trx" --results-directory sandbox-output/test-results
dotnet test tests/XiaoXiIme.ImeIpc.Tests/XiaoXiIme.ImeIpc.Tests.csproj --logger "trx;LogFileName=ime-ipc.trx" --results-directory sandbox-output/test-results
dotnet test tests/XiaoXiIme.ImeModule.Tests/XiaoXiIme.ImeModule.Tests.csproj --logger "trx;LogFileName=ime-module.trx" --results-directory sandbox-output/test-results
dotnet test tests/XiaoXiIme.IntegrationTests/XiaoXiIme.IntegrationTests.csproj --logger "trx;LogFileName=integration.trx" --results-directory sandbox-output/test-results
```

Windows TSF 测试可单独运行：

```powershell
dotnet test tests/XiaoXiIme.TsfModule.Tests/XiaoXiIme.TsfModule.Tests.csproj --logger "trx;LogFileName=tsf-module.trx" --results-directory sandbox-output/test-results
```

启动器还应验证：

- 预期的 TRX 文件确实存在；
- TRX 中发现的测试数大于零；
- 没有失败测试；
- 没有因路径或筛选错误导致零测试执行。

## 哪些修改适合直接在沙箱内构建和测试

以下类型通常不需要重新生成完整集成负载：

- `XiaoXiIme.Foundation` 模型修改；
- `XiaoXiIme.Dictionary` 逻辑修改；
- `XiaoXiIme.ImeCore` 状态机修改；
- `XiaoXiIme.ImeIpc` 协议和 IPC 托管逻辑修改；
- 候选窗口状态映射与控制逻辑修改；
- 普通 CLI 命令逻辑修改；
- xUnit 单元测试和非安装型集成测试修改。

推荐流程：

```text
修改代码
→ 本地快速 build/test
→ 推送完整仓库到沙箱
→ 沙箱内 dotnet build/test/run
→ 拉回 TRX、日志和 JSON 结果
```

## 当前测试覆盖边界

现有托管测试和管理员沙箱冒烟主要验证基础合同与单场景可达性。以下产品级验证仍需单独建设：

- 正式词库高层按键、候选排序/选择以及全拼/小鹤完整覆盖；
- 候选窗口真实定位、屏幕边界、交互和多 DPI 视觉测试；
- 传统 IME 多应用、多会话及组合/取消/提交全链路；
- 用户词库持久化、损坏恢复和 Host/IPC/UI 生命周期异常；
- 正式 package 性能、长时间输入、安装升级卸载及 x86/x64 目标应用矩阵。

TRX 全绿或 `integration-run` 的单 EDIT `xx -> 小希` 冒烟通过，不得作为这些项目已经完成的依据。

## Native AOT 和系统级测试的边界

沙箱内存在 .NET 10 SDK，并不意味着所有 Native AOT 发布一定可用。发布下列项目通常还需要 Visual C++ 链接器和对应架构工具链：

- `XiaoXiIme.ImeModule`；
- `XiaoXiIme.TsfModule`；
- x86/x64 原生 ABI 测试宿主。

历史批次曾在沙箱中运行旧版 `payload-build`（当前 CLI 不再提供此命令）：

- 解决方案 Release 构建成功；
- 后续某个 Native AOT 发布步骤失败；
- 流程退出码为 `10`；
- 当前日志不足以确定是缺少 C++ Build Tools、x86 工具链还是具体发布参数问题。

因此，在确认沙箱具有完整 Native AOT 前置条件之前，应采用分层策略：

### 托管测试层

在沙箱内直接执行 `dotnet build`、`dotnet test` 和 `dotnet run`。

### 原生发布层

分别发布 `win-x86` 和 `win-x64` 原生组件，并保留完整发布日志。失败时应拉回日志，而不是只拉取成功后才存在的负载目录。

### 系统安装层

只有验证以下行为时才执行完整负载流程：

- 传统 IME 安装和卸载；
- TSF 注册与 COM 激活；
- Windows 注册表变化；
- 系统输入法切换；
- 真实键盘输入和上屏；
- 测试后的清理与回滚。

这些测试会修改 Windows，只能在可丢弃、可还原的沙箱或专用 VM 中以管理员权限执行。是否需要确认参数取决于实际命令，见 [CLI 操作说明](../src/XiaoXiIme.Cli/README.md)。

## x86/x64 负载为什么仍然需要保留

传统 IME DLL 和 TSF InProc COM DLL 会加载到目标应用进程中，DLL 位数必须与加载进程一致。因此系统级验证仍需同时提供：

```text
win-x86
win-x64
```

沙箱内具备 .NET 10 SDK，只能减少托管代码反复发布的成本，不能消除原生组件的架构要求。

## 输出编码注意事项

实验中发现：

- 沙箱远端实时控制台中的中文可能显示为乱码；
- 重定向后写入并拉回的 UTF-8 文本内容正常。

因此不要依赖远端控制台的中文显示判断结果。推荐：

1. 始终重定向标准输出和标准错误；
2. 将原始输出写入结果文件；
3. 使用 UTF-8 写入 JSON 和文本报告；
4. 以拉回的文件作为诊断依据。

## 结果拉取注意事项

沙箱执行接口可以拉取指定文件或目录。输出路径不存在时，测试命令即使已经失败，结果拉取本身也可能继续报错，掩盖原始失败原因。

启动器应在启动子进程前创建固定结果目录，并且无论成功、失败还是超时，都至少写入：

```text
sandbox-output/result.json
sandbox-output/stdout.txt
sandbox-output/stderr.txt
```

不要只在所有步骤成功后才创建结果目录。

## 安全要求

以下操作不得作为默认沙箱测试自动执行：

- 安装或卸载系统输入法；
- 修改系统级输入法注册表；
- 注册 TSF Profile；
- 需要管理员权限的真实系统集成流程；
- 依赖人工键盘输入且无法保证清理的交互场景。

这类操作必须满足：

- 使用一次性或可还原环境；
- 对命令要求确认令牌的场景（例如 `system-test-run`），按当前帮助传入令牌；
- 检查清理结果，失败时还原测试 VM 或进行受控清理；
- 拉回完整安装、测试和清理报告。

## 当前运行器边界

`XiaoXiIme.SandboxRunner.exe` 不支持 `build`、`test`、`run` 或 `publish-native`，无参数启动也不会运行测试套件。托管测试应按上面的逐项目命令执行，并核对 TRX 的执行数量和失败数。专用运行器的输出位置按实际子命令的参数确定；不要假定它会自动生成本文概念示例中的 `sandbox-output/result.json`。
