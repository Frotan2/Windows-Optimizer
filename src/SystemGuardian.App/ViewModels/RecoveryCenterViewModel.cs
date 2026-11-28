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
        var records = await _recovery.GetRollbacksAsync();
        Items.Clear();
        foreach (var r in records) Items.Add(r);
        Status = Items.Count == 0 ? "No recovery records yet." : $"{Items.Count} recoverable action(s).";
    }

    [RelayCommand]
    private async Task UndoAsync(RollbackRecord? record)
    {
        if (record is null) return;
        var result = await _recovery.UndoAsync(record);
        Status = result.Success ? $"Reverted {record.OperationKey}." : $"Undo failed: {result.Message}";
        await LoadAsync();
    }
}
