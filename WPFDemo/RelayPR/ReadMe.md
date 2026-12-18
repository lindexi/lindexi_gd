# WPF PR 挑拣工作教程

本教程用于下一轮对话：用户给出一个上游 GitHub PR 后，直接执行挑拣；Builder 无法自动应用补丁时，交由子智能体处理冲突，随后恢复原流程，直到目标 PR 创建或复用成功。

## 1. 确认工作目录和推送目标

- 以下命令从 `RelayPR` 根目录运行。Builder 位于 `WpfRuntime/eng/Builder/Builder.csproj`，其使用说明见 `WpfRuntime/readme.md` 的 **Relay an Existing Pull Request**。
- 目标仓库是 `WpfLab/WpfRuntime`，通常使用 `origin` 和基线 `main`。确认 `origin` 的有效推送地址是 **`git@github.com:WpfLab/WpfRuntime.git`**，不要通过 HTTPS 推送。若配置有 `pushurl`，它优先于 `url`；具备条件时还应核对 Git 解析后的实际地址。源 PR 和最终 PR 的网页链接仍然使用 HTTPS。
- 使用环境已配置的 `GITHUB_TOKEN` 访问 GitHub API；Git 推送使用现有 SSH 凭据。不要打印令牌、将其放入命令行或写入文件。

## 2. 运行 Builder

通过 `dotnet run` 执行以下命令，将 `<源 PR URL>` 换成用户给出的完整链接：

```powershell
dotnet run --project WpfRuntime/eng/Builder/Builder.csproj -- relay-pr --pull-request "<源 PR URL>" --target-remote origin --workspace-root Tools
```

从首次运行就指定 `--workspace-root Tools`：这样生成的隔离工作区在当前仓库工作区内，可供子智能体编辑，且成功后仍会保留。记录 Builder 日志中的实际 `Relay workspace`，不要猜测目录名。成功则直接跳到第 5 步。默认不执行本地构建，由目标 PR 的 GitHub Actions 验证；除非用户明确要求并确认允许执行上游变更中的构建逻辑，否则不要加 `--allow-untrusted-build`。

## 3. Builder 遇到冲突时，委派子智能体

Builder 返回退出码 `3` 且报告补丁冲突时，读取完整日志，定位这几个路径：

- `<relay-workspace>/repository`：隔离 Git 仓库，所有冲突编辑只能在这里做。
- `<relay-workspace>/source.patch`：完整的上游补丁，既包含冲突文件，也包含可能未冲突的修改与新增文件。
- `<relay-workspace>/AI_PATCH_CONFLICT_PROMPT.zh-CN.md`：Builder 生成的上下文和操作说明；`state.json` 记录分支、推送地址等恢复状态。

把实际路径、源 PR 和冲突清单交给子智能体。要求它先确认工作树和索引状态，再结合目标基线、补丁与调用方解决冲突：保留目标仓库仍有效的行为，合入上游修改意图，不整文件机械选边，也不顺手重构。让它汇报改了哪些文件、是否已暂存、验证结果及剩余事项。不要让子智能体提交、推送、合并、变基或执行 `cherry-pick`。

**注意：日志中的冲突不等于当前工作树里还有冲突标记。** Builder 在手工模式下可能在检测冲突后重置工作树。若已重置，可按 Builder 提示在隔离仓库中物化补丁（仅在环境允许该 Git 操作时），或者让子智能体从干净基线手工适配**整个补丁**。若工作树已经包含适配后的改动，不要再应用 `source.patch`。

## 4. 暂存、检查并恢复 Builder

1. 核对当前仓库、分支和基线，确认改动只涉及本次挑拣。按 `source.patch` 和实际适配需要逐项核对文件，覆盖修改、添加、删除以及目标已包含等价实现的情况。不要对整个工作树盲目暂存。
2. 暂存已解决的改动，确认没有未合并索引项、没有遗留冲突标记，并检查暂存差异与新增行的尾随空白。若环境允许使用 Git，可用 `git diff --cached --check` 检查；**不要自行提交**，恢复时 Builder 会提交索引内的内容。
3. 如果环境不允许直接运行 Git，但允许通过 `dotnet run` 执行 C# 单文件项目，可在 `Tools` 下用 `LibGit2Sharp` 辅助检查和暂存。前次使用了本机缓存的 `0.31.0`：先验证仓库路径、分支、基线与文件清单，再用 `Commands.Stage` 暂存指定路径，并比较 `HEAD` 与索引、检查未合并项和新增行。不要复用上一次 PR 的硬编码路径、SHA 或预期文件数量。辅助项目不应启动外部 Git 进程、读取凭据或执行提交和推送。
4. 使用 Builder 日志给出的恢复命令，或从根目录运行下列命令。参数指向 **relay 工作区根目录**，不是其中的 `repository`；不要同时加 `--workspace-root` 或重新开启一轮挑拣。

```powershell
dotnet run --project WpfRuntime/eng/Builder/Builder.csproj -- relay-pr --resume-workspace "Tools/<本次工作区目录>"
```

若失败，先读完整日志区分索引、SSH 推送和 GitHub API 等问题。处理根因后继续使用同一个工作区恢复，不要改写 `state.json` 或重复应用补丁。如果推送已经成功但 PR 创建失败，要如实报告当前阶段，不要称为挑拣成功。

## 5. 核对结果并汇报

以 Builder 的退出码、`Relay branch published` 和 `Target pull request` 为准。向用户报告目标 PR 链接、推送分支和验证状态；有冲突时简述处理结果。若本地构建未运行或被依赖阻塞，不要把成功推送误报成编译或测试通过。

**已完成示例：** [dotnet/wpf#12148](https://github.com/dotnet/wpf/pull/12148) 首次检测到 9 个冲突文件；子智能体适配补丁后，实际暂存并检查了 11 个文件（含 2 个新增文件）。恢复 Builder 后，通过 SSH 推送 `t/bot/PR_12148`，目标 PR 为 [WpfLab/WpfRuntime#46](https://github.com/WpfLab/WpfRuntime/pull/46)。本地构建受缺失的 .NET 8 `win-x86` AppHost 阻塞，未验证编译和测试。

## 6. 等待出包并生成上游 PR 回复草稿

1. 只处理用户指定的 PR，跳过明确排除的 PR。等待目标仓库的 GitHub Actions 发布 NuGet 包后，使用 `ExecuteCommand` 的内建 `gh` 查询读取目标 PR 正文及评论，不要用网页抓取或搜索结果代替。例如：`argv: ["gh", "pr", "view", "https://github.com/WpfLab/WpfRuntime/pull/61", "--comments"]`。
2. 从目标 PR 正文的 `Source-PR` 确认应回帖的上游原始 PR。检查 `github-actions[bot]` 的 `WPF NuGet Build` 评论，只有 `Result` 为 `Succeeded` 且 `Published NuGet` 中有 `WpfLab.WpfRuntime` 的版本号和包链接时，才生成草稿。若尚未出包或构建失败，只报告当前状态，等待发布后重新查询。分支已推送、PR 已创建或仅有构建制品都不代表 NuGet 已发布。
3. 按下方模板组装英文回复。从同一条 `Published NuGet` 记录原样复制 `<完整版本号>` 和 `<NuGet 包 URL>`，将 `<目标 PR URL>` 替换为对应的 `WpfLab/WpfRuntime` PR 链接。回复供用户粘贴到 **上游原始 PR**，默认不自动发布。
4. **直接输出可复制粘贴的 Markdown 正文，不得在行首添加 `>` 作为引用标记。** 保留模板中的空行、链接和 XML 代码块，不输出示例最外层的四反引号，不在正文中添加额外说明。处理多个 PR 时，按上游原始 PR 分别输出，原始 PR 链接放在各自正文之外，方便区分。

````markdown
Thanks for your contribution!

I’ve cherry-picked your changes into [WpfRuntime](https://github.com/WpfLab/WpfRuntime) and published a preview NuGet package via GitHub Actions.

You can try out your changes directly in your own WPF application without building WPF from source. Simply add the following package reference to your application's `.csproj` file:

```xml
<PackageReference Include="WpfLab.WpfRuntime" Version="<完整版本号>" />
```

📦 [NuGet](<NuGet 包 URL>) · [Related PR](<目标 PR URL>)
````

## 7. 经明确授权后自动回帖

根目录 `ReplyToPr.cs` 是 .NET 10 单文件程序。默认只预览；挑拣、生成草稿或配置令牌均不表示授权发布。仅当用户明确授权向指定上游 PR 回帖时，按第 6 节核对后，逐个执行发布，不并发处理同一个 PR。

用户可以在挑拣时一并授权，也可以在目标 PR 创建后单独授权。例如：

- **挑拣时授权**：“请挑拣 dotnet/wpf #12213 和 #11974，出包成功后，授权你自动回帖。”
- **挑拣后授权**：“授权你对 WpfLab/WpfRuntime #64 和 #65 对应的上游 PR 自动回帖。”

授权仅限本次明确列出的 PR，不延续到后续挑拣任务。若用户提供的是目标 PR 编号，先从各自的 `Source-PR` 核对上游编号。确认对应关系和出包结果后，无需再次询问，按第 6 节模板逐条发布并返回评论链接。若尚未出包，报告当前状态；脚本不会在后台等待，需在出包后重新检查。

从 `RelayPR` 根目录执行：

- 预览：`dotnet run --file ReplyToPr.cs -- 64`
- 授权发布示例：`dotnet run --file ReplyToPr.cs -- 64 --publish-to 12213`。第一个编号属于 WpfLab/WpfRuntime，第二个编号必须是明确授权的 dotnet/wpf 上游 PR。

程序通过 GitHub REST API 再次核对来源、分支、当前提交的构建结果和出包信息。未出包时退出，不后台轮询。发布使用环境变量 `GITHUB_TOKEN`，账号必须是挑拣 PR 作者且能在上游发表评论。检查到该账号已有对应回复时跳过并输出原链接。仅在收到新评论链接后报告发布成功；超时或结果不明时先核对上游评论，不盲目重试。
