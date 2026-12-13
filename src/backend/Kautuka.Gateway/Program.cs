using System.Net;
using System.Reflection;

using Kautuka.Gateway.Infrastructure.Egress;

if (args is [Kautuka.Gateway.Domain.Memory.FactWorkerExtractor.Mode])
{
    Environment.ExitCode = await Kautuka.Gateway.Domain.Memory.FactWorkerExtractor.RunWorkerAsync().ConfigureAwait(false);
    return;
}

using var databaseWriterLease = KautukaDatabaseWriterLease.AcquireForMode(
    Environment.GetEnvironmentVariable("Kautuka__Mode"));

KautukaAspNetCoreStartupPolicy.SanitizeHostingStartupAssemblies();

var builder = WebApplication.CreateSlimBuilder(args);
builder.AddKautukaLogging(LogLevel.Debug);
GatewayAppBootstrap.ConfigureProductionServer(builder, IPAddress.Loopback);
GatewayAppBootstrap.ConfigureServices(builder);

var app = builder.Build();
_ = app.Services.GetRequiredService<GatewayOutboundHttpTransport>();
string buildVersion = typeof(GatewayProgramLog).Assembly
    .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?
    .InformationalVersion
    ?? "unknown";
GatewayProgramLog.StartupHostBuilt(app.Logger, app.Environment.EnvironmentName, app.Environment.ContentRootPath, buildVersion);

// The current schema must be bootstrapped and validated before GatewayState is resolved.
// GatewayState.FromDatabase deliberately rejects an absent or incompatible database.
KautukaDatabase database = app.Services.GetRequiredService<KautukaDatabase>();
GatewayProgramLog.StartupDatabaseResolved(app.Logger);
GatewayAppBootstrap.ConfigureApp(app, database);
GatewayProgramLog.StartupConfigureAppCompleted(app.Logger);

await app.RunAsync().ConfigureAwait(false);

static partial class GatewayProgramLog
{
    [LoggerMessage(EventId = 0, Level = LogLevel.Information, Message = "[GatewayStartup] Host built. Environment={Environment} ContentRoot={ContentRoot} BuildVersion={BuildVersion}")]
    public static partial void StartupHostBuilt(ILogger logger, string environment, string contentRoot, string buildVersion);

    [LoggerMessage(EventId = 3, Level = LogLevel.Information, Message = "[GatewayStartup] Database resolved. Starting ConfigureApp")]
    public static partial void StartupDatabaseResolved(ILogger logger);

    [LoggerMessage(EventId = 4, Level = LogLevel.Information, Message = "[GatewayStartup] ConfigureApp completed. Starting host run")]
    public static partial void StartupConfigureAppCompleted(ILogger logger);
}
