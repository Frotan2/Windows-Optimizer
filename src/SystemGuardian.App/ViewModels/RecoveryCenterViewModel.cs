using SystemGuardian.Core.Abstractions;
using SystemGuardian.Core.Models;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace SystemGuardian.App.ViewModels;

public partial class RecoveryCenterViewModel : ObservableObject
{
    private readonly IRecoveryEngine _recovery;

    [ObservableProperty] private System.Collections.ObjectModel.ObservableCollection<RollbackRecord> _items = new();
    [ObservableProperty] private string _status = "Recovery history will appear here.";

    public RecoveryCenterViewModel(IRecoveryEngine recovery) => _recovery = recovery;

    [RelayCommand]
    private async Task LoadAsync()
    {
        // Reconcile interrupted transactions from a previous session first, so the
        // list shows the honest post-recovery state (never a false success).
        string? recoveryNote = null;
        try
        {
            var reconciled = await _recovery.RecoverInterruptedAsync();
            if (reconciled.Count > 0)
                recoveryNote = $"Reconciled {reconciled.Count} interrupted transaction(s) from a previous session.";
        }
        catch (System.Exception ex) { recoveryNote = "Recovery check unavailable: " + ex.Message; }

        var records = await _recovery.GetRollbacksAsync();
        Items.Clear();
        foreach (var r in records) Items.Add(r);
        var baseStatus = Items.Count == 0 ? "No recovery records yet." : $"{Items.Count} recoverable action(s).";
        Status = recoveryNote is null ? baseStatus : recoveryNote + " " + baseStatus;
    }

    [RelayCommand]
    private async Task UndoAsync(RollbackRecord? record)
    {
        if (record is null) return;
        var result = await _recovery.UndoAsync(record);
        Status = result.Message ?? (result.Success ? "Undo complete." : "Undo failed.");
        await LoadAsync();
    }
}
