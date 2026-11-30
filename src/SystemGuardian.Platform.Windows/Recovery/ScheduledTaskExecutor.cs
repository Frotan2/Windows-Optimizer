using SystemGuardian.Core.Models;
using SystemGuardian.Core.Recovery;
using Microsoft.Win32.TaskScheduler;
using Task = System.Threading.Tasks.Task;

namespace SystemGuardian.Core.Platform.Windows;

/// <summary>
/// Verified inverse for "DisableScheduledTask": disables exactly one task by
/// path with read-back verification, refuses built-in "\Microsoft\" task paths,
/// and on invert restores the captured enabled/disabled state. State is the task
/// path → "enabled" | "disabled" | "absent".
/// </summary>
public sealed class ScheduledTaskExecutor : IOperationExecutor
{
    public string OperationKey => "DisableScheduledTask";

    public Task<IReadOnlyDictionary<string, string?>> CaptureStateAsync(OperationPlan plan, CancellationToken cancellationToken = default)
    {
        var name = NameOf(plan);
        using var service = new TaskService();
        var task = service.GetTask(name);
        var state = task is null ? "absent" : task.Enabled ? "enabled" : "disabled";
        return Task.FromResult<IReadOnlyDictionary<string, string?>>(new Dictionary<string, string?> { [name] = state });
    }

    public Task ApplyAsync(OperationPlan plan, CancellationToken cancellationToken = default)
    {
        var name = NameOf(plan);
        if (name.StartsWith(@"\Microsoft\", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"Built-in Windows task '{name}' cannot be modified; nothing was changed.");
        using var service = new TaskService();
        var task = service.GetTask(name)
            ?? throw new InvalidOperationException($"Scheduled task '{name}' was not found; nothing was changed.");
        task.Enabled = false;
        var readback = service.GetTask(name)
            ?? throw new InvalidOperationException($"Scheduled task '{name}' disappeared after the change; it could not be verified.");
        if (readback.Enabled)
            throw new InvalidOperationException($"Disabling scheduled task '{name}' did not verify on read-back.");
        return Task.CompletedTask;
    }

    public Task InvertAsync(OperationPlan plan, IReadOnlyDictionary<string, string?> beforeState, CancellationToken cancellationToken = default)
    {
        var name = NameOf(plan);
        if (!beforeState.TryGetValue(name, out var desired) || desired is null)
            throw new InvalidOperationException($"No captured state for task '{name}'; nothing was changed back.");
        if (desired == "absent")
        {
            // The task did not exist before the change — we never created it, so there is nothing to remove.
            return Task.CompletedTask;
        }
        var targetEnabled = desired == "enabled";
        using var service = new TaskService();
        var task = service.GetTask(name)
            ?? throw new InvalidOperationException($"Scheduled task '{name}' no longer exists; its original state could not be restored.");
        task.Enabled = targetEnabled;
        var readback = service.GetTask(name)
            ?? throw new InvalidOperationException($"Scheduled task '{name}' disappeared during restore; it could not be verified.");
        if (readback.Enabled != targetEnabled)
            throw new InvalidOperationException($"Restoring scheduled task '{name}' to {desired} did not verify on read-back.");
        return Task.CompletedTask;
    }

    public Task<bool> IsAppliedAsync(OperationPlan plan, IReadOnlyDictionary<string, string?> before, IReadOnlyDictionary<string, string?> current, CancellationToken cancellationToken = default)
    {
        if (!current.TryGetValue(NameOf(plan), out var state)) return Task.FromResult(false);
        return Task.FromResult(state == "disabled");
    }

    public Task<bool> IsRevertedAsync(OperationPlan plan, IReadOnlyDictionary<string, string?> before, IReadOnlyDictionary<string, string?> current, CancellationToken cancellationToken = default)
    {
        var name = NameOf(plan);
        if (!current.TryGetValue(name, out var state)) return Task.FromResult(false);
        if (!before.TryGetValue(name, out var expected)) return Task.FromResult(false);
        return Task.FromResult(state == expected);
    }

    private static string NameOf(OperationPlan plan) =>
        plan.Parameters.GetValueOrDefault("name", string.Empty).Trim();
}
