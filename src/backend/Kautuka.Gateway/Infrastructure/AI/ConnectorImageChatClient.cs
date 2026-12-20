using System.Text.Json.Nodes;

using Kautuka.Gateway.Domain.Assets;

using Microsoft.Extensions.AI;

namespace Kautuka.Gateway.Infrastructure.AI;

/// <summary>Keep binary connector output out of JSON, journals and replay. The result object
/// owns the handoff, so even identical call IDs across concurrent runs cannot share images.</summary>
internal sealed class ConnectorImageChatClient(IChatClient inner, bool acceptsImages) : DelegatingChatClient(inner)
{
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

    public override Task<ChatResponse> GetResponseAsync(
        IEnumerable<ChatMessage> chatMessages,
        ChatOptions? options = null,
        CancellationToken cancellationToken = default)
        => base.GetResponseAsync(Attach(chatMessages, acceptsImages), options, cancellationToken);

    public override IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(
        IEnumerable<ChatMessage> chatMessages,
        ChatOptions? options = null,
        CancellationToken cancellationToken = default)
        => base.GetStreamingResponseAsync(Attach(chatMessages, acceptsImages), options, cancellationToken);

    internal static List<ChatMessage> Attach(IEnumerable<ChatMessage> messages, bool enabled)
    {
        List<ChatMessage> list = messages.ToList();
        List<AIContent> pictures = [];
        foreach (FunctionResultContent result in list.SelectMany(m => m.Contents).OfType<FunctionResultContent>())
        {
            object key = result.Result is JsonObject payload ? payload : result;
            if (ConnectorImageHandoff.TryTake(key, out DataContent? picture) && enabled && pictures.Count < 4)
            {
                pictures.Add(picture);
            }
        }

        if (pictures.Count > 0)
        {
            list.Add(new ChatMessage(ChatRole.User, pictures));
        }

        return list;
    }
}
