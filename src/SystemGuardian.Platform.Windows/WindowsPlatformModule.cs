using SystemGuardian.Core.Abstractions;
using SystemGuardian.Core.Recovery;
using Microsoft.Extensions.DependencyInjection;

namespace SystemGuardian.Core.Platform.Windows;

/// <summary>Registers the Windows platform adapter into the composition root.</summary>
public static class WindowsPlatformModule
{
    public static IServiceCollection AddWindowsPlatform(this IServiceCollection services)
    {
        services.AddSingleton<IPlatformAdapter, WindowsPlatformAdapter>();
        // Verified-inverse executors consumed by RecoveryEngine's journal path.
        services.AddSingleton<IOperationExecutor, StartupItemExecutor>();
        services.AddSingleton<IOperationExecutor, PowerPlanExecutor>();
        services.AddSingleton<IOperationExecutor, ProcessPriorityExecutor>();
        services.AddSingleton<IOperationExecutor, ScheduledTaskExecutor>();
        return services;
    }
}
