using System.Windows;
using Aegis.Core;

namespace Aegis.UI;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();

        var profile = ProtectionProfile.Default;
        ScopeValue.Text = profile.Scope.ToString();
        IntensityValue.Text = profile.Intensity.ToString();
        BrowserModeValue.Text = profile.BrowserMode.ToString();
    }
}
