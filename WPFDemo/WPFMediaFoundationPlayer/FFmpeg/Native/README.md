# FFmpeg 原生依赖（Windows x86）

FFmpeg 播放器运行于 64 位 Windows 上的 x86 进程，使用 FFmpeg.AutoGen 7.1.1。需要 FFmpeg 7.1 的 32 位共享库，用于本地 H.264/AAC MP4 播放：D3D11VA 输出 GPU 纹理，swresample 输出 PCM。无需部署 `ffmpeg.exe`，不依赖 Media Foundation 或 K-Lite。

## 获取预编译包（第三方，未验收）

默认构建会从 Defisym 的 [`autobuild-2026-12-01-01-06` 发布](https://github.com/defisym/FFmpeg-Builds-Win32/releases/tag/autobuild-2026-12-01-01-06)下载并解压 [FFmpeg 7.1 Win32 LGPL shared ZIP](https://github.com/defisym/FFmpeg-Builds-Win32/releases/download/autobuild-2026-12-01-01-06/ffmpeg-n7.1.5-37-g2f5e4b9521-win32-lgpl-shared-7.1.zip)。手动准备时也请选择 `win32-lgpl-shared-7.1`，不要用 `win64`、静态版或其他 FFmpeg 发布分支。

解压后先保留包内 `bin/` 的 DLL 在一起，按下文检查所需 DLL 及其传递依赖。发布元数据只能确认包的标称版本、架构和变体，不能证明它提供本播放器所需的 `AV_PIX_FMT_D3D11` 路径，也不能证明只需要四个 DLL。

## 从官方源码交叉编译（最小 LGPL 方案）

以 Debian 12 x86-64 为例，准备 `build-essential`、`gcc-mingw-w64-i686-win32`、`binutils-mingw-w64-i686`、`mingw-w64-i686-dev`、`nasm`、`pkg-config`、`xz-utils` 和 `gnupg`。记录实际安装的版本以便复现；确认 `i686-w64-mingw32-gcc -dumpmachine` 报告 `i686-w64-mingw32`，不要用 x86-64 交叉编译器。

下载固定版本 [FFmpeg 7.1.5 源码](https://ffmpeg.org/releases/ffmpeg-7.1.5.tar.xz)及其 [PGP 签名](https://ffmpeg.org/releases/ffmpeg-7.1.5.tar.xz.asc)。按 [FFmpeg 官方签名验证说明](https://ffmpeg.org/download.html)核对签名密钥指纹，用 `gpg --verify ffmpeg-7.1.5.tar.xz.asc ffmpeg-7.1.5.tar.xz` 验证后再解压。从干净的源码根目录运行以下配置（使用无空格路径）：

```sh
./configure --arch=x86 --target-os=mingw32 --cross-prefix=i686-w64-mingw32- \
  --enable-cross-compile --enable-shared --disable-static --disable-programs \
  --disable-doc --disable-debug --disable-network --disable-autodetect \
  --pkg-config=pkg-config --fatal-warnings \
  --disable-pthreads --enable-w32threads \
  --disable-avdevice --disable-avfilter --disable-swscale --disable-postproc \
  --disable-everything --enable-protocol=file --enable-demuxer=mov \
  --enable-decoder=h264,aac --enable-parser=h264 --enable-swresample \
  --enable-d3d11va --enable-hwaccel=h264_d3d11va2 \
  --extra-ldflags=-static-libgcc --prefix="$PWD/install-win-x86"
```

对照 [n7.1.5 的 configure](https://github.com/FFmpeg/FFmpeg/blob/n7.1.5/configure)：`--disable-everything` 裁剪组件而非库；`mov` 是 MP4 输入的解封装器，`file` 用于本地路径，不需要 MP4 muxer。`d3d11va` 探测 `dxva.h` 以及 `d3d11.h` 中的 `ID3D11VideoDecoder`、`ID3D11VideoContext`；探测失败时检查 `ffbuild/config.log` 和目标 MinGW-w64 头文件，不要关闭 D3D11VA 来绕过。线程应使用原生 Win32 后端，`-static-libgcc` 只针对 GCC 运行库，不代表 DLL 没有其他依赖。

[H.264 解码器](https://github.com/FFmpeg/FFmpeg/blob/n7.1.5/libavcodec/h264dec.c)和[硬件配置](https://github.com/FFmpeg/FFmpeg/blob/n7.1.5/libavcodec/hwconfig.h?plain=1)表明，`h264_d3d11va2` 对应 `AV_PIX_FMT_D3D11`，支持传入 `AV_HWDEVICE_TYPE_D3D11VA` 的设备上下文。旧 `h264_d3d11va` 对应 `AV_PIX_FMT_D3D11VA_VLD`，不能替代它；`h264_d3d11va2` 也不等于 D3D9 的 `h264_dxva2`。

确认配置摘要列出了 `h264`、`aac`、`mov`、`file`、`h264_d3d11va2`、`w32threads` 和 `swresample`，且 `config.h` 中 `ARCH_X86_32`、`CONFIG_SHARED`、`CONFIG_D3D11VA`、`CONFIG_SWRESAMPLE` 为 `1`；`config_components.h` 中 `CONFIG_H264_D3D11VA2_HWACCEL` 为 `1`。然后依次执行 `make -j4`、`make install`。MinGW 配置将带 ABI 主版本的 DLL 安装到 `install-win-x86/bin/`。

## 部署与验收

1. 将同一套 `avcodec-61.dll`、`avformat-61.dll`、`avutil-59.dll`、`swresample-5.dll` 放入 `Native/win-x86/`。用 `i686-w64-mingw32-objdump -f -p install-win-x86/bin/*.dll`（第三方包改为其 `bin/`）检查每个 DLL 为 PE32 / i386（机器类型 `0x014c`），并递归检查 `DLL Name` 导入项。若需要额外非系统 DLL，使用同一构建或同一工具链提供的 x86 版本；不要混用 FFmpeg 构建，也不要复制 Windows 系统 DLL。
2. 若第三方包带有 `ffmpeg.exe`，可从同一 `bin/` 用 `-version`、`-decoders`、`-demuxers`、`-protocols` 和 `-h decoder=h264` 初步检查版本、`h264`、`aac`、`mov`、`file` 和 `d3d11va`。仅有 `-hwaccels` 的 `d3d11va` 列表不足以确认 H.264 路径。DLL 级检查应通过 `avcodec_get_hw_config` 确认 H.264 解码器含 `AV_PIX_FMT_D3D11`、`AV_HWDEVICE_TYPE_D3D11VA` 和 `AV_CODEC_HW_CONFIG_METHOD_HW_DEVICE_CTX`，并确认 `swr_alloc_set_opts2` 与 `swr_convert` 可解析。
3. 在有 H.264 硬件解码支持的 Windows x64 机器上重新构建 x86 `FFmpeg.PlayerDemo`。项目会把 `win-x86/*.dll` 复制到应用的 `ffmpeg/` 子目录。在没有其他 FFmpeg 安装干扰的环境下播放已知可用的本地 H.264 8-bit 4:2:0 + AAC-LC MP4，确认解码返回 `AV_PIX_FMT_D3D11` 纹理且有正常音频；可再验证 seek 后画面和音频都恢复。能加载 DLL 不等于 GPU 解码已通过。

原生 DLL 不提交到仓库。对外分发时保留对应源码版本、构建参数和许可证，并按 [FFmpeg LGPL 合规说明](https://ffmpeg.org/legal.html)提供相应材料；第三方包还要检查额外依赖的许可。

本次仅核对了发布元数据和上游源码。当前环境不能保存并解压二进制 ZIP，直接读取 ZIP 也未返回文件；未执行 `configure`、编译或 Windows 播放测试，未向 `win-x86/` 写入 DLL。
