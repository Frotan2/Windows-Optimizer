using SystemGuardian.Core.Models;

namespace SystemGuardian.Core.Abstractions;

/// <summary>A monitor that can collect one slice of system state.</summary>
public interface IMonitor
{
    string Name { get; }
    Task<SystemSnapshot> CollectAsync(SystemSnapshot partial, CancellationToken cancellationToken);
}
