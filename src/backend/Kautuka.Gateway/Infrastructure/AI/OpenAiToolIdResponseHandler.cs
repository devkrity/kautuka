using System.IO.Pipelines;
using System.Net;
using System.Net.ServerSentEvents;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Kautuka.Gateway.Infrastructure.AI;

/// <summary>Passes omitted IDs to MEAI as blanks, which its tool content can represent.</summary>
internal sealed class OpenAiToolIdResponseHandler(HttpMessageHandler inner) : DelegatingHandler(inner)
{
    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
    {
        HttpResponseMessage response = await base.SendAsync(request, cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            return response;
        }

        HttpContent content = response.Content;
        try
        {
            switch (content.Headers.ContentType?.MediaType)
            {
                case "text/event-stream":
                    response.Content = new ToolIdStreamContent(content, cancellationToken);
                    break;
                case "application/json":
                    string body = await content.ReadAsStringAsync(cancellationToken).ConfigureAwait(false);
                    if (ReadToolCallEnvelope(body)?["choices"] is JsonArray choices)
                    {
                        bool changed = false;
                        foreach (JsonObject call in choices.OfType<JsonObject>()
                            .SelectMany(static choice => ReadCalls(choice, "message")))
                        {
                            if (call["id"] is null)
                            {
                                call["id"] = string.Empty;
                                changed = true;
                            }
                        }
                        if (changed)
                        {
                            response.Content = new StringContent(choices.Root.ToJsonString(), Encoding.UTF8, "application/json");
                            content.Dispose();
                        }
                    }
                    break;
            }
            return response;
        }
        catch
        {
            response.Dispose();
            throw;
        }
    }

    private static IEnumerable<JsonObject> ReadCalls(JsonObject choice, string message)
        => choice[message] is JsonObject item && item["tool_calls"] is JsonArray calls
            ? calls.OfType<JsonObject>()
            : [];

    private static JsonObject? ReadToolCallEnvelope(string data)
    {
        if (!data.Contains("\"tool_calls\"", StringComparison.Ordinal))
        {
            return null;
        }
        try
        {
            return JsonNode.Parse(data) as JsonObject;
        }
        catch (JsonException)
        {
            return null; // Leave malformed protocol responses to the SDK.
        }
    }

    private static async IAsyncEnumerable<SseItem<string>> AddMissingIdsAsync(
        Stream source, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var missing = new HashSet<int>();
        var known = new HashSet<int>();
        JsonObject? envelope = null;
        await foreach (var item in SseParser.Create(source).EnumerateAsync(cancellationToken).ConfigureAwait(false))
        {
            if (item.Data == "[DONE]")
            {
                if (MakeIdUpdate() is { } update)
                {
                    yield return update;
                }
                yield return item;
                yield break;
            }

            SseItem<string> output = item;
            if (ReadToolCallEnvelope(item.Data) is { } root && root["choices"] is JsonArray { Count: > 0 } choices
                && choices[0] is JsonObject choice)
            {
                // MEAI's chat adapter consumes the first choice.
                envelope = root;
                bool changed = false;
                foreach (JsonObject call in ReadCalls(choice, "delta"))
                {
                    if (call["index"] is not JsonValue indexValue || !indexValue.TryGetValue(out int index))
                    {
                        continue;
                    }
                    if (call["id"] is JsonValue id && id.TryGetValue(out string? value) && string.IsNullOrWhiteSpace(value))
                    {
                        changed |= call.Remove("id");
                    }
                    if (call["id"] is not null)
                    {
                        known.Add(index);
                        missing.Remove(index);
                    }
                    else if (!known.Contains(index))
                    {
                        missing.Add(index);
                    }
                }
                if (changed)
                {
                    output = new SseItem<string>(root.ToJsonString(), item.EventType)
                    {
                        EventId = item.EventId,
                        ReconnectionInterval = item.ReconnectionInterval,
                    };
                }
            }
            yield return output;
        }
        if (MakeIdUpdate() is { } finalUpdate)
        {
            yield return finalUpdate;
        }

        // The SDK accumulates tool updates by index and keeps the first non-null ID. Wait until the
        // stream ends so a real ID arriving in a later update is never masked by the placeholder.
        SseItem<string>? MakeIdUpdate()
        {
            if (missing.Count == 0 || envelope is null)
            {
                return null;
            }
            var toolCalls = new JsonArray();
            foreach (int index in missing)
            {
                toolCalls.Add((JsonNode)new JsonObject { ["index"] = index, ["id"] = string.Empty });
            }
            var update = new JsonObject
            {
                ["id"] = envelope["id"]?.DeepClone(),
                ["object"] = envelope["object"]?.DeepClone(),
                ["created"] = envelope["created"]?.DeepClone(),
                ["model"] = envelope["model"]?.DeepClone(),
                ["choices"] = new JsonArray(new JsonObject
                {
                    ["index"] = 0,
                    ["delta"] = new JsonObject { ["tool_calls"] = toolCalls },
                }),
            };
            return new SseItem<string>(update.ToJsonString());
        }
    }

    private sealed class ToolIdStreamContent : HttpContent
    {
        private readonly HttpContent source;
        private readonly CancellationToken requestCancellation;

        public ToolIdStreamContent(HttpContent source, CancellationToken requestCancellation)
        {
            this.source = source;
            this.requestCancellation = requestCancellation;
            foreach (var header in source.Headers)
            {
                if (!header.Key.Equals("Content-Length", StringComparison.OrdinalIgnoreCase))
                {
                    Headers.TryAddWithoutValidation(header.Key, header.Value);
                }
            }
        }

        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }

        protected override Task<Stream> CreateContentReadStreamAsync()
            => CreateContentReadStreamAsync(requestCancellation);

        protected override Task<Stream> CreateContentReadStreamAsync(CancellationToken cancellationToken)
        {
            var pipe = new Pipe();
            _ = WritePipeAsync(pipe.Writer, cancellationToken);
            return Task.FromResult(pipe.Reader.AsStream());
        }

        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context)
            => SerializeToStreamAsync(stream, context, requestCancellation);

        protected override async Task SerializeToStreamAsync(Stream stream, TransportContext? context, CancellationToken cancellationToken)
        {
            Stream input = await source.ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            await SseFormatter.WriteAsync(AddMissingIdsAsync(input, cancellationToken), stream, cancellationToken).ConfigureAwait(false);
        }

        [System.Diagnostics.CodeAnalysis.SuppressMessage("Design", "CA1031:Do not catch general exception types",
            Justification = "The pipe forwards any writer failure to its reader.")]
        private async Task WritePipeAsync(PipeWriter writer, CancellationToken cancellationToken)
        {
            Exception? failure = null;
            try
            {
                using var linked = CancellationTokenSource.CreateLinkedTokenSource(requestCancellation, cancellationToken);
                using Stream output = writer.AsStream(leaveOpen: true);
                await SerializeToStreamAsync(output, null, linked.Token).ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                failure = ex;
            }
            finally
            {
                await writer.CompleteAsync(failure).ConfigureAwait(false);
            }
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                source.Dispose();
            }
            base.Dispose(disposing);
        }
    }
}
