using SystemGuardian.App.ViewModels;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Dispatching;
using Microsoft.UI.Xaml.Controls;

namespace SystemGuardian.App.Views;

public sealed partial class LiveMonitorPage : Page
{
    public LiveMonitorViewModel ViewModel { get; }

    public LiveMonitorPage()
    {
        InitializeComponent();
        ViewModel = App.Services.GetRequiredService<LiveMonitorViewModel>();
        DataContext = ViewModel;
        Unloaded += (_, _) => ViewModel.Stop();
    }

    protected override void OnNavigatedTo(Microsoft.UI.Xaml.Navigation.NavigationEventArgs e)
    {
        base.OnNavigatedTo(e);
        ViewModel.Start(DispatcherQueue);
    }
}
