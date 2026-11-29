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
        var snap = await _hub.CollectAsync();
        var protection = await App.Services.GetRequiredService<IPersistenceStore>().GetProtectionListAsync();
        var recs = await _decisions.AnalyzeAsync(snap, protection);
        Items.Clear();
        foreach (var r in recs) Items.Add(r);
        Status = $"{Items.Count} recommendation(s). Review and approve individually.";
    }

    [RelayCommand]
    private void Approve(Recommendation? rec)
    {
        if (rec is null || rec.ProposedAction is null) return;
        // The safety engine re-validates; execution would route to the broker after
        // an explicit approval dialog (omitted here for brevity in the scaffold).
        var verdict = _safety.Evaluate(rec.ProposedAction);
        if (verdict.IsDenied)
        {
            rec.Status = OperationStatus.Deferred;
            Status = "Blocked by safety engine: " + string.Join("; ", verdict.Reasons);
            return;
        }
        rec.Status = verdict.Decision switch
        {
            SafetyDecision.Allowed => OperationStatus.Completed,
            _ => OperationStatus.Approved
        };
        Status = $"Approved: {rec.Title} ({verdict.Decision}).";
    }
}
