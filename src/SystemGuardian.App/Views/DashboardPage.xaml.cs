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

    private bool _auditCommandRunning;

    private async void RunAuditCommand(object sender, Microsoft.UI.Xaml.RoutedEventArgs e)
    {
        if (_auditCommandRunning || sender is not Button { Tag: string command }) return;
        if (command is not ("enable-audit" or "disable-audit" or "audit-status")) return;
        _auditCommandRunning = true;
        try
        {
            var executable = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "cli", "guardian.exe"));
            if (!File.Exists(executable)) throw new InvalidOperationException("Install the preview package to use scheduled audits.");
            var info = new System.Diagnostics.ProcessStartInfo(executable)
            {
                UseShellExecute = false, CreateNoWindow = true,
                RedirectStandardOutput = true, RedirectStandardError = true
            };
            info.ArgumentList.Add(command);
            using var child = System.Diagnostics.Process.Start(info) ?? throw new InvalidOperationException("Could not start audit control.");
            var stdout = child.StandardOutput.ReadToEndAsync();
            var stderr = child.StandardError.ReadToEndAsync();
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(30));
            try { await child.WaitForExitAsync(timeout.Token); }
            catch (OperationCanceledException) { throw new InvalidOperationException("Audit control timed out. Check status before retrying."); }
            var output = (await stdout).Trim();
            var error = (await stderr).Trim();
            AuditStatus.Text = child.ExitCode == 0 ? output : "Audit control failed: " + error;
        }
        catch (Exception ex) { AuditStatus.Text = ex.Message; }
        finally { _auditCommandRunning = false; }
    }

    private async void OpenWindowsSettings(object sender, Microsoft.UI.Xaml.RoutedEventArgs e)
    {
        if (sender is not Button { Tag: string uri }) return;
        try
        {
            if (!await Windows.System.Launcher.LaunchUriAsync(new Uri(uri)))
                ViewModel.StatusMessage = "Windows could not open this settings page.";
        }
        catch (Exception ex) { ViewModel.StatusMessage = "Could not open settings: " + ex.Message; }
    }

    private void BindCards()
    {
        Cards = new()
        {
            new("CPU usage", ViewModel.CpuPercent),
            new("RAM usage", ViewModel.RamPercent),
            new("Disk free", ViewModel.DiskFreePercent),
            new("Battery", ViewModel.Battery),
            new("Preferred profile", ViewModel.ActiveProfile),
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
