using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using Microsoft.VisualStudio.TestTools.UnitTesting;

namespace DotNetCampus.MediaPlayer.Wpf.Tests;

[TestClass, DoNotParallelize]
public class DemoWindowTests
{
    /// <summary>验证各 Demo 首次加载空窗口，并保存截图供人工检查。</summary>
    [TestMethod]
    [DataRow("FFmpegDemo")]
    [DataRow("MediaFoundationDemo")]
    [DataRow("WpfDemo")]
    public async Task DemoShowsEmptyWindowAsync(string demo)
    {
        var artifacts = Path.GetFullPath("../../..", AppContext.BaseDirectory);
        var exe = Path.Combine(artifacts, "bin", demo, "release", demo + ".exe");
        if (!Environment.UserInteractive || !File.Exists(Path.Combine(artifacts, "..", "DotNetCampus.MediaPlayer.slnx")) || !File.Exists(exe))
            Assert.Inconclusive($"需要交互式桌面和 Release 程序：{exe}");

        using var process = Process.Start(new ProcessStartInfo(exe)
        {
            WorkingDirectory = Path.GetDirectoryName(exe)!,
            UseShellExecute = false,
            RedirectStandardError = true
        }) ?? throw new InvalidOperationException(exe);
        try
        {
            var errors = process.StandardError.ReadToEndAsync();
            var timer = Stopwatch.StartNew();
            while (!process.HasExited && process.MainWindowHandle == 0 && timer.Elapsed < TimeSpan.FromSeconds(15))
            {
                await Task.Delay(100);
                process.Refresh();
            }

            // WPF 的窗口句柄早于首帧创建。
            await Task.Delay(1000);
            process.Refresh();
            if (process.HasExited)
                Assert.Fail($"{demo} 提前退出 ({process.ExitCode})：{await errors}");

            var window = process.MainWindowHandle;
            Assert.AreNotEqual(nint.Zero, window, $"{demo} 未显示主窗口");
            var directory = Directory.CreateDirectory(Path.Combine(artifacts, "screenshots"));
            SaveWindow(window, Path.Combine(directory.FullName, demo + ".png"));
        }
        finally
        {
            if (!process.HasExited)
            {
                process.CloseMainWindow();
                if (!process.WaitForExit(5000))
                    process.Kill();
                await process.WaitForExitAsync();
            }
        }
    }

    private static void SaveWindow(nint window, string path)
    {
        if (!GetWindowRect(window, out var rect))
            throw new Win32Exception();

        var screen = GetDC(0);
        var dc = CreateCompatibleDC(screen);
        var bitmap = CreateCompatibleBitmap(screen, rect.Right - rect.Left, rect.Bottom - rect.Top);
        var previous = SelectObject(dc, bitmap);
        try
        {
            const uint renderFullContent = 2;
            Assert.IsTrue(PrintWindow(window, dc, renderFullContent), "PrintWindow 失败");
            var image = Imaging.CreateBitmapSourceFromHBitmap(bitmap, 0, Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(image));
            using var output = File.Create(path);
            encoder.Save(output);
        }
        finally
        {
            SelectObject(dc, previous);
            DeleteObject(bitmap);
            DeleteDC(dc);
            ReleaseDC(0, screen);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect
    {
        public int Left, Top, Right, Bottom;
    }

    [DllImport("user32.dll", SetLastError = true)] private static extern bool GetWindowRect(nint window, out Rect rect);
    [DllImport("user32.dll")] private static extern bool PrintWindow(nint window, nint dc, uint flags);
    [DllImport("user32.dll")] private static extern nint GetDC(nint window);
    [DllImport("user32.dll")] private static extern int ReleaseDC(nint window, nint dc);
    [DllImport("gdi32.dll")] private static extern nint CreateCompatibleDC(nint dc);
    [DllImport("gdi32.dll")] private static extern nint CreateCompatibleBitmap(nint dc, int width, int height);
    [DllImport("gdi32.dll")] private static extern nint SelectObject(nint dc, nint obj);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(nint obj);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(nint dc);
}
