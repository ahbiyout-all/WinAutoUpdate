using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Serilog;
using WinAutoUpdate.PowerController.Agent;
using WinAutoUpdate.PowerController.Agent.Commands;
using WinAutoUpdate.PowerController.Agent.Configuration;
using WinAutoUpdate.PowerController.Agent.Network;
using WinAutoUpdate.PowerController.Agent.Power;
using WinAutoUpdate.PowerController.Core;
using WinAutoUpdate.PowerController.Core.Networking;
using WinAutoUpdate.PowerController.Core.Storage;

var logDirectory = Path.Combine(
    Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
    "WinAutoUpdate", "logs");
Directory.CreateDirectory(logDirectory);

Log.Logger = new LoggerConfiguration()
    .MinimumLevel.Information()
    .WriteTo.Console()
    .WriteTo.File(Path.Combine(logDirectory, "powercontroller-.log"), rollingInterval: RollingInterval.Day, retainedFileCountLimit: 30)
    .CreateBootstrapLogger();

try
{
    var builder = Host.CreateApplicationBuilder(args);
    builder.Configuration
        .AddJsonFile(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData),
            "WinAutoUpdate", "powercontroller.json"), optional: true, reloadOnChange: false)
        .AddEnvironmentVariables();

    var options = builder.Configuration.GetSection(AgentOptions.SectionName).Get<AgentOptions>() ?? new AgentOptions();
    var dataDirectory = string.IsNullOrWhiteSpace(options.DataDirectory)
        ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "WinAutoUpdate", "PowerController")
        : options.DataDirectory;
    Directory.CreateDirectory(dataDirectory);
    options.DataDirectory = dataDirectory;
    builder.Services.AddSingleton(options);

    builder.Services.AddSingleton(new RuleStore(Path.Combine(dataDirectory, PowerControllerConstants.RulesFileName)));
    builder.Services.AddSingleton(new SettingsStore(Path.Combine(dataDirectory, PowerControllerConstants.SettingsFileName)));
    builder.Services.AddSingleton<ReplyHub>();
    builder.Services.AddSingleton<PowerActionExecutor>();
    builder.Services.AddSingleton<CommandProcessor>();
    builder.Services.AddSingleton<TcpCommandServer>();
    builder.Services.AddSingleton<UdpBypassServer>();
    builder.Services.AddSingleton<BeaconHubListener>();
    builder.Services.AddHostedService<PowerControllerWorker>();

    builder.Services.AddWindowsService(serviceOptions =>
        serviceOptions.ServiceName = PowerControllerConstants.ComponentName);
    builder.Services.AddSerilog(Log.Logger, dispose: false);

    var host = builder.Build();
    Log.Information("{Product} {Version} starting (data: {Data})",
        PowerControllerConstants.ProductName, PowerControllerConstants.ProtocolVersion, dataDirectory);
    await host.RunAsync();
    return 0;
}
catch (Exception ex)
{
    Log.Fatal(ex, "{Product} terminated unexpectedly", PowerControllerConstants.ProductName);
    return 1;
}
finally
{
    Log.CloseAndFlush();
}
