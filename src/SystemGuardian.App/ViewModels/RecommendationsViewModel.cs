using SystemGuardian.Core.Abstractions;
using SystemGuardian.Core.Models;
using SystemGuardian.Core.Monitoring;
using SystemGuardian.Core.Safety;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Microsoft.Extensions.DependencyInjection;

namespace SystemGuardian.App.ViewModels;

public partial class RecommendationsViewModel : ObservableObject
{
    private readonly MonitoringHub _hub;
    private readonly IDecisionEngine _decisions;
    private readonly SafetyEngine _safety;
    private readonly IProfileManager _profiles;

    [ObservableProperty] private System.Collections.ObjectModel.ObservableCollection<Recommendation> _items = new();
    [ObservableProperty] private string _status = "Press Analyze to scan for recommendations.";

    public RecommendationsViewModel(MonitoringHub hub, IDecisionEngine decisions, SafetyEngine safety, IProfileManager profiles)
    {
        _hub = hub; _decisions = decisions; _safety = safety; _profiles = profiles;
    }

    [RelayCommand]
    private async Task AnalyzeAsync()
    {
        Status = "Analyzing…";
        var snap = await Task.Run(() => _hub.CollectAsync());
        var protection = await App.Services.GetRequiredService<IPersistenceStore>().GetProtectionListAsync();
        var recs = await _decisions.AnalyzeAsync(snap, protection);
        Items.Clear();
        foreach (var r in recs) Items.Add(r);
        Status = $"{Items.Count} recommendation(s). Review the evidence. Recommendations do not apply system changes.";
    }

    [RelayCommand]
    private void Approve(Recommendation? rec)
    {
        if (rec is null) return;
        if (rec.ProposedAction is null) { Status = rec.SafeAlternative ?? "Advisory recommendation; no operation is proposed."; return; }
        var verdict = _safety.Evaluate(rec.ProposedAction);
        rec.Status = OperationStatus.Deferred;
        Status = verdict.IsDenied
            ? "Blocked: " + string.Join("; ", verdict.Reasons)
            : "Recommendation only. No changes were applied. Use supported Windows settings.";
    }
}
