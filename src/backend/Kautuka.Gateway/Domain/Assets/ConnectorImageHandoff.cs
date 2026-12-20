using System.Runtime.CompilerServices;
using System.Text.Json.Nodes;

using Microsoft.Extensions.AI;
using Microsoft.Extensions.Caching.Memory;

namespace Kautuka.Gateway.Domain.Assets;

internal static class ConnectorImageHandoff
{
    private static readonly ConditionalWeakTable<object, DataContent> Pictures = new();
    private static readonly MemoryCache Approvals = new(new MemoryCacheOptions { SizeLimit = 8 * 1024 * 1024 });

    private static readonly Lock ApprovalGate = new();

    // Approval execution serializes JSON before a continuation rebuilds its messages.
    // Keep only the image in memory, keyed by the server-issued approval and owner.
    internal static void HoldForApproval(JsonObject payload, string sessionId, string? userId, string requestId)
    {
        if (!Pictures.TryGetValue(payload, out DataContent? picture) || !Pictures.Remove(payload)) return;
        Approvals.Set((sessionId, userId, requestId), picture, new MemoryCacheEntryOptions
        {
            Size = Math.Max(1024, picture.Data.Length),
            AbsoluteExpirationRelativeToNow = TimeSpan.FromMinutes(5),
        });
    }

    internal static void RestoreApproval(FunctionResultContent result, string sessionId, string? userId, string requestId)
    {
        var key = (sessionId, userId, requestId);
        lock (ApprovalGate)
        {
            if (!Approvals.TryGetValue(key, out DataContent? picture) || picture is null) return;
            Approvals.Remove(key);
            Pictures.Add(result, picture);
        }
    }

    internal static void Put(JsonObject payload, DataContent image) => Pictures.TryAdd(payload, image);

    internal static bool TryTake(object key, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out DataContent? image)
        => Pictures.TryGetValue(key, out image) && Pictures.Remove(key);
}
