using System.Windows.Automation.Peers;
using System.Windows.Controls;

namespace FFmpeg.PlayerDemo;

internal sealed class PlayerTextBlock : TextBlock
{
    protected override AutomationPeer OnCreateAutomationPeer() => new PlayerTextBlockAutomationPeer(this);

    // WPF omits ordinary TextBlocks inside a control template from the UI Automation control view.
    private sealed class PlayerTextBlockAutomationPeer(PlayerTextBlock owner) : TextBlockAutomationPeer(owner)
    {
        protected override bool IsControlElementCore() => true;
    }
}
