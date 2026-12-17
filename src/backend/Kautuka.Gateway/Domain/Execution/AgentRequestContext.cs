using Microsoft.Extensions.AI;

namespace Kautuka.Gateway.Domain.Execution;

internal sealed record AgentRequestContext(
    AgentRequestTraceContext? Trace = null,
    string? RunId = null,
    string? UserMessageId = null,
    bool EarlyLifecycleEventsPublished = false,
    ChatMessage? PreparedUserMessage = null,
    string? CompactionNotice = null,
    bool? CaptureMessageContent = null,
    // Set only by authenticated ChannelHost ingress, including durable queued turns.
    // This is never read from the request JSON.
    ChannelExecutionContext? Channel = null);

internal sealed record ChannelExecutionContext(string ProviderKey, string DisplayName)
{
    public string Originator => "channel:" + (string.IsNullOrWhiteSpace(DisplayName) ? "Channel" : DisplayName);
}

internal sealed record AgentRequestTraceContext(
    string TraceParent,
    string? TraceState,
    string TraceId,
    string ParentSpanId);
