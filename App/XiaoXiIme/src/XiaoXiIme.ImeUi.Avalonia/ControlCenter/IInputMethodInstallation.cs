namespace XiaoXiIme.ImeUi.Avalonia;

public enum InstallationStatus
{
    Installed,
    Missing,
    Broken,
    Unknown
}

/// <summary>系统输入法注册检测及发行包安装。</summary>
public interface IInputMethodInstallation
{
    /// <summary>读取系统安装状态。读取异常由中控展示为无法确定状态。</summary>
    Task<InstallationStatus> DetectAsync();

    /// <summary>运行发行包安装程序并返回安装结果。</summary>
    Task<bool> InstallAsync();
}
