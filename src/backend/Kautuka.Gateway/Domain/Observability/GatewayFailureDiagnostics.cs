using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;

using Grpc.Core;

using Microsoft.Data.Sqlite;

namespace Kautuka.Gateway.Domain.Observability;

internal static partial class GatewayFailureDiagnostics
{
    private static readonly AsyncLocal<bool?> capture = new();
    private static readonly ActivitySource source = new(KautukaActivitySources.GatewayAgentRunSource);

    public static bool CaptureEnabled(bool fallback = false) => capture.Value ?? fallback;

    public static IDisposable BeginCapture(bool enabled)
    {
        var scope = new CaptureScope(capture.Value);
        capture.Value = enabled;
        return scope;
    }

    public static void Record(
        ILogger logger,
        string operation,
        Exception error,
        string? target = null,
        bool? includeErrorMessage = null,
        LogLevel level = LogLevel.Warning,
        [CallerMemberName] string member = "",
        [CallerFilePath] string file = "",
        [CallerLineNumber] int line = 0)
    {
        var details = Describe(error, includeErrorMessage ?? CaptureEnabled());
        Write(logger, level, operation, target, details, Location(file, member, line));
    }

    public static void RecordOutcome(
        ILogger logger, string operation, string reason, string? target, string? errorMessage = null, bool includeErrorMessage = false,
        [CallerMemberName] string member = "", [CallerFilePath] string file = "", [CallerLineNumber] int line = 0)
        => Write(logger, LogLevel.Warning, operation, target, new(null, reason, null, includeErrorMessage ? errorMessage : null), Location(file, member, line));

    public static void MarkFailure(Activity? activity, Exception error,
        [CallerMemberName] string member = "", [CallerFilePath] string file = "", [CallerLineNumber] int line = 0)
    {
        if (activity is not null)
        {
            Apply(activity, Describe(error, CaptureEnabled()), Location(file, member, line));
        }
    }

    private static void Write(ILogger logger, LogLevel level, string operation, string? target, Failure details, string location)
    {
        using Activity? activity = source.StartActivity(operation + " failed");
        if (activity is not null)
        {
            activity.SetTag("kautuka.failure.operation", operation);
            activity.SetTag("kautuka.failure.target", target);
            Apply(activity, details, location);
        }

        if (logger.IsEnabled(level))
        {
            string? traceId = Activity.Current?.TraceId.ToString();
            LogFailure(logger, level, operation, target, details.Type, details.Code, location, details.Stack,
                details.Message, traceId);
        }
    }

    private static void Apply(Activity activity, Failure details, string location)
    {
        activity.SetStatus(ActivityStatusCode.Error, details.Message);
        activity.SetTag("error.type", details.Type);
        activity.SetTag("error.code", details.Code);
        activity.SetTag("error.stacktrace", details.Stack);
        activity.SetTag("error.message", details.Message);
        activity.SetTag("code.location", location);
    }

    private static Failure Describe(Exception error, bool includeErrorMessage)
    {
        var chain = new List<Exception>(4);
        for (Exception? current = error; current is not null && chain.Count < 8; current = current.InnerException)
        {
            chain.Add(current);
        }

        Exception cause = chain[^1];
        // Render runtime frames, never Exception.ToString() or source paths. The catch site
        // remains available on Native AOT builds with reduced stack metadata.
        string stack = new StackTrace(cause, fNeedFileInfo: false).ToString();
        return new(
            cause.GetType().FullName,
            chain.Select(ErrorCode).FirstOrDefault(static code => code is not null),
            stack.Length <= 8192 ? stack : stack[..8192],
            includeErrorMessage ? string.Join("\nCaused by: ", chain.Select(static item => item.Message)) : null);
    }

    private static string? ErrorCode(Exception error) => error switch
    {
        RpcException rpc => rpc.StatusCode.ToString(),
        HttpRequestException { StatusCode: { } status } => ((int)status).ToString(CultureInfo.InvariantCulture),
        System.ClientModel.ClientResultException { Status: > 0 } client => client.Status.ToString(CultureInfo.InvariantCulture),
        SqliteException sqlite => sqlite.SqliteExtendedErrorCode.ToString(CultureInfo.InvariantCulture),
        TimeoutException => "timeout",
        _ => null,
    };

    private static string Location(string file, string member, int line)
        => string.Create(CultureInfo.InvariantCulture, $"{Path.GetFileName(file)}:{line} ({member})");

    private sealed record Failure(string? Type, string? Code, string? Stack, string? Message);

    private sealed class CaptureScope(bool? previous) : IDisposable
    {
        public void Dispose() => capture.Value = previous;
    }

    [LoggerMessage(Message =
        "Gateway failure in {Operation} ({Target}) at {Location}. Type={ExceptionType} Code={ErrorCode} TraceId={TraceId} Stack={StackTrace} Error={ErrorMessage}")]
    private static partial void LogFailure(ILogger logger, LogLevel level, string operation, string? target, string? exceptionType,
        string? errorCode, string location, string? stackTrace, string? errorMessage, string? traceId);
}
