using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;

using Microsoft.Extensions.AI;

namespace Kautuka.Gateway.Infrastructure.AI;

/// <summary>Keep binary connector output out of JSON, journals and replay. The result object
/// owns the handoff, so even identical call IDs across concurrent runs cannot share images.</summary>
internal sealed class ConnectorImageChatClient(IChatClient inner, bool acceptsImages) : DelegatingChatClient(inner)
{
    private static readonly ConditionalWeakTable<JsonObject, DataContent> Pictures = new();

    internal static JsonNode? Extract(JsonNode? node)
    {
        if (node is not JsonObject payload || payload["content"] is not JsonArray blocks)
            return node;

        foreach (JsonObject block in blocks.OfType<JsonObject>().ToArray())
        {
            if (block["type"]?.ToString() != "image") continue;
            blocks.Remove(block);
            if (Pictures.TryGetValue(payload, out _) ||
                block["data_base64"] is not JsonValue value || !value.TryGetValue(out string? encoded)
                || encoded is null or { Length: > 327680 }) continue;

            string? mime = block["mime_type"]?.ToString();
            if (mime is not ("image/jpeg" or "image/png")) continue;
            byte[] buffer = new byte[encoded.Length / 4 * 3];
            if (!Convert.TryFromBase64String(encoded, buffer, out int size) || size is < 8 or > 245760) continue;
            if (mime == "image/jpeg" ? !buffer.AsSpan().StartsWith((ReadOnlySpan<byte>)[255, 216, 255])
                : !buffer.AsSpan().StartsWith((ReadOnlySpan<byte>)[137, 80, 78, 71, 13, 10, 26, 10])) continue;
            Pictures.Add(payload, new DataContent(buffer.AsMemory(0, size), mime));
        }
        return node;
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
            if (result.Result is JsonObject payload && Pictures.TryGetValue(payload, out DataContent? picture)
                && Pictures.Remove(payload) && enabled && pictures.Count < 4)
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
