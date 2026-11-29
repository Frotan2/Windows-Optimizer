using SystemGuardian.App.ViewModels;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml.Controls;

namespace SystemGuardian.App.Views;

public sealed partial class RecommendationsPage : Page
{
    public RecommendationsViewModel ViewModel { get; }

    public RecommendationsPage()
    {
        InitializeComponent();
        ViewModel = App.Services.GetRequiredService<RecommendationsViewModel>();
        DataContext = ViewModel;
    }
}
