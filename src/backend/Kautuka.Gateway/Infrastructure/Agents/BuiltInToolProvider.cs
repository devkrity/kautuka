using System.Text.Json.Nodes;

using Kautuka.Gateway.Domain.Assets;
using Kautuka.Gateway.Domain.Execution;

using Microsoft.Extensions.AI;

namespace Kautuka.Gateway.Infrastructure.Agents;

internal sealed class BuiltInToolProvider(ConversationAssetStore assets, IPlatformConfigurationProvider configuration,
    IConversationAssetIngestionService ingestion) : IAgentToolSurfaceContributor
{
    internal const string Group = "@built-in";
    internal const string Send = "send_file_to_chat";
    internal const string ListFiles = "list_conversation_files";
    internal const string ReadFile = "read_file";
    private const int pageSize = 20;

    internal static readonly IReadOnlyList<BuiltInToolInfo> Catalog =
    [
        new(ListFiles, "List conversation files", "Find attachments already shared in this chat."),
        new(ReadFile, "Read file", "Send text or an image from a file to the model without sharing it in chat."),
        new(Send, "Send files to chat", "Link a working file in chat. Linked channels receive the file when sent."),
    ];

    public string SurfaceSource => "conversation";

    public async ValueTask<IReadOnlyList<AIFunction>> HydrateAsync(AgentToolContext context,
        IReadOnlyList<AgentToolSurfaceEntry> entries, CancellationToken ct)
    {
        var tools = await BuildToolsAsync(context, ct).ConfigureAwait(false);
        return [.. tools.Where(tool => entries.Any(entry => entry.Source == SurfaceSource && entry.Name == tool.Name))];
    }

    private bool CanUse(AgentToolContext context, string name)
    {
        var current = configuration.GetCurrent().Agents.FirstOrDefault(agent => agent.Id == context.AgentId);
        return current is { Enabled: true }
            && GatewayOwnershipAccess.CallerCanUse(context.UserId, current.Scope, current.OwnerUserId)
            && Allowed(current.ApprovalPolicy, context.AgentDefinition.ApprovalPolicy, name);
    }

    internal static bool CanReadWithoutPrompt(ApprovalPolicy current, ApprovalPolicy pinned)
        => ToolExecutionPolicyService.EvaluateMcpToolApprovalCore(current, Group, ReadFile) is { Include: true, RequiresApproval: false }
            && ToolExecutionPolicyService.EvaluateMcpToolApprovalCore(pinned, Group, ReadFile) is { Include: true, RequiresApproval: false };

    internal static bool Allowed(ApprovalPolicy current, ApprovalPolicy pinned, string name)
    {
        var live = ToolExecutionPolicyService.EvaluateMcpToolApprovalCore(current, Group, name);
        var original = ToolExecutionPolicyService.EvaluateMcpToolApprovalCore(pinned, Group, name);
        return live.Include && original.Include && (!live.RequiresApproval || original.RequiresApproval);
    }

    public ValueTask<IEnumerable<AIFunction>> BuildToolsAsync(AgentToolContext context, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(context.UserId) || string.IsNullOrWhiteSpace(context.SessionId))
            return ValueTask.FromResult<IEnumerable<AIFunction>>([]);

        AIFunction list = AIFunctionFactory.Create((int offset = 0) =>
        {
            if (!CanUse(context, ListFiles) || offset < 0 || offset > int.MaxValue - pageSize)
                return new JsonObject { ["error"] = "Conversation or offset unavailable." };

            var names = assets.ListConversationFiles(context.SessionId, context.AgentId, context.UserId, offset, pageSize + 1);
            JsonArray files = [];
            foreach (string name in names.Take(pageSize)) files.Add((JsonNode?)name);
            JsonObject result = new() { ["files"] = files };
            if (names.Count > pageSize) result["nextOffset"] = offset + pageSize;
            return result;
        }, ListFiles, "List exact filenames in this conversation, newest first. Listing does not grant connector access. Use before editing if the name is uncertain. Pass nextOffset as offset for more.");
        AIFunction send = AIFunctionFactory.Create(async (string filename, CancellationToken cancellationToken) =>
        {
            if (!CanUse(context, Send))
                throw new InvalidOperationException("Sending files is disabled for this agent.");
            var asset = await assets.SendWorkingFileAsync(context.SessionId, context.AgentId, context.UserId,
                filename, cancellationToken).ConfigureAwait(false);
            return new JsonObject { ["sent"] = asset.FileName, ["assetId"] = asset.Id };
        }, Send, "Link an existing working file in chat. The link follows changes. Linked channels receive the file when sent. Use the exact filename returned by the tool that saved it. Saving a file alone does not send it.");

        AIFunction readFile = AIFunctionFactory.Create(async (string filename, CancellationToken cancellationToken) =>
        {
            if (!CanUse(context, ReadFile))
                throw new InvalidOperationException("Reading files is disabled for this agent.");
            return await assets.ReadFileAsync(context.SessionId, context.AgentId, context.UserId,
                filename, ingestion, cancellationToken).ConfigureAwait(false);
        }, ReadFile, "Read a text file, document or image (PNG/JPEG up to 4 MiB) for the model. Use an exact working filename or attachments/<filename> for a file shared in this conversation. This does not publish a file.");

        AIFunction[] tools = [list, send, readFile];
        return ValueTask.FromResult(McpAgentToolProvider.ApplyApprovalPolicy(
            [(Group, tools)], context.AgentDefinition.ApprovalPolicy));
    }
}
