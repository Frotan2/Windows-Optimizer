using SystemGuardian.App.ViewModels;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml.Controls;

namespace SystemGuardian.App.Views;

public sealed partial class RecoveryCenterPage : Page
{
    public RecoveryCenterViewModel ViewModel { get; }

    public RecoveryCenterPage()
    {
        InitializeComponent();
        ViewModel = App.Services.GetRequiredService<RecoveryCenterViewModel>();
        DataContext = ViewModel;
        _ = ViewModel.LoadCommand.ExecuteAsync(null);
    }
}
