# VirtualFileExplorer 使用说明

## 接入 WPF 控件

在 WPF 宿主中引用 `Lib/VirtualFileExplorer/VirtualFileExplorer.csproj`。在窗口根元素声明 `xmlns:views="clr-namespace:VirtualFileExplorer.Views;assembly=VirtualFileExplorer"`，然后放入控件：

```xaml
<views:FileExplorerUserControl x:Name="Explorer" />
```

在窗口代码中导入 `VirtualFileExplorer.Core.PhysicalFileManagers`，然后在构造函数的 `InitializeComponent()` 之后设置管理器。以下示例要求 `C:\DemoFiles` 已存在：

```csharp
Explorer.FileManager = new PhysicalFileManager(@"C:\DemoFiles", "演示目录");
```

控件默认从管理器的逻辑根 `/` 开始浏览。如需从现有子目录开始，在设置 `FileManager` 前设置 `BrowseRootPath`，例如 `Explorer.BrowseRootPath = VirtualPath.Root.Append("Projects");`（`VirtualPath` 位于 `VirtualFileExplorer.Core`）。此时返回上级和复制、移动的目标选择都不会超出 `/Projects`。这是浏览范围，不会改变管理器配置的访问边界。

## 浏览和操作

- 双击文件夹进入，或点击面包屑跳转。也可在地址栏输入逻辑地址后按 Enter：`/Projects` 从管理器根定位，`./Reports` 从当前目录定位。不要输入磁盘路径。
- 可刷新目录、切换平铺和详细视图，并在当前目录中搜索、筛选和排序。
- 可新建文件夹、重命名单项，以及复制、移动或删除所选条目。复制和移动通过对话框选择目标目录；确认删除文件夹后，其内容也会被删除。

## 定制界面

- 用 `TileFileTemplate`、`TileFolderTemplate` 分别替换平铺模板；`TileEntryTemplate` 用作通用后备模板。
- 用 `ToolBarContent`、`NavigationContent`、`EmptyContent` 分别替换默认工具栏、导航区和空状态。
- 模板绑定到条目快照，可直接绑定 `Name`。需要图标或格式化文本时，在资源中声明 `EntryDisplayConverter`，再绑定整个条目：

```xaml
<Window.Resources>
    <views:EntryDisplayConverter x:Key="EntryDisplay" />
    <DataTemplate x:Key="FileTile">
        <StackPanel>
            <TextBlock FontFamily="Segoe Fluent Icons"
                       Text="{Binding Converter={StaticResource EntryDisplay}, ConverterParameter=Icon}" />
            <TextBlock Text="{Binding Name}" TextTrimming="CharacterEllipsis" />
        </StackPanel>
    </DataTemplate>
</Window.Resources>
```

给控件设置 `TileFileTemplate="{StaticResource FileTile}"` 即可使用上面的模板。转换器还支持 `Name`（含目录显示别名）、`Type`、`Size` 和 `ModifiedTime`。如果宿主自己的模板或窗口需要引用默认主题资源，请先在宿主资源中合并 `pack://application:,,,/VirtualFileExplorer;component/Themes/LightTheme.xaml`；使用默认控件不需要这一步。

完整接入示例见[示例窗口](../../../App/YerrolemwaLearcaynarho/MainWindow.xaml)及其[初始化代码](../../../App/YerrolemwaLearcaynarho/MainWindow.xaml.cs)。自定义管理器的契约见[虚拟文件层设计](VirtualFileLayer.md)。
