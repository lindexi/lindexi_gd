using FourierLab;

namespace FourierProjections.Wpf;

/// <summary>在共享工作台中显示 X、Y 的独立投影叠加。</summary>
public class MainWindow : LabWindow
{
    /// <summary>创建使用双坐标投影视图的窗口。</summary>
    public MainWindow() : this(new ProjectionView())
    {
    }

    private MainWindow(ProjectionView view)
        : base(ProjectionText.Get("Title"), ProjectionText.Get("Description"), view, view.Update)
    {
    }
}
