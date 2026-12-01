using FourierLab;

namespace FourierEpicycles.Wpf;

/// <summary>在共享工作台中显示傅里叶旋转圆链。</summary>
public class MainWindow : LabWindow
{
    /// <summary>使用独立的旋转圆链画布创建窗口。</summary>
    public MainWindow() : this(new EpicycleView())
    {
    }

    private MainWindow(EpicycleView view)
        : base(EpicycleText.Get("Title"), EpicycleText.Get("Description"), view, view.Update)
    {
    }
}
