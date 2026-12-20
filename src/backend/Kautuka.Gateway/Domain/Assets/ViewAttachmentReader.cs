using System.Text.Json.Nodes;

using Kautuka.ChannelContracts.Assets;
using Kautuka.Gateway.Domain.AgentFiles;

namespace Kautuka.Gateway.Domain.Assets;

/// <summary>
/// Reads one saved view file through the same document ingestion used for an uploaded file.
/// The tool text is that result. The view file stays the file the owner opens.
/// </summary>
internal static class ViewAttachmentReader
{
    public static async Task ApplyAsync(
        string toolName,
        JsonObject payload,
        string? hostDirectory,
        string sessionId,
        IConversationAssetIngestionService ingestion,
        bool documentParsingEnabled,
        CancellationToken cancellationToken)
    {
        if (!IsMailAttachmentRead(toolName) || string.IsNullOrWhiteSpace(hostDirectory)
            || payload["structured_content"]?["view"]?["blocks"] is not JsonArray blocks)
            return;

        string? relativePath = null;
        string name = "attachment";
        string mediaType = "application/octet-stream";
        foreach (JsonNode? node in blocks)
        {
            if (node is not JsonObject block
                || !string.Equals(ReadString(block, "type"), "file", StringComparison.Ordinal)
                || string.Equals(ReadString(block, "role"), "source", StringComparison.Ordinal))
            {
                continue;
            }

            string? path = ReadString(block, "path");
            if (string.IsNullOrEmpty(path) || !path.StartsWith("view-files/", StringComparison.Ordinal))
            {
                continue;
            }

            relativePath = path;
            name = ReadString(block, "name") ?? name;
            mediaType = ReadString(block, "mediaType") ?? mediaType;
            break;
        }

        if (relativePath is null || !TryResolve(hostDirectory, relativePath, out string fullPath))
        {
            return;
        }

        using var file = WorkspaceFile.OpenRead(fullPath);
        string body = await ReadBodyAsync(
            file,
            name,
            mediaType,
            string.IsNullOrWhiteSpace(sessionId) ? "mail" : sessionId,
            ingestion,
            documentParsingEnabled,
            payload,
            cancellationToken).ConfigureAwait(false);
        SetText(payload, string.IsNullOrEmpty(body) ? $"[{name}]" : $"[{name}]\n{body}");
    }

    private static bool IsMailAttachmentRead(string toolName)
        => toolName is "mail_read_attachment" or "gmail_read_attachment";

    private static bool TryResolve(string hostDirectory, string relative, out string fullPath)
    {
        fullPath = string.Empty;
        if (!WorkspaceFile.TryResolveUnderRoot(hostDirectory, relative, out fullPath) || !File.Exists(fullPath))
        {
            return false;
        }

        return true;
    }

    internal static async Task<string> ReadBodyAsync(
        Stream file,
        string name,
        string mediaType,
        string sessionId,
        IConversationAssetIngestionService ingestion,
        bool documentParsingEnabled,
        JsonObject payload,
        CancellationToken cancellationToken)
    {
        switch (ingestion.ClassifyAttachment(name, mediaType))
        {
            case AttachmentCategory.DirectText:
                using (var reader = new StreamReader(file, leaveOpen: true))
                {
                    var chars = new char[32769];
                    int count = await reader.ReadBlockAsync(chars, cancellationToken).ConfigureAwait(false);
                    return Bounded(new string(chars, 0, count));
                }

            case AttachmentCategory.ParseRequiredDocument:
                if (!documentParsingEnabled)
                    return "Document parsing is turned off.";
                // File links are live. A revised file at the same name must not reuse a stale conversion.
                using (var snapshot = new MemoryStream())
                {
                    await file.CopyToAsync(snapshot, cancellationToken).ConfigureAwait(false);
                    string digest = Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(
                        snapshot.GetBuffer().AsSpan(0, checked((int)snapshot.Length))));
                    snapshot.Position = 0;
                    ParsedAsset parsed = await ingestion.IngestParseRequiredAsync(sessionId,
                        "file-" + digest + Path.GetExtension(name), name, snapshot, cancellationToken).ConfigureAwait(false);
                    return parsed.IsSuccessful && parsed.NormalizedMarkdown is not null
                        ? Bounded(parsed.NormalizedMarkdown)
                        : parsed.SummaryMessage ?? "Document parsing failed.";
                }

            case AttachmentCategory.DirectImage:
                return await ConnectorImageHandoff.ReadAsync(payload, file, name, cancellationToken).ConfigureAwait(false);

            default:
                return "This file is not text or a document. The owner can open it.";
        }
    }

    private static string Bounded(string text)
        => text.Length <= 32768 ? text : text[..32768] + "\n[Truncated after 32768 characters.]";

    private static string? ReadString(JsonObject block, string name)
        => block[name] is JsonValue value && value.TryGetValue<string>(out string? text) ? text : null;

    private static void SetText(JsonObject payload, string text)
    {
        if (payload["content"] is not JsonArray content)
        {
            payload["content"] = new JsonArray
            {
                (JsonNode)new JsonObject
                {
                    ["type"] = "text",
                    ["text"] = text,
                },
            };
            return;
        }

        foreach (JsonNode? node in content)
        {
            if (node is JsonObject item && item.ContainsKey("text"))
            {
                item["text"] = text;
                return;
            }
        }

        content.Insert(0, new JsonObject
        {
            ["type"] = "text",
            ["text"] = text,
        });
    }
}
