using SystemGuardian.Core.Abstractions;
using SystemGuardian.Core.Configuration;
using SystemGuardian.Core.Models;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace SystemGuardian.App.ViewModels;

public partial class SettingsViewModel : ObservableObject
{
    private readonly IPersistenceStore _store;
    private readonly IProfileManager _profiles;

    [ObservableProperty] private GuardianSettings _settings = new();
    [ObservableProperty] private System.Collections.ObjectModel.ObservableCollection<string> _protectedApps = new();
    [ObservableProperty] private string _newApp = string.Empty;
    [ObservableProperty] private string _status = "Settings loaded.";

    // Editable scalars (records are immutable; we rebuild the record on save).
    // TempRetentionDays is double to bind TwoWay to NumberBox.Value (double);
    // it is cast to int when persisted to GuardianSettings.
    [ObservableProperty] private bool _backgroundAgentEnabled;
    [ObservableProperty] private bool _telemetryEnabled;
    [ObservableProperty] private double _tempRetentionDays = 14;
    [ObservableProperty] private PerformanceProfile _activeProfile = PerformanceProfile.SmartAdaptive;

    public IReadOnlyList<PerformanceProfile> Profiles => ProfileDefinition.All.Select(p => p.Profile).ToList();

    public SettingsViewModel(IPersistenceStore store, IProfileManager profiles)
    {
        _store = store; _profiles = profiles;
        _ = LoadAsync();
    }

    [RelayCommand]
    private async Task LoadAsync()
    {
        Settings = await _store.GetSettingsAsync();
        BackgroundAgentEnabled = Settings.BackgroundAgentEnabled;
        TelemetryEnabled = Settings.TelemetryEnabled;
        TempRetentionDays = Settings.TempRetentionDays;
        ActiveProfile = Settings.ActiveProfile;
        ProtectedApps.Clear();
        foreach (var a in Settings.Protection.AppNames) ProtectedApps.Add(a);
    }

    [RelayCommand]
    private async Task SaveAsync()
    {
        var protection = Settings.Protection with
        {
            AppNames = new HashSet<string>(ProtectedApps, StringComparer.OrdinalIgnoreCase)
        };
        Settings = Settings with
        {
            BackgroundAgentEnabled = BackgroundAgentEnabled,
            TelemetryEnabled = TelemetryEnabled,
            TempRetentionDays = (int)TempRetentionDays,
            ActiveProfile = ActiveProfile,
            Protection = protection
        };
        await _store.SaveSettingsAsync(Settings);
        await _profiles.SetProfileAsync(Settings.ActiveProfile);
        Status = "Settings saved.";
    }

    [RelayCommand]
    private void AddApp()
    {
        if (!string.IsNullOrWhiteSpace(NewApp) && !ProtectedApps.Contains(NewApp, StringComparer.OrdinalIgnoreCase))
            ProtectedApps.Add(NewApp.Trim());
        NewApp = string.Empty;
    }

    [RelayCommand]
    private void RemoveApp(string? app)
    {
        if (app is not null) ProtectedApps.Remove(app);
    }
}
