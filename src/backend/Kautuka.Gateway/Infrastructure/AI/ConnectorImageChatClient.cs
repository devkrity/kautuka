using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;

using Kautuka.Gateway.Domain.Assets;

using Microsoft.Extensions.AI;

namespace Kautuka.Gateway.Infrastructure.AI;

/// <summary>Keep binary connector output out of JSON, journals and replay. The result object
/// owns the handoff, so even identical call IDs across concurrent runs cannot share images.</summary>
internal sealed class ConnectorImageChatClient(IChatClient inner, Func<CancellationToken, ValueTask<bool>> supportsImages) : DelegatingChatClient(inner)
{
    private bool? acceptsImages;

    internal static JsonNode? Extract(JsonNode? node)
    {
        if (node is not JsonObject payload || payload["content"] is not JsonArray blocks)
            return node;

        bool taken = false;
        foreach (JsonObject block in blocks.OfType<JsonObject>().ToArray())
        {
            if (block["type"]?.ToString() != "image") continue;
            blocks.Remove(block);
            if (taken ||
                block["data_base64"] is not JsonValue value || !value.TryGetValue(out string? encoded)
                || encoded is null or { Length: > 327680 }) continue;

            string? mime = block["mime_type"]?.ToString();
            if (mime is not ("image/jpeg" or "image/png")) continue;
            byte[] buffer = new byte[encoded.Length / 4 * 3];
            if (!Convert.TryFromBase64String(encoded, buffer, out int size) || size is < 8 or > 245760) continue;
            taken = AttachImage(payload, mime, buffer.AsMemory(0, size));
        }
        return node;
    }

    internal static bool AttachImage(JsonObject payload, string? mime, ReadOnlyMemory<byte> bytes)
    {
        if (bytes.Length is < 8 or > 245760 || mime is not ("image/jpeg" or "image/png")) return false;
        if (mime == "image/jpeg" ? !bytes.Span.StartsWith((ReadOnlySpan<byte>)[255, 216, 255])
            : !bytes.Span.StartsWith((ReadOnlySpan<byte>)[137, 80, 78, 71, 13, 10, 26, 10])) return false;
        ConnectorImageHandoff.Put(payload, new DataContent(bytes, mime));
        return true;
    }

    public override async Task<ChatResponse> GetResponseAsync(
        IEnumerable<ChatMessage> chatMessages,
        ChatOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        var messages = await PrepareAsync(chatMessages, cancellationToken).ConfigureAwait(false);
        return await base.GetResponseAsync(messages, options, cancellationToken).ConfigureAwait(false);
    }

    public override async IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
        IEnumerable<ChatMessage> chatMessages,
        ChatOptions? options = null,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        var messages = await PrepareAsync(chatMessages, cancellationToken).ConfigureAwait(false);
        await foreach (var update in base.GetStreamingResponseAsync(messages, options, cancellationToken).ConfigureAwait(false))
            yield return update;
    }

    private async ValueTask<List<ChatMessage>> PrepareAsync(IEnumerable<ChatMessage> messages, CancellationToken ct)
    {
        var source = messages as IReadOnlyCollection<ChatMessage> ?? messages.ToList();
        int count = source.Count;
        var list = Attach(source, acceptsImages != false);
        // Resolve once per runtime, only when there is an actual image to forward.
        if (list.Count > count && !(acceptsImages ??= await supportsImages(ct).ConfigureAwait(false)))
            list.RemoveAt(count);
        return list;
    }

    internal static List<ChatMessage> Attach(IEnumerable<ChatMessage> messages, bool enabled)
    {
        var list = messages.ToList();
        List<AIContent> pictures = [];
        foreach (FunctionResultContent result in list.SelectMany(m => m.Contents).OfType<FunctionResultContent>())
        {
            object key = result.Result is JsonObject payload ? payload : result;
            if (ConnectorImageHandoff.TryTake(key, out DataContent? picture) && pictures.Count < 4)
            {
                pictures.Add(picture);
            }
        }

        if (enabled && pictures.Count > 0)
            list.Add(new ChatMessage(ChatRole.User, pictures));
        return list;
    }
}
