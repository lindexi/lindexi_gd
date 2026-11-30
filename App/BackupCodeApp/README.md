# 代码工作区备份

在 Windows 上使用支持 `.slnx` 的 Visual Studio 或 .NET SDK 打开 `BackupCodeApp.slnx`，将 `BackupCodeApp.Wpf` 设为启动项目。运行应用需要 .NET 8 Windows Desktop Runtime；要记录链接目标的 Git 信息，还需让 `git` 在 `PATH` 中可用。

选择源工作区，并选择或输入工作区以外的保存目录。保存目录不存在时会自动创建。「仅导出 XML」只生成一份总清单，不创建链接目录或 `Link.xml`；「开始备份」会新建 `Backup-<时间戳>` 目录，其中包含：

- `Files/`：保留原目录层级和名称。目录链接以同名实体目录表示，其中的 `Link.xml` 记录目标和状态。非 Git 容器内的普通文件会复制，内层链接会继续解析；到达 Git 工作树时停止扫描，不复制工作树内容。`Link.xml` 中的 `Git` 记录仓库根目录、仓库内相对路径（`.` 表示根目录）、提交号和可用的 `origin` URL。断链也保留实体目录，状态为 `Missing`。不应用 `.gitignore`。
- `Backup.xml`：`WorkspaceBackup` 根元素以 `Version="1"` 标识树形清单。`File`、`Directory` 和 `DirectoryLink` 按目录层级嵌套，`Path` 保留工作区相对路径。`DirectoryLink` 记录原始链接目标和 Win32 解析后的路径；若目标属于 Git 工作树，`Git` 还记录仓库根目录、`HEAD` 提交、仓库内相对路径及可用的 `origin` URL。文件链接不复制，以 `SkippedFile` 标记。元素名和属性名使用 PascalCase。

备份和仅导出 XML 都会忽略任意层级中名为 `.coding-agent`、`TestResults` 或 `artifacts` 的目录（不区分大小写），不影响同名普通文件。

断链、缺少提交或 Git 不可用时，应用会在对应清单条目下记录警告。Git 提交只标识 `HEAD`：链接到的 Git 工作树内未提交和未跟踪的内容不在备份内。清单含本机路径和仓库 URL，对外分享前请检查。备份不会覆盖已存在的目录。

测试项目在临时目录中创建数据，并对上一级的 `Reference` 进行只读枚举，不引用其中的项目文件。运行链接测试需要允许创建符号链接（在 Windows 上可启用开发人员模式或使用具备相应权限的账户）。
