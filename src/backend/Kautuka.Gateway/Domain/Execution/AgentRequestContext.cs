using Microsoft.Extensions.AI;

namespace Kautuka.Gateway.Domain.Execution;

internal sealed record AgentRequestContext(
    AgentRequestTraceContext? Trace = null,
    string? RunId = null,
    string? UserMessageId = null,
    bool EarlyLifecycleEventsPublished = false,
    ChatMessage? PreparedUserMessage = null,
    string? CompactionNotice = null,
    bool? CaptureMessageContent = null);

internal sealed record AgentRequestTraceContext(
    string TraceParent,
    string? TraceState,
    string TraceId,
    string ParentSpanId);
