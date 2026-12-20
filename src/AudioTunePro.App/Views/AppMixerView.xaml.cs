using UserControl = System.Windows.Controls.UserControl;

namespace AudioTunePro.App.Views;

/// <summary>The Apps volume popover; its DataContext is an <see cref="ViewModels.AppMixerViewModel"/>.</summary>
public partial class AppMixerView : UserControl
{
    public AppMixerView() => InitializeComponent();
}
