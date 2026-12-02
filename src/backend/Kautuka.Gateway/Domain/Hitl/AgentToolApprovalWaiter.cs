using System.Collections.Concurrent;

using Kautuka.Gateway.Domain.Runtime;
using Kautuka.Gateway.Domain.Stores;

using Mediator;

namespace Kautuka.Gateway.Domain.Hitl;

internal interface IAgentToolApprovalWaiter
{
    bool IsWaiting(string requestId);

    ValueTask<HitlApprovalResolved> WaitAsync(string requestId, CancellationToken cancellationToken);

    ValueTask<HitlApprovalResolved> WaitForPackAsync(string requestId, IReadOnlyList<string> requestIds, CancellationToken cancellationToken)
        => WaitAsync(requestId, cancellationToken);
}

internal sealed class AgentToolApprovalWaiter(
    IGatewayApprovalStore approvalStore,
    IApprovalResolutionEventStore? resolutionEventStore = null) : IAgentToolApprovalWaiter, INotificationHandler<HitlApprovalResolved>
{
    private readonly ConcurrentDictionary<string, PendingApproval> pending = new(StringComparer.Ordinal);

    public bool IsWaiting(string requestId)
        => !string.IsNullOrWhiteSpace(requestId) && pending.ContainsKey(requestId);

    public ValueTask<HitlApprovalResolved> WaitAsync(string requestId, CancellationToken cancellationToken)
        => WaitForPackAsync(requestId, [requestId], cancellationToken);

    public async ValueTask<HitlApprovalResolved> WaitForPackAsync(
        string requestId, IReadOnlyList<string> requestIds, CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(requestId);
        var completion = new PendingApproval(requestId, requestIds);
        var registered = new List<string>(requestIds.Count);
        try
        {
            foreach (string id in requestIds)
            {
                if (!pending.TryAdd(id, completion))
                {
                    throw new InvalidOperationException($"An agent-tool approval waiter already exists for request '{id}'.");
                }
                registered.Add(id);
            }

            if (completion.RequestIds.Count > 1 && resolutionEventStore is not null)
            {
                // Publication can be retried by another process after the original decision notification.
                using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(250));
                do
                {
                    if (resolutionEventStore.IsResolutionEventPublished(completion.HeadId)
                        && ReadSettledPack(completion) is { } published)
                    {
                        return published;
                    }
                }
                while (await timer.WaitForNextTickAsync(cancellationToken).ConfigureAwait(false));
                throw new OperationCanceledException(cancellationToken);
            }

            if (ReadSettledPack(completion) is { } settled)
            {
                return settled;
            }
            return await completion.Result.Task.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            foreach (string id in registered)
            {
                pending.TryRemove(id, out _);
            }
        }
    }

    public ValueTask Handle(HitlApprovalResolved notification, CancellationToken cancellationToken)
    {
        if (pending.TryGetValue(notification.RequestId, out PendingApproval? completion)
            && (completion.RequestIds.Count <= 1 || resolutionEventStore is null))
        {
            HitlApprovalResolved? result = notification.StopRun || completion.RequestIds.Count == 1
                ? notification
                : ReadSettledPack(completion);
            if (result is not null)
            {
                completion.Result.TrySetResult(result);
            }
        }

        return ValueTask.CompletedTask;
    }

    private HitlApprovalResolved? ReadSettledPack(PendingApproval completion)
    {
        GatewayToolApprovalRequest? head = null;
        bool complete = true;
        foreach (string id in completion.RequestIds)
        {
            GatewayToolApprovalRequest? row = approvalStore.GetById(id);
            if (row?.Decision is not { Length: > 0 })
            {
                complete = false;
                continue;
            }

            if (IsStop(row))
            {
                return ToResolution(row);
            }

            if (id == completion.HeadId)
            {
                head = row;
            }
        }

        return complete && head is not null ? ToResolution(head) : null;
    }

    private static bool IsStop(GatewayToolApprovalRequest request)
        => string.Equals(request.Decision, "stopped", StringComparison.OrdinalIgnoreCase)
            || string.Equals(request.Reason, HitlExpiryReasons.Abort, StringComparison.Ordinal)
            || string.Equals(request.Reason, "stopped", StringComparison.OrdinalIgnoreCase);

    private static HitlApprovalResolved ToResolution(GatewayToolApprovalRequest request)
        => new(
            request.Id,
            string.Equals(request.Decision, "approved", StringComparison.OrdinalIgnoreCase),
            request.Reason,
            request.DecidedBy,
            string.Equals(request.Decision, "expired", StringComparison.OrdinalIgnoreCase)
                ? HitlResolutionSource.SystemTimeout
                : HitlResolutionSource.ApprovalApi,
            request.SessionId,
            string.IsNullOrWhiteSpace(request.AgentId) ? null : "agent",
            request.AgentId,
            request.UserId,
            StopRun: IsStop(request));

    private sealed record PendingApproval(string HeadId, IReadOnlyList<string> RequestIds)
    {
        public TaskCompletionSource<HitlApprovalResolved> Result { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
    }
}
