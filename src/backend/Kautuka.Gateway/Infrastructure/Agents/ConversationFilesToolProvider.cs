using System.Text.Json.Nodes;

using Kautuka.Gateway.Domain.Assets;
using Kautuka.Gateway.Domain.Execution;

using Microsoft.Extensions.AI;

namespace Kautuka.Gateway.Infrastructure.Agents;

internal sealed class ConversationFilesToolProvider(ConversationAssetStore assets) : IAgentToolSurfaceContributor
{
    private const string toolName = "list_conversation_files";
    private const int pageSize = 20;

    public string SurfaceSource => "conversation";

    public async ValueTask<IReadOnlyList<AIFunction>> HydrateAsync(AgentToolContext context,
        IReadOnlyList<AgentToolSurfaceEntry> entries, CancellationToken ct)
    {
        if (!entries.Any(entry => entry.Source == SurfaceSource && entry.Name == toolName)) return [];
        return [.. await BuildToolsAsync(context, ct).ConfigureAwait(false)];
    }

    public ValueTask<IEnumerable<AIFunction>> BuildToolsAsync(AgentToolContext context, CancellationToken ct)
    {
        AIFunction list = AIFunctionFactory.Create((int offset = 0) =>
        {
            if (string.IsNullOrWhiteSpace(context.UserId) || string.IsNullOrWhiteSpace(context.SessionId)
                || offset < 0 || offset > int.MaxValue - pageSize)
                return new JsonObject { ["error"] = "Conversation or offset unavailable." };

            var names = assets.ListConversationFiles(context.SessionId, context.AgentId, context.UserId, offset, pageSize + 1);
            JsonArray files = [];
            foreach (string name in names.Take(pageSize)) files.Add(name);
            JsonObject result = new() { ["files"] = files };
            if (names.Count > pageSize) result["nextOffset"] = offset + pageSize;
            return result;
        }, toolName, "List exact filenames in this conversation, newest first. Listing does not grant connector access. Use before editing if the name is uncertain. Pass nextOffset as offset for more.");
        return ValueTask.FromResult<IEnumerable<AIFunction>>([list]);
    }
}
