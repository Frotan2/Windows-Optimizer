using SystemGuardian.Core.Abstractions;
using Microsoft.Extensions.DependencyInjection;

namespace SystemGuardian.Core.Platform.Windows;

/// <summary>Registers the Windows platform adapter into the composition root.</summary>
public static class WindowsPlatformModule
{
    public static IServiceCollection AddWindowsPlatform(this IServiceCollection services)
    {
        services.AddSingleton<IPlatformAdapter, WindowsPlatformAdapter>();
        return services;
    }
}
