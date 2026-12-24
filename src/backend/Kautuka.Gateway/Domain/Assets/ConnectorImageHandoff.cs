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
            Pictures.TryAdd(result.Result is JsonObject payload ? payload : result, picture);
        }
    }

    internal static async Task<string> ReadAsync(JsonObject result, Stream file, string name, CancellationToken ct)
    {
        if (file.Length is < 4 or > 4 * 1024 * 1024)
            return "Image unavailable. Use a PNG or JPEG up to 4 MiB.";
        byte[] bytes = new byte[file.Length];
        await file.ReadExactlyAsync(bytes, ct).ConfigureAwait(false);
        string? mime = bytes.AsSpan().StartsWith((ReadOnlySpan<byte>)[255, 216, 255]) ? "image/jpeg"
            : bytes.AsSpan().StartsWith((ReadOnlySpan<byte>)[137, 80, 78, 71, 13, 10, 26, 10]) ? "image/png" : null;
        if (mime is null) return "Image unavailable. Use PNG or JPEG.";
        Put(result, new DataContent(bytes, mime) { Name = name });
        return $"Image {mime}, {bytes.Length} bytes. Visual content requires a vision model.";
    }

    internal static void Put(JsonObject payload, DataContent image) => Pictures.TryAdd(payload, image);

    internal static bool TryTake(object key, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out DataContent? image)
        => Pictures.TryGetValue(key, out image) && Pictures.Remove(key);
}
