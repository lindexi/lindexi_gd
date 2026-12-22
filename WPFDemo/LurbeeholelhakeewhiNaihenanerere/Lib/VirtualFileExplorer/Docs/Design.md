# VirtualFileExplorer 设计

## 职责划分

- `VirtualFileExplorer.Core` 定义 `VirtualPath`、条目快照和 `VirtualFileManager`，并提供 `PhysicalFileManager`。该项目不依赖 WPF，浏览器直接调用管理器的异步接口。路径和文件操作契约见[虚拟文件层设计](VirtualFileLayer.md)。
- `FileExplorerViewModel` 管理目录、面包屑、选择和命令。它从管理器加载当前目录，在内存中搜索、筛选和排序，为平铺和详细视图提供同一 `Entries` 集合。
- `FileExplorerUserControl` 通过 `FileManager` 和 `BrowseRootPath` 接收宿主配置，并负责组织工具栏、导航、内容和状态区。`BreadcrumbBarControl` 处理面包屑和地址输入；`FileExplorerContentControl` 负责列表显示和选择同步，也供 `FolderPickerWindow` 复用。

## 状态与操作

- 更换管理器或浏览起点时，视图模型取消旧操作并重新加载。日常导航先读取目录、条目和面包屑，全部成功后才更新视图。面包屑项保存目标 `VirtualPath`，不持有目录对象。
- 视图负责输入名称、选择目标目录和确认递归删除。复制和移动的选择器沿用当前管理器和浏览起点。视图模型协调异步操作；重命名调用 `MoveAsync`。批量操作遇到失败时停止后续处理，若已有项目完成则尝试刷新当前目录。刷新后按操作返回的路径恢复仍在当前目录的选择。
- 条目模板直接接收 Core 快照。图标、类型、大小和修改时间等显示值由 `EntryDisplayConverter` 生成。默认样式位于 `Themes/LightTheme.xaml`，宿主扩展方式见[使用说明](Usage.md)。
