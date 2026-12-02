using System.Collections.Concurrent;
using System.Text.Json;

using Kautuka.Telemetry.DependencyInjection;
using Kautuka.Telemetry.Telemetry;

using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Console;
using Microsoft.Extensions.Options;

namespace Kautuka.IntegrationTests;

[Collection(ProcessEnvironmentTestGroup.Name)]
public sealed class GatewayLogLevelSettingsTests
{
    private const string application = "Kautuka.LogLevelProbe";
    private const string providerSpecific = "Kautuka.LogLevelProbe.Provider";
    private const string aspNet = "Microsoft.AspNetCore.LogLevelProbe";
    private const string lifetime = "Microsoft.Hosting.Lifetime.LogLevelProbe";
    private static readonly string[] categories = [application, providerSpecific, aspNet, lifetime];
    private static readonly Action<ILogger, Exception?> debug = LoggerMessage.Define(LogLevel.Debug, new EventId(0), "Debug probe");
    private static readonly Action<ILogger, Exception?> info = LoggerMessage.Define(LogLevel.Information, new EventId(1), "Information probe");
    private static readonly Action<ILogger, Exception?> warning = LoggerMessage.Define(LogLevel.Warning, new EventId(2), "Warning probe");
    private static readonly Action<ILogger, Exception?> error = LoggerMessage.Define(LogLevel.Error, new EventId(3), "Error probe");

    [Fact]
    public async Task SavedLevelFiltersExistingLoggersAndIsRestoredOnRestart()
    {
        var capture = new ProbeLogProvider();
        await using var fixture = await PersonaSettingsEndpointsTests.PersonaApiFixture.CreateAsync(configureBuilder: builder =>
        {
            builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Logging:LogLevel:Default"] = "Information",
                ["Logging:Console:FormatterName"] = "json",
                [$"Logging:LogLevelProbe:LogLevel:{providerSpecific}"] = "Information",
                [KautukaTelemetryDefaults.LogsEndpointKey] = "",
                [KautukaTelemetryDefaults.TracesEndpointKey] = "",
                [KautukaTelemetryDefaults.MetricsEndpointKey] = "",
            });
            builder.AddKautukaLogging(LogLevel.Debug);
            builder.Logging.AddProvider(capture);
        });
        Assert.Equal(ConsoleFormatterNames.Json,
            fixture.Services.GetRequiredService<IOptionsMonitor<ConsoleLoggerOptions>>().CurrentValue.FormatterName);
        string token = await fixture.LoginAsBootstrapAdminAsync();
        ILogger[] existing = CreateLoggers(fixture.Services);

        await SaveLevelAsync("ERROR");
        Emit(existing);
        AssertAllErrors();

        await SaveLevelAsync("DEBUG");
        Emit(existing);
        AssertLevels(application, LogLevel.Debug, LogLevel.Information, LogLevel.Warning, LogLevel.Error);
        AssertLevels(providerSpecific, LogLevel.Information, LogLevel.Warning, LogLevel.Error);
        AssertLevels(aspNet, LogLevel.Warning, LogLevel.Error);
        AssertLevels(lifetime, LogLevel.Information, LogLevel.Warning, LogLevel.Error);

        await SaveLevelAsync("NOTSET");
        Emit(existing);
        AssertLevels(application, LogLevel.Debug, LogLevel.Information, LogLevel.Warning, LogLevel.Error);
        await fixture.RestartAsync();
        Emit(CreateLoggers(fixture.Services));
        AssertLevels(application, LogLevel.Debug, LogLevel.Information, LogLevel.Warning, LogLevel.Error);

        await SaveLevelAsync("ERROR");
        await fixture.RestartAsync();
        Emit(CreateLoggers(fixture.Services));
        AssertAllErrors();

        async Task SaveLevelAsync(string value)
        {
            using JsonDocument response = await fixture.SendJsonAsync(HttpMethod.Put, "/api/settings/advanced",
                new { system = new { logLevel = value } }, token);
            Assert.Equal(value, response.RootElement.GetProperty("system").GetProperty("logLevel").GetString());
        }

        void Emit(IEnumerable<ILogger> loggers)
        {
            capture.Records.Clear();
            foreach (ILogger logger in loggers)
            {
                debug(logger, null);
                info(logger, null);
                warning(logger, null);
                error(logger, null);
            }
        }

        void AssertAllErrors()
        {
            foreach (string category in categories)
            {
                AssertLevels(category, LogLevel.Error);
            }
        }

        void AssertLevels(string category, params LogLevel[] expected)
            => Assert.Equal(expected, capture.Records.Where(record => record.Category == category).Select(record => record.Level));
    }

    private static ILogger[] CreateLoggers(IServiceProvider services)
    {
        var factory = services.GetRequiredService<ILoggerFactory>();
        return [.. categories.Select(category => factory.CreateLogger(category))];
    }

    [ProviderAlias("LogLevelProbe")]
    private sealed class ProbeLogProvider : ILoggerProvider
    {
        public ConcurrentQueue<(string Category, LogLevel Level)> Records { get; } = new();

        public ILogger CreateLogger(string categoryName) => new ProbeLogger(categoryName, Records);

        public void Dispose() { }

        private sealed class ProbeLogger(string category, ConcurrentQueue<(string, LogLevel)> records) : ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

            public bool IsEnabled(LogLevel logLevel) => categories.Contains(category, StringComparer.Ordinal);

            public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
                Func<TState, Exception?, string> formatter)
            {
                if (IsEnabled(logLevel))
                {
                    records.Enqueue((category, logLevel));
                }
            }
        }
    }
}
