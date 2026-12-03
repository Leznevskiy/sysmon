using System.Windows;

namespace SysMon;

/// <summary>
/// Окно-обёртка над вкладкой вентиляторов: нужна для режима --curve и старых
/// вызовов. Вся логика живёт в FanView.
/// </summary>
public partial class FanWindow : Window
{
    public FanWindow(AppConfig cfg, IFanHost host, string focusId = null)
    {
        InitializeComponent();

        View.Init(cfg, host, focusId);
        View.DoneRequested += (_, __) => DialogResult = true;
        Closed += (_, __) => View.Shutdown();
    }
}
