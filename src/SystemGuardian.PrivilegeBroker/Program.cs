using SystemGuardian.PrivilegeBroker;
using Microsoft.Extensions.Logging;

var logger = LoggerFactory.Create(b => b.AddConsole()).CreateLogger<BrokerService>();
logger.LogInformation("System Guardian Privilege Broker starting (elevated).");

var broker = new BrokerService(logger);
var cts = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) => { e.Cancel = true; cts.Cancel(); };

try
{
    await broker.RunAsync(cts.Token);
}
finally
{
    await broker.DisposeAsync();
}
