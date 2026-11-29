using SystemGuardian.App.ViewModels;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.UI.Xaml.Controls;

namespace SystemGuardian.App.Views;

public sealed partial class DashboardPage : Page
{
    public DashboardViewModel ViewModel { get; }

    public DashboardPage()
    {
        InitializeComponent();
        ViewModel = App.Services.GetRequiredService<DashboardViewModel>();
        DataContext = ViewModel;
        Loaded += (_, _) => BindCards();
        ViewModel.PropertyChanged += (_, _) => BindCards();
    }

    public System.Collections.Generic.List<StatCard> Cards { get; private set; } = new();

    private void BindCards()
    {
        Cards = new()
        {
            new("CPU usage", $"{ViewModel.CpuPercent}%"),
            new("RAM usage", $"{ViewModel.RamPercent}%"),
            new("Disk free", $"{ViewModel.DiskFreePercent}%"),
            new("Battery", ViewModel.Battery),
            new("Active profile", ViewModel.ActiveProfile),
            new("Last scan", ViewModel.LastScan == DateTimeOffset.MinValue ? "—" : ViewModel.LastScan.ToString("t"))
        };
        Bindings.Update();
    }
}

public sealed class StatCard
{
    public StatCard(string label, string value) { Label = label; Value = value; }
    public string Label { get; }
    public string Value { get; }
}
