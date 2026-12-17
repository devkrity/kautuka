using Grpc.Core;

using Kautuka.Protos;

namespace Kautuka.ChannelHost.Grpc;

internal sealed partial class ChannelHostGrpcService
{
    public override async Task<ManageAttachmentPairingResponse> ManageAttachmentPairing(ManageAttachmentPairingRequest request, ServerCallContext context)
    {
        ChannelAuthorizationResult authorization = authorizer.Authorize(request, request.Context, nameof(ManageAttachmentPairing), ChannelRequestAuthorizer.Write, context);
        if (request.Action is not ("start" or "status" or "test"))
            throw new RpcException(new Status(StatusCode.InvalidArgument, "pairing_action_invalid"));
        if (attachmentStore.GetAttachmentSummary(request.AttachmentId) is null)
        {
            return new ManageAttachmentPairingResponse();
        }
        RequireAttachmentScope(authorization, request.Context, nameof(ManageAttachmentPairing), request.AttachmentId);
        if (attachmentStore.GetAttachmentSummary(request.AttachmentId)?.Status != AttachmentStatus.Active)
            return new ManageAttachmentPairingResponse();
        using IDisposable lease = resourceGovernor.AcquireRegistrationOperation(request.AttachmentId, nameof(ManageAttachmentPairing), limit: 1);
        IChannelAdapter adapter = ResolveAdapterForAttachment(request.AttachmentId);
        if (request.Action == "status")
            return await adapter.ManagePairingAsync(request, context.CancellationToken).ConfigureAwait(false);
        authorization = authorizer.BeginOperation(nameof(ManageAttachmentPairing), authorization);
        if (authorization.IsIdempotentRetry)
        {
            if (authorizer.TryGetCachedResponse(nameof(ManageAttachmentPairing), authorization, out byte[] cached))
                return ManageAttachmentPairingResponse.Parser.ParseFrom(cached);
            throw OperationPending(authorization);
        }
        if (request.Action == "test") authorizer.MarkEffectStarted(nameof(ManageAttachmentPairing), authorization);
        ManageAttachmentPairingResponse response = await adapter.ManagePairingAsync(request, context.CancellationToken).ConfigureAwait(false);
        authorizer.StoreResponse(nameof(ManageAttachmentPairing), authorization, response);
        return response;
    }
}
