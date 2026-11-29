using SystemGuardian.Core;
using SystemGuardian.Core.Platform.Windows;
using SystemGuardian.Service;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

var dataDir = Path.Combine(
    Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "SystemGuardian");

var host = Host.CreateDefaultBuilder(args)
    .UseWindowsService(options => options.ServiceName = "SystemGuardianAgent")
    .ConfigureServices((ctx, services) =>
    {
        services.AddLogging(b => b.AddConsole());
        services.AddSystemGuardianCore(dataDir);
        services.AddWindowsPlatform();
        services.AddHostedService<Agent>();
    })
    .Build();

await host.Services.GetRequiredService<SystemGuardian.Core.Abstractions.IPersistenceStore>().InitializeAsync();
await host.RunAsync();
