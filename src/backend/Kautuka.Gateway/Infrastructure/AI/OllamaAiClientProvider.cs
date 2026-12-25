using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using System.Text.Json.Serialization.Metadata;

using Kautuka.Gateway.Domain.Execution;
using Kautuka.Gateway.Domain.Runtime;
using Kautuka.NetworkAccess.Client;

using Microsoft.Extensions.AI;

using OllamaSharp;

namespace Kautuka.Gateway.Infrastructure.AI;

internal sealed class OllamaAiClientProvider(
    IRunLimitResolver? runLimitResolver = null,
    string? defaultBaseUrl = null,
    INetworkAccessChecker? checker = null,
    Func<INetworkAccessChecker?, HttpMessageHandler>? transportFactory = null) : IAiClientProvider
{
    public async ValueTask<bool> SupportsImageInputAsync(JsonObject settings, string modelName, CancellationToken ct)
    {
        // Metadata is optional. Keep the tool's text result if an older server cannot answer.
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(ct);
        timeout.CancelAfter(TimeSpan.FromSeconds(5));
        try
        {
            var (declared, _) = await IntrospectModelAsync(settings, modelName, null, timeout.Token).ConfigureAwait(false);
            return declared.SupportsImageInput == true;
        }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested)
        {
            return false;
        }
        catch (Exception ex) when (ex is HttpRequestException or IOException or JsonException or InvalidOperationException)
        {
            return false;
        }
    }

    private const string httpTimeoutSettingKey = "http_timeout_seconds";

    /// <summary>
    /// OllamaSharp ships an internal source-gen context that includes
    /// <c>OllamaFunctionResultContent</c> (needed when mapping tool results). Our public
    /// mirror cannot reference that internal type, so we resolve theirs at runtime.
    /// </summary>
    private static readonly JsonSerializerContext ollamaJsonContext = ResolveOllamaSharpJsonContext();

    public string ProviderType => "ollama";

    private string? ResolveBaseUrl(JsonObject settings)
    {
        string? stored = AiProviderSettings.GetString(settings, "base_url");
        return string.IsNullOrWhiteSpace(stored) ? defaultBaseUrl : stored;
    }

    public IChatClient? TryCreate(JsonObject settings, string modelName, string? apiKey)
    {
        _ = apiKey;
        string? baseUrl = ResolveBaseUrl(settings);
        if (string.IsNullOrWhiteSpace(baseUrl))
        {
            return null;
        }

        // Native Ollama /api/chat via OllamaSharp so thinking maps to TextReasoningContent
        // and tool calls map to FunctionCallContent for MAF — without the OpenAI /v1 shim
        // that drops delta.reasoning.
        var address = new Uri(EnsureTrailingSlash(baseUrl));
#pragma warning disable CA2000 // StreamingClient owns the native client and HttpClient, which owns the handler.
        var bodyCancellation = new AsyncLocal<CancellationToken>();
        var http = CreateHttpClient(ResolveHttpTimeout(settings), address, bodyCancellation, modelName);
        try
        {
            var native = new OllamaApiClient(http, modelName, ollamaJsonContext);
            native.IncomingJsonSerializerOptions.TypeInfoResolver = ollamaJsonContext.WithAddedModifier(ObserveChatErrors);
            return new StreamingClient(native, bodyCancellation, http);
        }
        catch
        {
            http.Dispose();
            throw;
        }
#pragma warning restore CA2000
    }

    // Ollama can finish a successful HTTP response with an NDJSON error frame.
    // OllamaSharp 5.5.6 reads chat frames directly, without its generic error check.
    // Extend just the SDK contract to avoid buffering or double-parsing the stream.
    private static void ObserveChatErrors(JsonTypeInfo contract)
    {
        if (contract.Type != typeof(OllamaSharp.Models.Chat.ChatResponseStream)
            || contract.Properties.Any(static property => property.Name == "error"))
            return;

        var error = JsonMetadataServices.CreatePropertyInfo<string>(contract.Options, new JsonPropertyInfoValues<string>
        {
            DeclaringType = contract.Type,
            PropertyName = "error",
            IsProperty = true,
            IsPublic = true,
            PropertyTypeInfo = JsonMetadataServices.CreateValueInfo<string>(contract.Options, JsonMetadataServices.StringConverter),
        });
        error.Set = static (_, value) =>
        {
            if (value is not string message || string.IsNullOrWhiteSpace(message)) return;

            // A provider diagnostic can echo document text or private tool arguments.
            if (message.Contains("invalid arguments in call to tool", StringComparison.OrdinalIgnoreCase)
                || message.Contains("failed to parse tool call", StringComparison.OrdinalIgnoreCase))
                throw new ModelToolCallException("invalid_tool_arguments",
                    RunFailureNotice.For("invalid_tool_arguments"));

            throw new ModelToolCallException("provider_stream_error",
                RunFailureNotice.For("provider_stream_error"));
        };
        contract.Properties.Add(error);
    }

    public IEmbeddingGenerator<string, Embedding<float>>? TryCreateEmbeddingGenerator(
        JsonObject settings,
        string modelName,
        string? apiKey)
    {
        _ = apiKey;
        string? baseUrl = ResolveBaseUrl(settings);
        if (string.IsNullOrWhiteSpace(baseUrl))
        {
            return null;
        }

        return CreateClient(baseUrl, modelName, settings);
    }

    public async Task<IReadOnlyList<DiscoveredModelDefinition>> DiscoverModelsAsync(
        JsonObject settings,
        string? apiKey,
        bool throwOnFailure = false,
        CancellationToken cancellationToken = default)
    {
        _ = apiKey;
        string? baseUrl = ResolveBaseUrl(settings);
        if (string.IsNullOrWhiteSpace(baseUrl))
        {
            if (throwOnFailure)
            {
                throw new InvalidOperationException("Provider base URL is not configured.");
            }

            return [];
        }

        try
        {
            using var http = CreateHttpClient(ResolveHttpTimeout(settings));
            using HttpResponseMessage response = await http.GetAsync(
                new Uri($"{baseUrl.TrimEnd('/')}/api/tags", UriKind.Absolute), cancellationToken).ConfigureAwait(false);
            if (throwOnFailure)
                response.EnsureSuccessStatusCode();
            else if (!response.IsSuccessStatusCode)
                return [];

            using JsonDocument payload = JsonDocument.Parse(await response.Content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false));
            if (!payload.RootElement.TryGetProperty("models", out JsonElement modelsArray)
                || modelsArray.ValueKind != JsonValueKind.Array)
            {
                if (throwOnFailure)
                    throw new JsonException("Ollama model discovery response did not contain a 'models' array.");

                return [];
            }

            return [.. modelsArray.EnumerateArray()
                .Select(static m => m.TryGetProperty("name", out JsonElement n) ? n.GetString() ?? string.Empty : string.Empty)
                .Where(static name => !string.IsNullOrEmpty(name))
                .Select(static name => DiscoveredModelCapabilities.FromModelId(name, name))];
        }
        catch (HttpRequestException) when (!throwOnFailure)
        {
            return [];
        }
        catch (JsonException) when (!throwOnFailure)
        {
            return [];
        }
        catch (IOException) when (!throwOnFailure)
        {
            return [];
        }
    }

    public async Task<(DeclaredCapabilities Declared, string? ModelDigest)> IntrospectModelAsync(
        JsonObject settings, string modelName, string? apiKey, CancellationToken ct = default)
    {
        _ = apiKey;
        string? baseUrl = ResolveBaseUrl(settings);
        if (string.IsNullOrWhiteSpace(baseUrl))
        {
            return (new DeclaredCapabilities(), null);
        }

        using var http = CreateHttpClient(ResolveHttpTimeout(settings));
        string body = JsonSerializer.Serialize(new OllamaShowRequest(modelName), KautukaJsonContext.Default.OllamaShowRequest);
        using var content = new StringContent(body, System.Text.Encoding.UTF8, "application/json");
        using HttpResponseMessage response = await http.PostAsync(
            new Uri($"{baseUrl.TrimEnd('/')}/api/show", UriKind.Absolute), content, ct).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
            return (new DeclaredCapabilities(), null);

        using JsonDocument payload = JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct).ConfigureAwait(false));
        JsonElement root = payload.RootElement;

        string? digest = root.TryGetProperty("digest", out JsonElement d) ? d.GetString() : null;
        string? family = root.TryGetProperty("details", out JsonElement details)
            && details.TryGetProperty("family", out JsonElement f)
            ? f.GetString()
            : null;

        var controls = ReasoningControls.FromOllama(root);
        bool isThinkingModel = controls.Levels.Length > 0 || IsKnownThinkingFamily(family, modelName);

        return (new DeclaredCapabilities
        {
            SupportsImageInput = root.TryGetProperty("capabilities", out JsonElement capabilities)
                && capabilities.ValueKind == JsonValueKind.Array
                    ? capabilities.EnumerateArray().Any(static c => c.ValueKind == JsonValueKind.String && c.ValueEquals("vision"))
                    : null,
            ReasoningLevels = controls.Levels,
            DefaultReasoning = controls.Default,
            ModelFamily = family,
            ModelDigest = digest,
            IsThinkingModel = isThinkingModel ? true : null,
            SupportsReasoningChannel = isThinkingModel ? true : null,
        }, digest);
    }

    private OllamaApiClient CreateClient(string baseUrl, string modelName, JsonObject settings)
    {
        // Chat clients are long-lived for the agent runtime; OllamaApiClient does not take
        // ownership of an externally supplied HttpClient (_disposeHttpClient stays false).
#pragma warning disable CA2000
        var http = CreateHttpClient(ResolveHttpTimeout(settings), new Uri(EnsureTrailingSlash(baseUrl)));
        return new OllamaApiClient(http, modelName, ollamaJsonContext);
#pragma warning restore CA2000
    }

    private HttpClient CreateHttpClient(TimeSpan timeout, Uri? baseAddress = null, AsyncLocal<CancellationToken>? bodyCancellation = null, string? modelName = null)
    {
#pragma warning disable CA2000 // Caller disposes or client owns
        HttpMessageHandler handler = transportFactory is null
            ? new NetworkAccessCheckHandler(checker ?? FailClosedNetworkAccessChecker.Instance, new SocketsHttpHandler { AllowAutoRedirect = false })
            : transportFactory(checker) ?? throw new InvalidOperationException("Configured model transport returned no handler.");
        var client = new HttpClient(handler, disposeHandler: true);
        try
        {
            if (bodyCancellation is not null)
            {
                // Keep NAC outermost for both direct and appliance CONNECT transports.
                if (handler is not NetworkAccessCheckHandler { InnerHandler: { } inner } access)
                {
                    throw new InvalidOperationException("Streaming requires a network access checked model transport.");
                }
                access.InnerHandler = new StreamingHandler(inner, bodyCancellation, modelName!);
            }
            client.Timeout = timeout;
            client.BaseAddress = baseAddress;
            return client;
        }
        catch
        {
            client.Dispose();
            throw;
        }
#pragma warning restore CA2000
    }

    // OllamaSharp 5.5.2 streams lines without passing the caller token to ReadLineAsync.
    // HttpClient's transport token ends at the headers. Keep the caller's cancellation
    // scoped to this enumeration so stopping one chat cannot close a concurrent chat.
    private sealed class StreamingHandler(HttpMessageHandler inner, AsyncLocal<CancellationToken> bodyCancellation, string modelName) : DelegatingHandler(inner)
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            CancellationToken bodyToken = bodyCancellation.Value;
            HttpResponseMessage response = await base.SendAsync(request, cancellationToken).ConfigureAwait(false);
            if (response.StatusCode == System.Net.HttpStatusCode.NotFound)
            {
                using (response)
                {
                    // A reverse proxy can also return a 404. Never relay an arbitrary body to chat.
                    if (response.Content.Headers.ContentLength is > 0 and <= 4096)
                    {
                        try
                        {
                            using JsonDocument body = JsonDocument.Parse(await response.Content.ReadAsByteArrayAsync(cancellationToken).ConfigureAwait(false));
                            if (body.RootElement.ValueKind == JsonValueKind.Object &&
                                body.RootElement.TryGetProperty("error", out JsonElement error) &&
                                error.ValueKind == JsonValueKind.String && error.ValueEquals($"model '{modelName}' not found"))
                            {
                                throw new ModelToolCallException("ollama_model_missing",
                                    $"Ollama could not find model '{modelName}'. Install it or choose another model in the agent settings.");
                            }
                        }
                        catch (JsonException)
                        {
                            // Non-JSON 404s use the safe provider notice below.
                        }
                    }
                    throw new ModelToolCallException("ollama_not_found", RunFailureNotice.For("ollama_not_found"));
                }
            }
            if (bodyToken.CanBeCanceled)
            {
                // The enumeration's short-lived token source owns this registration.
                _ = bodyToken.UnsafeRegister(static state => ((HttpResponseMessage)state!).Dispose(), response);
            }
            return response;
        }
    }

    private sealed class StreamingClient(IChatClient inner, AsyncLocal<CancellationToken> bodyCancellation, HttpClient http) : DelegatingChatClient(inner)
    {
        public override async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
            IEnumerable<ChatMessage> messages,
            ChatOptions? options = null,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            CancellationToken previous = bodyCancellation.Value;
            bodyCancellation.Value = lifetime.Token;
            try
            {
                var reader = base.GetStreamingResponseAsync(messages, options, cancellationToken)
                    .GetAsyncEnumerator(cancellationToken);
                await using var stream = reader.ConfigureAwait(false);
                while (true)
                {
                    bool available;
                    try
                    {
                        available = await reader.MoveNextAsync().ConfigureAwait(false);
                    }
                    catch (Exception ex) when (cancellationToken.IsCancellationRequested
                        && ex is IOException or HttpRequestException or ObjectDisposedException)
                    {
                        throw new OperationCanceledException("Chat response cancelled.", ex, cancellationToken);
                    }
                    cancellationToken.ThrowIfCancellationRequested();
                    if (!available) yield break;
                    yield return reader.Current;
                }
            }
            finally
            {
                bodyCancellation.Value = previous;
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing) http.Dispose();
            base.Dispose(disposing);
        }
    }

    private TimeSpan ResolveHttpTimeout(JsonObject settings)
        => AiProviderSettings.GetTimeout(
            settings,
            httpTimeoutSettingKey,
            runLimitResolver?.GetModelTimeout() ?? AiProviderSettings.DefaultHttpTimeout);

    [UnconditionalSuppressMessage(
        "Trimming",
        "IL2026",
        Justification = "Resolves OllamaSharp's shipped JsonSourceGenerationContext by well-known type name; rooted via DynamicDependency.")]
    [UnconditionalSuppressMessage(
        "Trimming",
        "IL2075",
        Justification = "Default property access is rooted via DynamicDependency on PublicProperties.")]
    [DynamicDependency(
        DynamicallyAccessedMemberTypes.PublicProperties,
        "OllamaSharp.Models.JsonSourceGenerationContext",
        "OllamaSharp")]
    private static JsonSerializerContext ResolveOllamaSharpJsonContext()
    {
        // Prefer Type.GetType (assembly-qualified) over Assembly.GetType for the trimmer.
        Type? contextType = Type.GetType(
            "OllamaSharp.Models.JsonSourceGenerationContext, OllamaSharp",
            throwOnError: false);
        PropertyInfo? defaultProperty = contextType?.GetProperty(
            "Default",
            BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static);
        if (defaultProperty?.GetValue(null) is JsonSerializerContext context)
        {
            return context;
        }

        // Fallback: incomplete public mirror (missing internal OllamaFunctionResultContent).
        return OllamaSharpAotJsonContext.Default;
    }

    private static string EnsureTrailingSlash(string baseUrl)
    {
        string trimmed = baseUrl.TrimEnd('/');
        return trimmed + "/";
    }

    private static bool IsKnownThinkingFamily(string? family, string modelName)
    {
        // Conservative: only flag well-known reasoning model families.
        // Does not hardcode specific model IDs — uses family metadata from Ollama.
        string[] thinkingFamilies = ["deepseek-r1", "deepseek", "qwq", "qwen3", "gemma", "phi4", "openthinker", "nemotron"];
        if (family is not null)
        {
            foreach (string f in thinkingFamilies)
                if (family.Contains(f, StringComparison.OrdinalIgnoreCase))
                    return true;
        }

        // Fallback: model name contains reasoning-indicative suffixes
        foreach (string f in thinkingFamilies)
            if (modelName.Contains(f, StringComparison.OrdinalIgnoreCase))
                return true;

        return false;
    }
}
