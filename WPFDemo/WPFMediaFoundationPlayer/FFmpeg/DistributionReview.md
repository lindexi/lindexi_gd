# FFmpeg 单文件播放器分发检查

检查对象是 [发布验收记录](ReleaseQA.md) 中的单文件 EXE。播放验收和第三方组件分发检查是两件事；目前不应把该文件作为已完成许可检查的发布件。本文记录技术证据，不作法律结论。

## 已核实

- 原生包是 Defisym [2026-12-01 发布的 FFmpeg 7.1 Win32 LGPL shared ZIP](https://github.com/defisym/FFmpeg-Builds-Win32/releases/tag/autobuild-2026-12-01-01-06)。本地包附 `LICENSE.txt`（LGPLv3），原生 DLL 声明 LGPLv3 或更新版本。发布配置嵌入 `bin/` 下的 DLL，不嵌入 ZIP 根目录的许可证。单文件发布也未提供第三方许可页面。
- [FFmpeg 源码提交](https://github.com/FFmpeg/FFmpeg/tree/2f5e4b9521db2ae309e5c2dd6e409fab27e1ad99)和 [Defisym 构建配方提交](https://github.com/defisym/FFmpeg-Builds-Win32/tree/59c78e348a478b16d2355d37dd63fd4f7c84fd88)均可访问。但是发布页的自动生成源码压缩包只对应 Defisym 构建仓库，不是所分发 DLL 的完整对应源码。共享版 FFmpeg DLL 中仍有静态链接的外部库；尚未核齐全部实际链接组件、对应依赖源码及补丁。
- `FFmpeg.AutoGen` 7.1.1 也是独立的 LGPL 组件，有[对应源码提交](https://github.com/Ruslan-B/FFmpeg.AutoGen/tree/d90d69ba6287e040ea09e68e0fc66c641ec77a34)，其托管程序集目前嵌在 EXE 中。自包含产物还有 .NET/WPF 10.0.15 和 NAudio 2.2.1，应按实际分发组件收录许可和第三方声明。
- 现行加载器优先使用单文件宿主解包后的 FFmpeg DLL。EXE 同目录的 `ffmpeg/` 不能覆盖已解包库；修改解包缓存不是受支持、已验证的替换方式。仅解决原生 DLL 覆盖也不会解决 `FFmpeg.AutoGen` 的替换或重新组合。

## 公开分发前的待办

1. 将第三方声明和许可证正文内置为可导出的文本，并提供显著入口。FFmpeg 原生包至少需要核对并提供 LGPLv3 与 GPLv3 正文；按实际组件补齐 AutoGen、.NET/WPF、NAudio 和原生依赖的声明。
2. 从发布页提供稳定的对应源码获取入口，覆盖实际二进制的源码、依赖、补丁和构建说明。如果无法核齐第三方构建材料，改用来源明确、依赖更少的自建 FFmpeg 包并重新验收。
3. 对原生 FFmpeg 和托管 AutoGen 分别落实并实测可替换方案，或提供适用的重新组合材料。不能用播放器能启动或运行时会解包替代此项验收。

参考：[FFmpeg 分发检查清单](https://ffmpeg.org/legal.html)、[GNU LGPLv3](https://www.gnu.org/licenses/lgpl-3.0.html)、[GNU GPLv3](https://www.gnu.org/licenses/gpl-3.0.html)。
