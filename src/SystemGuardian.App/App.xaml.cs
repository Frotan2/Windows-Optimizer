using SystemGuardian.App.ViewModels;
using SystemGuardian.Core;
using SystemGuardian.Core.Abstractions;
using SystemGuardian.Core.Platform.Windows;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.UI.Xaml;

namespace SystemGuardian.App;

public partial class App : Application
{
    public static IServiceProvider Services { get; private set; } = null!;

    private MainWindow? _window;

    public App()
    {
        InitializeComponent();
        ConfigureServices();
    }

    private void ConfigureServices()
    {
        var dataDir = System.IO.Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "SystemGuardian");

        var services = new ServiceCollection();
        services.AddLogging(b => b.AddConsole());
        services.AddSystemGuardianCore(dataDir);
        services.AddWindowsPlatform();
        services.AddTransient<DashboardViewModel>();
        services.AddTransient<LiveMonitorViewModel>();
        services.AddTransient<RecommendationsViewModel>();
        services.AddTransient<RecoveryCenterViewModel>();
        services.AddTransient<SettingsViewModel>();
        Services = services.BuildServiceProvider();
    }

    protected override void OnLaunched(LaunchActivatedEventArgs args)
    {
        Services.GetRequiredService<IPersistenceStore>().InitializeAsync().GetAwaiter().GetResult();
        _window = new MainWindow();
        _window.Activate();
    }
}
