using SystemGuardian.App.Views;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace SystemGuardian.App;

public sealed partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        Title = "System Guardian";
        Nav.SelectedItem = Nav.MenuItems[0];
        ContentFrame.Navigate(typeof(DashboardPage));
    }

    private void Nav_SelectionChanged(NavigationView sender, NavigationViewSelectionChangedEventArgs args)
    {
        if (args.SelectedItem is not NavigationViewItem item) return;
        var tag = item.Tag?.ToString();
        var page = tag switch
        {
            "LiveMonitor" => typeof(LiveMonitorPage),
            "Recommendations" => typeof(RecommendationsPage),
            "Recovery" => typeof(RecoveryCenterPage),
            "Settings" => typeof(SettingsPage),
            _ => typeof(DashboardPage)
        };
        ContentFrame.Navigate(page);
    }

    private void ThemeButton_Click(object sender, RoutedEventArgs e) => Theme.Toggle(this);

    private void EmergencyStop_Click(object sender, RoutedEventArgs e)
    {
        ((Button)sender).Content = "Audit-only — no mutations enabled";
    }
}
