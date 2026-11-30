using System.Diagnostics;
using SystemGuardian.Core.Models;
using SystemGuardian.Core.Recovery;
using SystemGuardian.Core.Safety;

namespace SystemGuardian.Core.Platform.Windows;

/// <summary>
/// Verified inverse for "ThrottleProcess": sets each live, non-protected target
/// process to BelowNormal with read-back verification. State keys are pids,
/// values "{startTicks}|{priorityClass}"; exited and reused pids (start-time
/// mismatch) are vacuously passed on both checks and skipped on invert, so an
/// unrelated process that reused a pid is never touched.
/// </summary>
public sealed class ProcessPriorityExecutor : IOperationExecutor
{
    public string OperationKey => "ThrottleProcess";

    public Task<IReadOnlyDictionary<string, string?>> CaptureStateAsync(OperationPlan plan, CancellationToken cancellationToken = default)
    {
        var state = new Dictionary<string, string?>(StringComparer.Ordinal);
        foreach (var pid in PidsOf(plan))
        {
            if (!TryGetLiveProcess(pid, out var process)) continue;
            using (process)
            {
                state[pid.ToString()] = $"{process.StartTime.Ticks}|{process.PriorityClass}";
            }
        }
        return Task.FromResult<IReadOnlyDictionary<string, string?>>(state);
    }

    public Task ApplyAsync(OperationPlan plan, CancellationToken cancellationToken = default)
    {
        // Phase 1: resolve and validate every pid BEFORE changing anything.
        var targets = new List<(int Pid, Process Process)>();
        try
        {
            foreach (var pid in PidsOf(plan))
            {
                if (!TryGetLiveProcess(pid, out var process)) continue; // exited — nothing to do.
                var name = process.ProcessName;
                if (SafetyPolicy.IsProtectedComponent(name))
                {
                    process.Dispose();
                    throw new InvalidOperationException(
                        $"'{name}' (pid {pid}) is a protected system process; no priority was changed.");
                }
                targets.Add((pid, process));
            }

            // Phase 2: throttle, then readback-verify each target.
            foreach (var (pid, process) in targets)
            {
                process.PriorityClass = ProcessPriorityClass.BelowNormal;
                if (process.PriorityClass != ProcessPriorityClass.BelowNormal)
                    throw new InvalidOperationException($"Priority change for pid {pid} did not verify on read-back.");
            }
        }
        catch
        {
            foreach (var (_, process) in targets) process.Dispose();
            throw;
        }
        foreach (var (_, process) in targets) process.Dispose();
        return Task.CompletedTask;
    }

    public Task InvertAsync(OperationPlan plan, IReadOnlyDictionary<string, string?> beforeState, CancellationToken cancellationToken = default)
    {
        foreach (var (key, value) in beforeState)
        {
            if (value is null) continue;
            var (ticks, priority) = ParseState(key, value);
            if (!int.TryParse(key, out var pid) || !TryGetLiveProcess(pid, out var process)) continue; // exited — skip.
            using (process)
            {
                if (process.StartTime.Ticks != ticks) continue; // pid reused — never touch an unrelated process.
                if (SafetyPolicy.IsProtectedComponent(process.ProcessName)) continue; // can never have been ours.
                process.PriorityClass = priority;
                if (process.PriorityClass != priority)
                    throw new InvalidOperationException($"Priority restore for pid {pid} did not verify on read-back.");
            }
        }
        return Task.CompletedTask;
    }

    public Task<bool> IsAppliedAsync(OperationPlan plan, IReadOnlyDictionary<string, string?> before, IReadOnlyDictionary<string, string?> current, CancellationToken cancellationToken = default)
    {
        foreach (var (key, value) in before)
        {
            if (value is null) continue;
            var (ticks, _) = ParseState(key, value);
            if (!current.TryGetValue(key, out var now) || now is null) continue; // exited — vacuous pass.
            var (nowTicks, nowPriority) = ParseState(key, now);
            if (nowTicks != ticks) continue; // pid reused — vacuous pass.
            if (nowPriority != ProcessPriorityClass.BelowNormal) return Task.FromResult(false);
        }
        return Task.FromResult(true);
    }

    public Task<bool> IsRevertedAsync(OperationPlan plan, IReadOnlyDictionary<string, string?> before, IReadOnlyDictionary<string, string?> current, CancellationToken cancellationToken = default)
    {
        foreach (var (key, value) in before)
        {
            if (value is null) continue;
            var (ticks, priority) = ParseState(key, value);
            if (!current.TryGetValue(key, out var now) || now is null) continue; // exited — vacuous pass.
            var (nowTicks, nowPriority) = ParseState(key, now);
            if (nowTicks != ticks) continue; // pid reused — vacuous pass.
            if (nowPriority != priority) return Task.FromResult(false);
        }
        return Task.FromResult(true);
    }

    private static IEnumerable<int> PidsOf(OperationPlan plan) =>
        plan.Parameters.GetValueOrDefault("pids", string.Empty)
            .Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(s => int.TryParse(s, out _))
            .Select(int.Parse);

    private static bool TryGetLiveProcess(int pid, out Process process)
    {
        Process? candidate = null;
        try
        {
            candidate = Process.GetProcessById(pid);
            if (candidate.HasExited) { candidate.Dispose(); process = null!; return false; }
            // Touch a property that can throw for processes we may not inspect.
            _ = candidate.ProcessName;
            process = candidate;
            return true;
        }
        catch
        {
            candidate?.Dispose();
            process = null!;
            return false;
        }
    }

    private static (long Ticks, ProcessPriorityClass Priority) ParseState(string key, string value)
    {
        var idx = value.IndexOf('|');
        if (idx < 0 || !long.TryParse(value[..idx], out var ticks)
            || !Enum.TryParse(value[(idx + 1)..], out ProcessPriorityClass priority))
            throw new InvalidOperationException($"Malformed priority state for pid '{key}'; nothing was changed.");
        return (ticks, priority);
    }
}
