using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

using Microsoft.Extensions.AI;
using Microsoft.Extensions.Logging.Abstractions;

namespace Kautuka.Gateway.Domain.Memory;

// The worker never opens a database, network connection, credentials client or listening socket.
// One job per process keeps both the caller's fact candidates and the model reply inside that job.
internal sealed record FactWorkerCandidate(GatewayMemoryFact Fact, string? SubjectKey);
internal sealed record FactWorkerRequest(string TargetType, string TargetId, string Owner, string Message,
    DateTimeOffset Timestamp, bool HasModel, FactWorkerCandidate[] Candidates);

internal sealed record FactWorkerModelRequest(string Prompt, int? MaxOutputTokens);
internal sealed record FactWorkerResult(GatewayMemoryFact Fact, string? ReplacesId, string? EvidenceFingerprint, string? SourceQuote, string? SubjectKey);

[JsonSerializable(typeof(FactWorkerRequest))]
[JsonSerializable(typeof(FactWorkerModelRequest))]
[JsonSerializable(typeof(FactWorkerResult[]))]
[JsonSerializable(typeof(string))]
internal sealed partial class FactWorkerJson : JsonSerializerContext;

// These numeric statuses are private to the paired executable and never carry customer text.
internal enum FactWorkerError
{
    InvalidModelOutput = 20,
    IncompleteFact = 21,
    MissingOwnerQuote = 22,
    UnknownPriorFact = 23,
    UnsupportedCorrection = 24,
}

internal static class FactWorkerErrors
{
    internal static InvalidDataException Invalid(FactWorkerError reason)
    {
        var error = new InvalidDataException($"Fact extraction rejected the model output ({reason}).");
        error.Data[nameof(FactWorkerError)] = reason;
        return error;
    }

    internal static FactWorkerError? Reason(Exception error)
        => error.Data[nameof(FactWorkerError)] is FactWorkerError reason ? reason : null;
}

internal sealed class FactWorkerExtractor : IMemoryFactExtractor
{
    internal const string Mode = "--memory-fact-worker";

    public async Task<IReadOnlyList<GatewayMemoryFact>> ExtractAsync(IChatClient? client, string targetType,
        string targetId, string ownerUserId, string userMessage, string assistantMessage, DateTimeOffset timestamp,
        IReadOnlyList<GatewayMemoryFact>? priorFacts = null, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var candidates = priorFacts?.Where(f => f.TargetId == targetId && f.TargetType == targetType
            && f.OwnerUserId == ownerUserId).ToArray() ?? [];
        using var process = Start();
        try
        {
            var req = new FactWorkerRequest(targetType, targetId, ownerUserId, userMessage, timestamp, client is not null,
                candidates.Select(f => new FactWorkerCandidate(f, f.SubjectKey)).ToArray());
            await SendAsync(process.StandardInput, JsonSerializer.Serialize(req, FactWorkerJson.Default.FactWorkerRequest), cancellationToken).ConfigureAwait(false);
            if (client is not null)
            {
                var request = JsonSerializer.Deserialize(await ReadWorkerAsync(process, cancellationToken).ConfigureAwait(false),
                    FactWorkerJson.Default.FactWorkerModelRequest) ?? throw new InvalidDataException("Missing fact worker model request.");
                var response = await client.GetResponseAsync(request.Prompt,
                    ModelMemoryFactExtractor.CreateModelOptions(client, request.MaxOutputTokens), cancellationToken).ConfigureAwait(false);
                await SendAsync(process.StandardInput, JsonSerializer.Serialize(response.Text, FactWorkerJson.Default.String), cancellationToken).ConfigureAwait(false);
            }
            process.StandardInput.Close();
            var results = JsonSerializer.Deserialize(await ReadWorkerAsync(process, cancellationToken).ConfigureAwait(false),
                FactWorkerJson.Default.FactWorkerResultArray) ?? throw new InvalidDataException("Missing fact worker result.");
            await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
            if (process.ExitCode != 0) throw new IOException("Fact extraction worker failed.");
            var facts = new List<GatewayMemoryFact>();
            foreach (var result in results)
            {
                var fact = result.Fact;
                if (fact.TargetType != targetType || fact.TargetId != targetId || fact.OwnerUserId != ownerUserId)
                    throw new InvalidDataException("Fact extraction worker returned an unexpected scope.");
                if (result.SourceQuote is { } quote && (quote.Length == 0 || !userMessage.Contains(quote, StringComparison.Ordinal)))
                    throw FactWorkerErrors.Invalid(FactWorkerError.MissingOwnerQuote);
                var previous = result.ReplacesId is null ? null : Array.Find(candidates, f => f.Id == result.ReplacesId);
                if (result.ReplacesId is not null && previous is null)
                    throw new InvalidDataException("Fact extraction worker returned an unknown prior fact.");
                facts.Add(fact with { Replaces = previous, EvidenceFingerprint = result.EvidenceFingerprint, SourceQuote = result.SourceQuote, SubjectKey = result.SubjectKey });
            }
            return facts;
        }
        finally
        {
            if (!process.HasExited)
            {
                // Close the job when the Gateway cancels its call, including during model inference.
                try { process.Kill(); } catch (InvalidOperationException) when (process.HasExited) { }
                await process.WaitForExitAsync(CancellationToken.None).ConfigureAwait(false);
            }
        }
    }

    private static Process Start()
    {
        string name = OperatingSystem.IsWindows() ? "Kautuka.Gateway.exe" : "Kautuka.Gateway";
        string? active = Environment.ProcessPath;
        string? activeName = Path.GetFileNameWithoutExtension(active);
        // Appliance publishing renames the native executable to kautuka-gateway.
        string path = string.Equals(activeName, "kautuka-gateway", StringComparison.OrdinalIgnoreCase)
            ? active! : Path.Combine(AppContext.BaseDirectory, name);
        var info = new ProcessStartInfo(path)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            StandardInputEncoding = new UTF8Encoding(false),
            StandardOutputEncoding = Encoding.UTF8,
            WorkingDirectory = AppContext.BaseDirectory,
        };
        info.ArgumentList.Add(Mode);
        // Framework-dependent developer builds need the runtime location. Never inherit
        // provider keys, Gateway configuration, startup hooks or tracing exporters.
        info.Environment.Clear();
        foreach (string key in new[] { "SystemRoot", "DOTNET_ROOT", "DOTNET_ROOT_X64", "DOTNET_ROOT_ARM64" })
            if (Environment.GetEnvironmentVariable(key) is string value) info.Environment[key] = value;
        return Process.Start(info) ?? throw new IOException("Could not start fact extraction worker.");
    }

    private static async Task SendAsync(TextWriter writer, string line, CancellationToken ct)
    {
        await writer.WriteLineAsync(line.AsMemory(), ct).ConfigureAwait(false);
        await writer.FlushAsync(ct).ConfigureAwait(false);
    }

    private static async Task<string> ReadAsync(TextReader reader, CancellationToken ct)
        => await reader.ReadLineAsync(ct).ConfigureAwait(false) ?? throw new EndOfStreamException("Fact extraction pipe closed.");

    private static async Task<string> ReadWorkerAsync(Process process, CancellationToken ct)
    {
        string? line = await process.StandardOutput.ReadLineAsync(ct).ConfigureAwait(false);
        if (line is not null) return line;
        await process.WaitForExitAsync(ct).ConfigureAwait(false);
        var code = (FactWorkerError)process.ExitCode;
        if (Enum.IsDefined(code)) throw FactWorkerErrors.Invalid(code);
        throw new EndOfStreamException("Fact extraction worker stopped before returning a result.");
    }

    [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1031:Do not catch general exception types",
        Justification = "The process boundary must return an unsuccessful exit without logging sensitive content from parser exceptions.")]
    internal static async Task<int> RunWorkerAsync()
    {
        try
        {
            Console.InputEncoding = Encoding.UTF8;
            Console.OutputEncoding = new UTF8Encoding(false);
            var req = JsonSerializer.Deserialize(await ReadAsync(Console.In, CancellationToken.None).ConfigureAwait(false),
                FactWorkerJson.Default.FactWorkerRequest) ?? throw new InvalidDataException();
            var extractor = new ChatMemoryFactExtractor(
                new ModelMemoryFactExtractor(new JsonMemoryResponseParser(NullLogger<JsonMemoryResponseParser>.Instance), NullLogger<ModelMemoryFactExtractor>.Instance),
                new HeuristicMemoryFactExtractor(NullLogger<HeuristicMemoryFactExtractor>.Instance));
            using var bridge = req.HasModel ? new ScopedModelClient() : null;
            var facts = await extractor.ExtractAsync(bridge, req.TargetType, req.TargetId, req.Owner, req.Message,
                string.Empty, req.Timestamp, req.Candidates.Select(c => c.Fact with { SubjectKey = c.SubjectKey }).ToArray(), CancellationToken.None).ConfigureAwait(false);
            var results = facts.Select(f => new FactWorkerResult(f, f.Replaces?.Id, f.EvidenceFingerprint, f.SourceQuote, f.SubjectKey)).ToArray();
            await SendAsync(Console.Out, JsonSerializer.Serialize(results, FactWorkerJson.Default.FactWorkerResultArray), CancellationToken.None).ConfigureAwait(false);
            return 0;
        }
        catch (InvalidDataException ex) when (FactWorkerErrors.Reason(ex) is not null)
        {
            return (int)FactWorkerErrors.Reason(ex)!.Value;
        }
        catch (Exception)
        {
            // Never print exception messages: the original turn can occur in a parser error.
            return 1;
        }
    }

    private sealed class ScopedModelClient : IChatClient
    {
        public async Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
            CancellationToken cancellationToken = default)
        {
            var message = messages.Single();
            if (message.Role != ChatRole.User) throw new InvalidDataException("Unexpected extraction model role.");
            var request = new FactWorkerModelRequest(message.Text, options?.MaxOutputTokens);
            await SendAsync(Console.Out, JsonSerializer.Serialize(request, FactWorkerJson.Default.FactWorkerModelRequest), cancellationToken).ConfigureAwait(false);
            string text = JsonSerializer.Deserialize(await ReadAsync(Console.In, cancellationToken).ConfigureAwait(false),
                FactWorkerJson.Default.String) ?? string.Empty;
            return new ChatResponse(new ChatMessage(ChatRole.Assistant, text));
        }

        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages,
            ChatOptions? options = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();
        public object? GetService(Type serviceType, object? serviceKey = null) => null;
        public void Dispose() { }
    }
}
