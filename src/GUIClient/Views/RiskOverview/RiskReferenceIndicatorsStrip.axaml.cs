using Avalonia.Controls;

namespace GUIClient.Views.RiskOverview;

/// <summary>The reference indicators beside the index (S40 §5.2.4, S61 §5.3; T448). No code-behind logic: the view-model owns every rule.</summary>
public partial class RiskReferenceIndicatorsStrip : UserControl
{
    public RiskReferenceIndicatorsStrip()
    {
        InitializeComponent();
    }
}
