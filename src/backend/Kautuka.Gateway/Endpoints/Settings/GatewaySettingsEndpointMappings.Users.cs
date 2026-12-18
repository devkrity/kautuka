using System.Text.Json;
using System.Text.Json.Nodes;

using Grpc.Core;

using Kautuka.Gateway.Domain.Channels;
using Kautuka.Gateway.Domain.Stores;
using Kautuka.Gateway.Endpoints.Common;

namespace Kautuka.Gateway.Endpoints.Settings;

internal static partial class GatewaySettingsEndpointMappings
{
    private static IResult ChannelResult(HttpContext context, GatewayUserChannelsResponse response)
    {
        if (context.Features.Get<Hosting.RemoteConnection>() is null)
            return Results.Json(response, KautukaJsonContext.Default.GatewayUserChannelsResponse);

        JsonArray channels = [];
        foreach (var channel in response.Channels.Where(c => c.ProviderKey is "telegram" or "slack"))
        {
            channels.Add((JsonNode)MobileChannel(channel));
        }

        return Results.Json(new JsonObject
        {
            ["channels"] = channels,
            ["success"] = response.ChannelSetup?.Success ?? true,
        }, KautukaJsonContext.Default.JsonObject);
    }

    internal static JsonObject MobileChannel(GatewayUserChannelPayload channel)
        => new()
        {
            ["providerKey"] = channel.ProviderKey,
            ["registrationId"] = channel.RegistrationId,
            ["status"] = channel.Status,
            ["defaultTargetId"] = channel.DefaultTargetType == "agent" ? channel.DefaultTargetId : null,
            ["hitlTetherMode"] = channel.HitlTetherMode == "hitl" ? "hitl" : "mirror",
            ["botConfigured"] = channel.ConfiguredSecretFieldKeys.Contains("bot_token", StringComparer.Ordinal),
            ["appConfigured"] = channel.ProviderKey == "slack" && channel.ConfiguredSecretFieldKeys.Contains("app_token", StringComparer.Ordinal),
            ["paired"] = !string.IsNullOrWhiteSpace(channel.ExternalUserId)
                    || !string.IsNullOrWhiteSpace(channel.Settings["channel_device_id"]?.ToString()),
        };

    // No attachment selector means the authenticated account's chat registration.
    // Never accept a Slack identity or a generic credentials/settings dictionary.
    internal static bool IsAccountChannelUpdate(string channelType, JsonElement body)
    {
        if (channelType is not ("telegram" or "slack") || body.ValueKind != JsonValueKind.Object ||
            body.EnumerateObject().Count() != 4 ||
            !body.TryGetProperty("settings", out var settings) || settings.ValueKind != JsonValueKind.Object ||
            !body.TryGetProperty("hitlTetherMode", out var mode) || mode.ValueKind != JsonValueKind.String ||
            mode.GetString() is not ("mirror" or "hitl") ||
            !body.TryGetProperty("defaultTargetType", out var target) || !body.TryGetProperty("defaultTargetId", out var id))
            return false;
        if (target.ValueKind != JsonValueKind.Null || id.ValueKind != JsonValueKind.Null)
        {
            if (target.ValueKind != JsonValueKind.String || !target.ValueEquals("agent"u8) ||
                id.ValueKind != JsonValueKind.String || id.GetString() is not { Length: > 0 and <= 256 } agent ||
                agent.Any(char.IsWhiteSpace) || agent.Any(char.IsControl)) return false;
        }
        HashSet<string> seen = new(StringComparer.Ordinal);
        foreach (var entry in settings.EnumerateObject())
        {
            if (!seen.Add(entry.Name) || entry.Value.ValueKind != JsonValueKind.String ||
                entry.Value.GetString() is not { Length: > 0 and <= 2048 } value ||
                value.Any(char.IsWhiteSpace) || value.Any(char.IsControl)) return false;
            bool valid = (channelType, entry.Name) switch
            {
                ("telegram", "bot_token") => value.Contains(':', StringComparison.Ordinal),
                ("telegram", "channel_device_id") => value.Length <= 16 && value[0] != '0' && value.All(char.IsAsciiDigit),
                ("slack", "bot_token") => value.Length > 5 && value.StartsWith("xoxb-", StringComparison.Ordinal),
                ("slack", "app_token") => value.Length > 5 && value.StartsWith("xapp-", StringComparison.Ordinal),
                _ => false,
            };
            if (!valid) return false;
        }
        return true;
    }

    // Scoped edits may only set or clear the Telegram bot of an owned agent.
    // ChannelAttachmentRegistry verifies ownership and derives the address from the account.
    internal static bool IsAgentBotUpdate(string channelType, JsonElement body)
    {
        if (channelType != "telegram" || body.ValueKind != JsonValueKind.Object ||
            body.EnumerateObject().Count() != 4 ||
            !body.TryGetProperty("attachmentRole", out var role) || role.ValueKind != JsonValueKind.String || !role.ValueEquals("agent"u8) ||
            !body.TryGetProperty("attachmentSubject", out var subject) || subject.ValueKind != JsonValueKind.String ||
            string.IsNullOrWhiteSpace(subject.GetString()) ||
            !body.TryGetProperty("clear", out var clear) ||
            !body.TryGetProperty("settings", out var settings) || settings.ValueKind != JsonValueKind.Object)
        {
            return false;
        }

        if (clear.ValueKind == JsonValueKind.True) return !settings.EnumerateObject().Any();
        return clear.ValueKind == JsonValueKind.False && settings.EnumerateObject().Count() == 1 &&
            settings.TryGetProperty("bot_token", out var token) && token.ValueKind == JsonValueKind.String &&
            !string.IsNullOrWhiteSpace(token.GetString());
    }

    private static void MapUserSettingsEndpoints(WebApplication app)
    {
        app.MapGet("/api/settings/channels/{providerKey}/create-app", async (string providerKey,
            Infrastructure.Channels.IChannelHostGrpcService channelHost, IGatewayAuthGuard auth, HttpContext context, CancellationToken ct) =>
        {
            if (!auth.TryAuthorize(context, out GatewayUser? user) || user is null)
            {
                return Results.Json(new GatewayErrorResponse("Not authenticated."), KautukaJsonContext.Default.GatewayErrorResponse, statusCode: StatusCodes.Status401Unauthorized);
            }

            var catalog = await channelHost.ListProvidersAsync(new()
            {
                Context = ChannelAttachmentRegistry.BuildContext(user.Id, "channels.read"),
                SetupOwnerDisplayName = user.DisplayName ?? string.Empty,
            }, ct).ConfigureAwait(false);
            string? url = catalog.Providers.FirstOrDefault(p => p.ProviderKey.Equals(providerKey, StringComparison.OrdinalIgnoreCase))?.SetupUrl;
            return string.IsNullOrEmpty(url) ? Results.NotFound() : Results.Text(url, "text/plain");
        });

        app.MapPost("/api/settings/me/channels/{providerKey}/pairing", async (
            string providerKey,
            IChannelAttachmentRegistry attachments,
            IGatewayAuthGuard auth,
            HttpContext context,
            CancellationToken cancellationToken) =>
        {
            if (!auth.TryAuthorize(context, out GatewayUser? user) || user is null)
            {
                return Results.Json(new GatewayErrorResponse("Not authenticated."), KautukaJsonContext.Default.GatewayErrorResponse, statusCode: StatusCodes.Status401Unauthorized);
            }

            if (context.Features.Get<Hosting.RemoteConnection>() is not null && providerKey != "slack")
                return Results.NotFound();
            Kautuka.Protos.ManageAttachmentPairingResponse pairing = await attachments.ManageAttachmentPairingAsync(user.Id, providerKey, "start", cancellationToken).ConfigureAwait(false);
            if (context.Features.Get<Hosting.RemoteConnection>() is not null && pairing.Accepted &&
                (pairing.Code.Length != 6 || !pairing.Code.All(char.IsAsciiDigit))) return Results.Conflict();
            return !pairing.Accepted
                ? Results.Json(new GatewayErrorResponse("Connect this channel successfully before pairing your account."), KautukaJsonContext.Default.GatewayErrorResponse, statusCode: StatusCodes.Status409Conflict)
                : Results.Json(new System.Text.Json.Nodes.JsonObject { ["code"] = pairing.Code }, KautukaJsonContext.Default.JsonObject);
        });

        app.MapGet("/api/settings/me/channels/{providerKey}/pairing", async (
            string providerKey,
            IChannelAttachmentRegistry attachments,
            IGatewayAuthGuard auth,
            HttpContext context,
            CancellationToken cancellationToken) =>
        {
            if (!auth.TryAuthorize(context, out GatewayUser? user) || user is null)
            {
                return Results.Json(new GatewayErrorResponse("Not authenticated."), KautukaJsonContext.Default.GatewayErrorResponse, statusCode: StatusCodes.Status401Unauthorized);
            }

            Kautuka.Protos.ManageAttachmentPairingResponse pairing = await attachments.ManageAttachmentPairingAsync(user.Id, providerKey, "status", cancellationToken).ConfigureAwait(false);
            GatewayChannelPairingStatusResponse response = new(pairing.Paired, string.IsNullOrEmpty(pairing.FailureReason) ? null : pairing.FailureReason);
            return Results.Json(response, KautukaJsonContext.Default.GatewayChannelPairingStatusResponse);
        });

        app.MapPost("/api/settings/me/channels/{providerKey}/test-message", async (
            string providerKey,
            IChannelAttachmentRegistry attachments,
            IGatewayAuthGuard auth,
            HttpContext context,
            CancellationToken cancellationToken) =>
        {
            if (!auth.TryAuthorize(context, out GatewayUser? user) || user is null)
            {
                return Results.Json(new GatewayErrorResponse("Not authenticated."), KautukaJsonContext.Default.GatewayErrorResponse, statusCode: StatusCodes.Status401Unauthorized);
            }

            if (context.Features.Get<Hosting.RemoteConnection>() is not null && providerKey is not ("telegram" or "slack"))
                return Results.NotFound();
            Kautuka.Protos.ManageAttachmentPairingResponse pairing = await attachments.ManageAttachmentPairingAsync(user.Id, providerKey, "test", cancellationToken).ConfigureAwait(false);
            if (!pairing.Accepted)
            {
                return Results.Json(new GatewayErrorResponse("The channel test could not be sent. Link your account and verify the connection before trying again."), KautukaJsonContext.Default.GatewayErrorResponse, statusCode: StatusCodes.Status409Conflict);
            }

            return Results.Content("{\"sent\":true}", "application/json");
        });

        app.MapGet("/api/settings/users", async (IGatewayUserStore users, IChannelAttachmentRegistry attachments, IGatewayAuthGuard auth, HttpContext context) =>
        {
            IResult? unauthorized = auth.RequireAdmin(context, out _);
            if (unauthorized is not null)
            {
                return unauthorized;
            }

            GatewayUser[] userRecords = [.. users.ListUsers().Select(item => users.TryGetUserById(item.Id, out GatewayUser? user) ? user : null).Where(static item => item is not null)!];
            await attachments.RefreshUsersAsync(userRecords, context.RequestAborted).ConfigureAwait(false);
            GatewayUserListItem[] items = [.. userRecords.Select(user => attachments.BuildUserPayload(user) with
            {
                ExternalProviders = users.ExternalProvidersFor(user.Id),
            })];
            return Results.Json(new GatewayUsersResponse(items), KautukaJsonContext.Default.GatewayUsersResponse);
        });

        app.MapPost("/api/settings/users/invite", async (
            JsonElement body,
            IGatewayUserStore users,
            IGatewayAuthGuard auth,
            IManagerGrpcService managerService,
            ILoggerFactory loggerFactory,
            HttpContext context,
            CancellationToken cancellationToken) =>
        {
            IResult? unauthorized = auth.RequireAdmin(context, out GatewayUser? actor);
            if (unauthorized is not null || actor is null)
            {
                return unauthorized ?? Results.Unauthorized();
            }

            GatewayUserListItem? user = users.InviteUser(body, out string? error);
            if (user is null)
            {
                return Results.Json(new GatewayErrorResponse(error ?? "Unable to invite user."), KautukaJsonContext.Default.GatewayErrorResponse, statusCode: StatusCodes.Status400BadRequest);
            }

            bool isInvitedAdmin = string.Equals(user.Role, "admin", StringComparison.OrdinalIgnoreCase);
            await GatewayEndpointUtilities.TrySyncUserRolePrivilegesAsync(
                managerService,
                actorUserId: actor.Id,
                targetUserId: user.Id,
                targetIsAdmin: isInvitedAdmin,
                loggerFactory.CreateLogger("Kautuka.Gateway.Settings.Users"),
                cancellationToken).ConfigureAwait(false);

            return Results.Json(new GatewayUserResponse(user, users.IssuedInviteCode(user.Id)), KautukaJsonContext.Default.GatewayUserResponse);
        });

        app.MapPut("/api/settings/users/{userId}/role", async (
            string userId,
            JsonElement body,
            IGatewayUserStore users,
            IGatewayAuthGuard auth,
            IManagerGrpcService managerService,
            ILoggerFactory loggerFactory,
            HttpContext context,
            CancellationToken cancellationToken) =>
        {
            IResult? unauthorized = auth.RequireAdmin(context, out GatewayUser? actor);
            if (unauthorized is not null || actor is null)
            {
                return unauthorized ?? Results.Unauthorized();
            }

            GatewayUserRoleUpdateRequest request;
            try
            {
                request = body.Deserialize(KautukaJsonContext.Default.GatewayUserRoleUpdateRequest) ?? new GatewayUserRoleUpdateRequest();
            }
            catch (JsonException)
            {
                return Results.BadRequest(new GatewayErrorResponse("Invalid user role payload."));
            }

            bool previousIsAdmin = users.TryGetUserById(userId, out GatewayUser? existingUser)
                && string.Equals(existingUser?.Role, "admin", StringComparison.OrdinalIgnoreCase);

            if (!users.UpdateRole(userId, request, out string? error))
            {
                return Results.Json(
                    new GatewayErrorResponse(error ?? "Unable to update user role."),
                    KautukaJsonContext.Default.GatewayErrorResponse,
                    statusCode: string.Equals(error, "User not found.", StringComparison.Ordinal)
                        ? StatusCodes.Status404NotFound
                        : StatusCodes.Status400BadRequest);
            }

            if (previousIsAdmin == request.IsAdmin)
            {
                return Results.Json(new GatewayBooleanSuccessResponse(true), KautukaJsonContext.Default.GatewayBooleanSuccessResponse);
            }

            try
            {
                await GatewayEndpointUtilities.TrySyncUserRolePrivilegesAsync(
                    managerService,
                    actorUserId: actor.Id,
                    targetUserId: userId,
                    targetIsAdmin: request.IsAdmin,
                    loggerFactory.CreateLogger("Kautuka.Gateway.Settings.Users"),
                    cancellationToken,
                    failClosed: true).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is NotSupportedException or InvalidOperationException or Grpc.Core.RpcException or OperationCanceledException)
            {
                if (!users.UpdateRole(userId, new GatewayUserRoleUpdateRequest { IsAdmin = previousIsAdmin }, out string? rollbackError))
                {
                    return Results.Json(
                        new GatewayErrorResponse(rollbackError ?? "Unable to restore the user's previous role after privilege sync failed."),
                        KautukaJsonContext.Default.GatewayErrorResponse,
                        statusCode: StatusCodes.Status500InternalServerError);
                }

                return Results.Json(
                    new GatewayErrorResponse("The role change was not saved because network access privileges could not be synchronized."),
                    KautukaJsonContext.Default.GatewayErrorResponse,
                    statusCode: StatusCodes.Status503ServiceUnavailable);
            }

            return Results.Json(new GatewayBooleanSuccessResponse(true), KautukaJsonContext.Default.GatewayBooleanSuccessResponse);
        });

        app.MapPut("/api/settings/users/{userId}/active", (string userId, JsonElement body, IGatewayUserStore users, IGatewayAuthGuard auth, HttpContext context) =>
        {
            IResult? unauthorized = auth.RequireAdmin(context, out _);
            if (unauthorized is not null)
            {
                return unauthorized;
            }

            GatewayUserActivationUpdateRequest request;
            try
            {
                request = body.Deserialize(KautukaJsonContext.Default.GatewayUserActivationUpdateRequest) ?? new GatewayUserActivationUpdateRequest();
            }
            catch (JsonException)
            {
                return Results.BadRequest(new GatewayErrorResponse("Invalid user activation payload."));
            }

            return users.UpdateIsActive(userId, request.IsActive, out string? error)
                ? Results.Json(new GatewayBooleanSuccessResponse(true), KautukaJsonContext.Default.GatewayBooleanSuccessResponse)
                : Results.Json(
                    new GatewayErrorResponse(error ?? "Unable to update user activation."),
                    KautukaJsonContext.Default.GatewayErrorResponse,
                    statusCode: string.Equals(error, "User not found.", StringComparison.Ordinal)
                        ? StatusCodes.Status404NotFound
                        : StatusCodes.Status400BadRequest);
        });

        app.MapPut("/api/settings/users/{userId}/import-permissions", (string userId, JsonElement body, IGatewayUserStore users, IGatewayAuthGuard auth, HttpContext context) =>
        {
            IResult? unauthorized = auth.RequireAdmin(context, out _);
            if (unauthorized is not null)
            {
                return unauthorized;
            }

            GatewayUserImportPermissionsUpdateRequest request;
            try
            {
                request = body.Deserialize(KautukaJsonContext.Default.GatewayUserImportPermissionsUpdateRequest) ?? new GatewayUserImportPermissionsUpdateRequest();
            }
            catch (JsonException)
            {
                return Results.BadRequest(new GatewayErrorResponse("Invalid user import permissions payload."));
            }

            return users.UpdateImportPermissions(userId, request)
                ? Results.Json(new GatewayBooleanSuccessResponse(true), KautukaJsonContext.Default.GatewayBooleanSuccessResponse)
                : Results.Json(new GatewayErrorResponse("User not found"), KautukaJsonContext.Default.GatewayErrorResponse, statusCode: StatusCodes.Status404NotFound);
        });

        app.MapPut("/api/settings/users/{userId}/profile", (string userId, JsonElement body, IGatewayUserStore users, IGatewayAuthGuard auth, HttpContext context) =>
        {
            IResult? unauthorized = auth.RequireAdmin(context, out _);
            if (unauthorized is not null)
            {
                return unauthorized;
            }

            GatewayUserProfileUpdateRequest request;
            try
            {
                request = body.Deserialize(KautukaJsonContext.Default.GatewayUserProfileUpdateRequest) ?? new GatewayUserProfileUpdateRequest();
            }
            catch (JsonException)
            {
                return Results.BadRequest(new GatewayErrorResponse("Invalid user profile payload."));
            }

            return users.UpdateProfile(userId, request.Email, request.DisplayName)
                ? Results.Json(new GatewayBooleanSuccessResponse(true), KautukaJsonContext.Default.GatewayBooleanSuccessResponse)
                : Results.Json(new GatewayErrorResponse("User not found"), KautukaJsonContext.Default.GatewayErrorResponse, statusCode: StatusCodes.Status404NotFound);
        });

        app.MapPut("/api/settings/me/profile", (JsonElement body, IGatewayUserStore users, IGatewayAuthGuard auth, HttpContext context) =>
        {
            if (!auth.TryAuthorize(context, out GatewayUser? user) || user is null)
            {
                return Results.Json(new GatewayErrorResponse("Not authenticated."), KautukaJsonContext.Default.GatewayErrorResponse, statusCode: StatusCodes.Status401Unauthorized);
            }

            GatewayUserProfileUpdateRequest request;
            try
            {
                request = body.Deserialize(KautukaJsonContext.Default.GatewayUserProfileUpdateRequest) ?? new GatewayUserProfileUpdateRequest();
            }
            catch (JsonException)
            {
                return Results.BadRequest(new GatewayErrorResponse("Invalid user profile payload."));
            }

            if (string.IsNullOrWhiteSpace(request.DisplayName))
            {
                return Results.BadRequest(new GatewayErrorResponse("Display name is required."));
            }

            if (!string.IsNullOrWhiteSpace(request.Email))
            {
                if (!System.Net.Mail.MailAddress.TryCreate(request.Email.Trim(), out System.Net.Mail.MailAddress? parsedEmail)
                    || parsedEmail is null
                    || !string.Equals(parsedEmail.Address, request.Email.Trim(), StringComparison.OrdinalIgnoreCase))
                {
                    return Results.BadRequest(new GatewayErrorResponse("Enter a valid email address."));
                }
            }

            if (!users.UpdateProfile(user.Id, request.Email, request.DisplayName)
                || !users.TryGetUserById(user.Id, out GatewayUser? updatedUser)
                || updatedUser is null)
            {
                return Results.Json(new GatewayErrorResponse("User not found."), KautukaJsonContext.Default.GatewayErrorResponse, statusCode: StatusCodes.Status404NotFound);
            }

            return Results.Json(
                GatewayEndpointUtilities.ToUserPayload(updatedUser, users.ExternalProvidersFor(updatedUser.Id)),
                KautukaJsonContext.Default.GatewayUserPayload);
        });

        app.MapDelete("/api/settings/users/{userId}/external-logins/{provider}", ClearUserExternalLogin);
        app.MapDelete("/api/settings/me/external-logins/{provider}", ClearMyExternalLogin);

        app.MapPut("/api/settings/me/password", (JsonElement body, IGatewayUserStore users, IGatewayAuthGuard auth, HttpContext context) =>
        {
            if (!auth.TryAuthorize(context, out GatewayUser? user) || user is null)
            {
                return Results.Json(new GatewayErrorResponse("Not authenticated."), KautukaJsonContext.Default.GatewayErrorResponse, statusCode: StatusCodes.Status401Unauthorized);
            }

            GatewayUserPasswordUpdateRequest request;
            try
            {
                request = body.Deserialize(KautukaJsonContext.Default.GatewayUserPasswordUpdateRequest) ?? new GatewayUserPasswordUpdateRequest();
            }
            catch (JsonException)
            {
                return Results.BadRequest(new GatewayErrorResponse("Invalid password update payload."));
            }

            return users.UpdatePassword(user.Id, request.CurrentPassword, request.NewPassword, out string? error)
                ? Results.Json(new GatewayBooleanSuccessResponse(true), KautukaJsonContext.Default.GatewayBooleanSuccessResponse)
                : Results.Json(new GatewayErrorResponse(error ?? "Unable to update password."), KautukaJsonContext.Default.GatewayErrorResponse, statusCode: StatusCodes.Status400BadRequest);
        });

        app.MapGet("/api/settings/me/channels", async (
            IChannelAttachmentRegistry attachments,
            IGatewayAuthGuard auth,
            HttpContext context,
            CancellationToken cancellationToken) =>
        {
            if (!auth.TryAuthorize(context, out GatewayUser? user) || user is null)
            {
                return Results.Json(new GatewayErrorResponse("Not authenticated."), KautukaJsonContext.Default.GatewayErrorResponse, statusCode: StatusCodes.Status401Unauthorized);
            }

            GatewayUserChannelsResponse response = await attachments.BuildUserChannelCatalogAsync(user, null, cancellationToken).ConfigureAwait(false);
            return ChannelResult(context, response);
        });

        app.MapPost("/api/settings/me/channels/{providerKey}/lifecycle", async (
            string providerKey,
            JsonElement body,
            IChannelAttachmentRegistry attachments,
            IGatewayAuthGuard auth,
            HttpContext context,
            CancellationToken cancellationToken) =>
        {
            if (!auth.TryAuthorize(context, out GatewayUser? user) || user is null)
            {
                return Results.Json(new GatewayErrorResponse("Not authenticated."), KautukaJsonContext.Default.GatewayErrorResponse, statusCode: StatusCodes.Status401Unauthorized);
            }

            bool remote = context.Features.Get<Hosting.RemoteConnection>() is not null;
            if (remote && (providerKey is not ("telegram" or "slack") || body.ValueKind != JsonValueKind.Object ||
                body.EnumerateObject().Count() != 1)) return Results.NotFound();
            string transition = body.GetStringProperty("transition", string.Empty).Trim().ToUpperInvariant();
            if (remote && transition is not ("SUSPEND" or "RECOVER")) return Results.NotFound();
            if (transition is "REMOVE")
            {
                transition = "DELETE";
            }

            if (transition is not ("SUSPEND" or "RECOVER" or "DELETE"))
            {
                return Results.Json(new GatewayErrorResponse("Self-service channel lifecycle supports suspend, recover, and remove only."), KautukaJsonContext.Default.GatewayErrorResponse, statusCode: StatusCodes.Status400BadRequest);
            }

            ChannelLifecycleTransitionResult result = await attachments.TransitionLifecycleAsync(
                user,
                providerKey,
                transition,
                "user_requested",
                cancellationToken).ConfigureAwait(false);
            if (remote) return result.Accepted ? Results.NoContent() : Results.Conflict();
            return Results.Json(
                new GatewayChannelLifecyclePayload(result.Accepted, result.Status, result.Detail),
                KautukaJsonContext.Default.GatewayChannelLifecyclePayload,
                statusCode: result.Accepted ? StatusCodes.Status200OK : StatusCodes.Status409Conflict);
        });

        app.MapGet("/api/settings/users/{userId}/channels", async (
            string userId,
            IGatewayUserStore users,
            IChannelAttachmentRegistry attachments,
            IGatewayAuthGuard auth,
            HttpContext context,
            CancellationToken cancellationToken) =>
        {
            IResult? unauthorized = auth.RequireAdmin(context, out _);
            if (unauthorized is not null)
            {
                return unauthorized;
            }

            if (!users.TryGetUserById(userId, out GatewayUser? user) || user is null)
            {
                return Results.Json(new GatewayErrorResponse("User not found."), KautukaJsonContext.Default.GatewayErrorResponse, statusCode: StatusCodes.Status404NotFound);
            }

            GatewayUserChannelsResponse response = await attachments.BuildUserChannelCatalogAsync(user, null, cancellationToken).ConfigureAwait(false);
            return Results.Json(response, KautukaJsonContext.Default.GatewayUserChannelsResponse);
        });

        app.MapPut("/api/settings/users/{userId}/channels/{channelType}", async (
            string userId,
            string channelType,
            JsonElement body,
            IGatewayUserStore users,
            IChannelAttachmentRegistry attachments,
            IChannelRegistrationProvisioningService provisioning,
            IGatewayAuthGuard auth,
            HttpContext context,
            CancellationToken cancellationToken) =>
        {
            IResult? unauthorized = auth.RequireAdmin(context, out _);
            if (unauthorized is not null)
            {
                return unauthorized;
            }

            if (!users.TryGetUserById(userId, out GatewayUser? user) || user is null)
            {
                return Results.Json(new GatewayErrorResponse("User not found."), KautukaJsonContext.Default.GatewayErrorResponse, statusCode: StatusCodes.Status404NotFound);
            }

            ChannelSettingsUpdateResult? update;
            try
            {
                update = await attachments.UpdateUserChannelSettingsAsync(user, channelType, body, cancellationToken).ConfigureAwait(false);
            }
            catch (RpcException exception) when (exception.StatusCode == StatusCode.FailedPrecondition && exception.Status.Detail == "attachment_requires_explicit_recovery")
            {
                GatewayUserChannelsResponse recovery = await attachments.BuildUserChannelCatalogAsync(
                    user,
                    new GatewayChannelSetupPayload(false, "recovery_required", "Start recovery before replacing credentials or reconnecting."),
                    cancellationToken).ConfigureAwait(false);
                return Results.Json(recovery, KautukaJsonContext.Default.GatewayUserChannelsResponse);
            }
            catch (DuplicateChannelBotTokenException)
            {
                return DuplicateBotTokenResult();
            }
            catch (ChannelSetupRejectedException exception)
            {
                GatewayUserChannelsResponse rejected = await attachments.BuildUserChannelCatalogAsync(
                    user,
                    new GatewayChannelSetupPayload(false, exception.Code, exception.Message),
                    cancellationToken).ConfigureAwait(false);
                return Results.Json(rejected, KautukaJsonContext.Default.GatewayUserChannelsResponse);
            }
            if (update is null)
            {
                return Results.Json(new GatewayErrorResponse("Unable to update channel settings."), KautukaJsonContext.Default.GatewayErrorResponse, statusCode: StatusCodes.Status400BadRequest);
            }

            ChannelRegistrationProvisioningResult? provisioningResult = null;
            if (!string.IsNullOrWhiteSpace(update.RegistrationId))
            {
                provisioningResult = await provisioning.ProvisionRegistrationAsync(
                    update.RegistrationId,
                    cancellationToken).ConfigureAwait(false);
            }

            GatewayChannelSetupPayload? setup = provisioningResult is null
                ? null
                : new GatewayChannelSetupPayload(provisioningResult.Success, provisioningResult.Status, provisioningResult.Detail);
            GatewayUserChannelsResponse response = await attachments.BuildUserChannelCatalogAsync(user, setup, cancellationToken).ConfigureAwait(false);
            return Results.Json(response, KautukaJsonContext.Default.GatewayUserChannelsResponse);
        });

        app.MapPut("/api/settings/me/channels/{channelType}", async (
            string channelType,
            JsonElement body,
            IChannelAttachmentRegistry attachments,
            IChannelRegistrationProvisioningService provisioning,
            IGatewayAuthGuard auth,
            HttpContext context,
            CancellationToken cancellationToken) =>
        {
            if (!auth.TryAuthorize(context, out GatewayUser? user) || user is null)
            {
                return Results.Json(new GatewayErrorResponse("Not authenticated."), KautukaJsonContext.Default.GatewayErrorResponse, statusCode: StatusCodes.Status401Unauthorized);
            }

            if (context.Features.Get<Hosting.RemoteConnection>() is not null &&
                !IsAgentBotUpdate(channelType, body) && !IsAccountChannelUpdate(channelType, body))
            {
                return Results.NotFound();
            }

            ChannelSettingsUpdateResult? update;
            try
            {
                update = await attachments.UpdateUserChannelSettingsAsync(user, channelType, body, cancellationToken).ConfigureAwait(false);
            }
            catch (RpcException exception) when (exception.StatusCode == StatusCode.FailedPrecondition && exception.Status.Detail == "attachment_requires_explicit_recovery")
            {
                GatewayUserChannelsResponse recovery = await attachments.BuildUserChannelCatalogAsync(
                    user,
                    new GatewayChannelSetupPayload(false, "recovery_required", "Start recovery before replacing credentials or reconnecting."),
                    cancellationToken).ConfigureAwait(false);
                return ChannelResult(context, recovery);
            }
            catch (DuplicateChannelBotTokenException)
            {
                return DuplicateBotTokenResult();
            }
            catch (ChannelSetupRejectedException exception)
            {
                GatewayUserChannelsResponse rejected = await attachments.BuildUserChannelCatalogAsync(
                    user,
                    new GatewayChannelSetupPayload(false, exception.Code, exception.Message),
                    cancellationToken).ConfigureAwait(false);
                return ChannelResult(context, rejected);
            }
            if (update is null)
            {
                return Results.Json(new GatewayErrorResponse("Unable to update channel settings."), KautukaJsonContext.Default.GatewayErrorResponse, statusCode: StatusCodes.Status400BadRequest);
            }

            ChannelRegistrationProvisioningResult? provisioningResult = null;
            if (!string.IsNullOrWhiteSpace(update.RegistrationId))
            {
                provisioningResult = await provisioning.ProvisionRegistrationAsync(
                    update.RegistrationId,
                    cancellationToken).ConfigureAwait(false);
            }

            GatewayChannelSetupPayload? setup = provisioningResult is null
                ? null
                : new GatewayChannelSetupPayload(provisioningResult.Success, provisioningResult.Status, provisioningResult.Detail);
            GatewayUserChannelsResponse response = await attachments.BuildUserChannelCatalogAsync(user, setup, cancellationToken).ConfigureAwait(false);
            return ChannelResult(context, response);
        });

        app.MapPost("/api/settings/users/{userId}/channels/{channelType}/hitl-test", async (
            string userId,
            string channelType,
            JsonElement body,
            IGatewayUserStore users,
            IChannelAttachmentRegistry attachments,
            IChannelIngressService ingress,
            IChannelRegistrationProvisioningService provisioning,
            IGatewayAuthGuard auth,
            HttpContext context,
            CancellationToken cancellationToken) =>
        {
            IResult? unauthorized = auth.RequireAdmin(context, out _);
            if (unauthorized is not null)
            {
                return unauthorized;
            }

            if (!users.TryGetUserById(userId, out GatewayUser? user) || user is null)
            {
                return Results.Json(new GatewayErrorResponse("User not found."), KautukaJsonContext.Default.GatewayErrorResponse, statusCode: StatusCodes.Status404NotFound);
            }

            bool hasDraftChannelSettings = HasDraftChannelSettings(body);

            string? externalUserId = null;
            if (hasDraftChannelSettings)
            {
                ChannelSettingsUpdateResult? update;
                try
                {
                    update = await attachments.UpdateUserChannelSettingsAsync(user, channelType, body, cancellationToken).ConfigureAwait(false);
                }
                catch (DuplicateChannelBotTokenException)
                {
                    return DuplicateBotTokenResult();
                }
                if (update is null)
                {
                    return Results.Json(new GatewayErrorResponse("Unable to update channel settings."), KautukaJsonContext.Default.GatewayErrorResponse, statusCode: StatusCodes.Status400BadRequest);
                }

                externalUserId = update.ExternalUserId;
                if (!string.IsNullOrWhiteSpace(update.RegistrationId))
                {
                    ChannelRegistrationProvisioningResult provisioningResult = await provisioning.ProvisionRegistrationAsync(
                        update.RegistrationId,
                        cancellationToken).ConfigureAwait(false);
                    if (!provisioningResult.Success)
                    {
                        return Results.Json(new GatewayErrorResponse(provisioningResult.Detail), KautukaJsonContext.Default.GatewayErrorResponse, statusCode: StatusCodes.Status400BadRequest);
                    }
                }
            }

            await attachments.RefreshUserAsync(userId, cancellationToken).ConfigureAwait(false);
            if (!attachments.TryResolveActiveRegistration(userId, out string? registrationId, out string? configuredChannelDeviceId)
                || string.IsNullOrWhiteSpace(registrationId))
            {
                return Results.Json(new GatewayErrorResponse("User does not have active channel settings configured."), KautukaJsonContext.Default.GatewayErrorResponse, statusCode: StatusCodes.Status400BadRequest);
            }

            if (!hasDraftChannelSettings)
            {
                ChannelRegistrationProvisioningResult provisioningResult = await provisioning.ProvisionRegistrationAsync(registrationId, cancellationToken).ConfigureAwait(false);
                if (!provisioningResult.Success)
                {
                    return Results.Json(new GatewayErrorResponse(provisioningResult.Detail), KautukaJsonContext.Default.GatewayErrorResponse, statusCode: StatusCodes.Status400BadRequest);
                }
            }

            string conversationId = ResolveHitlConversationId(body, externalUserId, configuredChannelDeviceId);
            if (string.IsNullOrWhiteSpace(conversationId))
            {
                return Results.Json(new GatewayErrorResponse("A conversation id is required when the channel destination is not configured."), KautukaJsonContext.Default.GatewayErrorResponse, statusCode: StatusCodes.Status400BadRequest);
            }

            ChannelDispatchOptionPayload[] optionsPayload = body.TryGetProperty("options", out JsonElement options) && options.ValueKind == JsonValueKind.Array
                ? [.. options.EnumerateArray().Select(option => new ChannelDispatchOptionPayload(
                    option.GetStringProperty("label", string.Empty),
                    option.GetStringProperty("value", string.Empty)))]
                :
                [
                    new ChannelDispatchOptionPayload("Approve", "approve"),
                    new ChannelDispatchOptionPayload("Deny", "deny"),
                ];

            JsonElement payload = JsonSerializer.SerializeToElement(
                new ChannelDispatchInteractionPayload(
                    conversationId,
                    body.GetStringProperty("prompt", "Approve this action?"),
                    optionsPayload,
                    body.GetIntProperty("timeoutSeconds", 900),
                    body.GetNullableStringProperty("sessionId")),
                KautukaJsonContext.Default.ChannelDispatchInteractionPayload);

            ChannelInteractionDispatchResult result = await ingress.DispatchChannelInteractionAsync(registrationId, payload, cancellationToken).ConfigureAwait(false);
            if (!result.Success)
            {
                return Results.Json(
                    new ChannelInteractionDispatchResponse(false, result.Status, result.Detail, result.InteractionId, result.RunId),
                    KautukaJsonContext.Default.ChannelInteractionDispatchResponse,
                    statusCode: StatusCodes.Status400BadRequest);
            }

            return Results.Json(
                new ChannelInteractionDispatchResponse(true, result.Status, result.Detail, result.InteractionId, result.RunId),
                KautukaJsonContext.Default.ChannelInteractionDispatchResponse);
        });

        app.MapPost("/api/settings/me/channels/{channelType}/hitl-test", async (
            string channelType,
            JsonElement body,
            IChannelAttachmentRegistry attachments,
            IChannelIngressService ingress,
            IChannelRegistrationProvisioningService provisioning,
            IGatewayAuthGuard auth,
            HttpContext context,
            CancellationToken cancellationToken) =>
        {
            if (!auth.TryAuthorize(context, out GatewayUser? user) || user is null)
            {
                return Results.Json(new GatewayErrorResponse("Not authenticated."), KautukaJsonContext.Default.GatewayErrorResponse, statusCode: StatusCodes.Status401Unauthorized);
            }

            bool hasDraftChannelSettings = HasDraftChannelSettings(body);

            string? externalUserId = null;
            if (hasDraftChannelSettings)
            {
                ChannelSettingsUpdateResult? update;
                try
                {
                    update = await attachments.UpdateUserChannelSettingsAsync(user, channelType, body, cancellationToken).ConfigureAwait(false);
                }
                catch (DuplicateChannelBotTokenException)
                {
                    return DuplicateBotTokenResult();
                }
                if (update is null)
                {
                    return Results.Json(new GatewayErrorResponse("Unable to update channel settings."), KautukaJsonContext.Default.GatewayErrorResponse, statusCode: StatusCodes.Status400BadRequest);
                }

                externalUserId = update.ExternalUserId;
                if (!string.IsNullOrWhiteSpace(update.RegistrationId))
                {
                    ChannelRegistrationProvisioningResult provisioningResult = await provisioning.ProvisionRegistrationAsync(
                        update.RegistrationId,
                        cancellationToken).ConfigureAwait(false);
                    if (!provisioningResult.Success)
                    {
                        return Results.Json(new GatewayErrorResponse(provisioningResult.Detail), KautukaJsonContext.Default.GatewayErrorResponse, statusCode: StatusCodes.Status400BadRequest);
                    }
                }
            }

            await attachments.RefreshUserAsync(user.Id, cancellationToken).ConfigureAwait(false);
            if (!attachments.TryResolveActiveRegistration(user.Id, out string? registrationId, out string? configuredChannelDeviceId)
                || string.IsNullOrWhiteSpace(registrationId))
            {
                return Results.Json(new GatewayErrorResponse("User does not have active channel settings configured."), KautukaJsonContext.Default.GatewayErrorResponse, statusCode: StatusCodes.Status400BadRequest);
            }

            if (!hasDraftChannelSettings)
            {
                ChannelRegistrationProvisioningResult provisioningResult = await provisioning.ProvisionRegistrationAsync(registrationId, cancellationToken).ConfigureAwait(false);
                if (!provisioningResult.Success)
                {
                    return Results.Json(new GatewayErrorResponse(provisioningResult.Detail), KautukaJsonContext.Default.GatewayErrorResponse, statusCode: StatusCodes.Status400BadRequest);
                }
            }

            string conversationId = ResolveHitlConversationId(body, externalUserId, configuredChannelDeviceId);
            if (string.IsNullOrWhiteSpace(conversationId))
            {
                return Results.Json(new GatewayErrorResponse("A conversation id is required when the channel destination is not configured."), KautukaJsonContext.Default.GatewayErrorResponse, statusCode: StatusCodes.Status400BadRequest);
            }

            ChannelDispatchOptionPayload[] optionsPayload = body.TryGetProperty("options", out JsonElement options) && options.ValueKind == JsonValueKind.Array
                ? [.. options.EnumerateArray().Select(option => new ChannelDispatchOptionPayload(
                    option.GetStringProperty("label", string.Empty),
                    option.GetStringProperty("value", string.Empty)))]
                :
                [
                    new ChannelDispatchOptionPayload("Approve", "approve"),
                    new ChannelDispatchOptionPayload("Deny", "deny"),
                ];

            JsonElement payload = JsonSerializer.SerializeToElement(
                new ChannelDispatchInteractionPayload(
                    conversationId,
                    body.GetStringProperty("prompt", "Approve this action?"),
                    optionsPayload,
                    body.GetIntProperty("timeoutSeconds", 900),
                    body.GetNullableStringProperty("sessionId")),
                KautukaJsonContext.Default.ChannelDispatchInteractionPayload);

            ChannelInteractionDispatchResult result = await ingress.DispatchChannelInteractionAsync(registrationId, payload, cancellationToken).ConfigureAwait(false);
            if (!result.Success)
            {
                return Results.Json(
                    new ChannelInteractionDispatchResponse(false, result.Status, result.Detail, result.InteractionId, result.RunId),
                    KautukaJsonContext.Default.ChannelInteractionDispatchResponse,
                    statusCode: StatusCodes.Status400BadRequest);
            }

            return Results.Json(
                new ChannelInteractionDispatchResponse(true, result.Status, result.Detail, result.InteractionId, result.RunId),
                KautukaJsonContext.Default.ChannelInteractionDispatchResponse);
        });
    }

    private static IResult DuplicateBotTokenResult()
        => Results.Json(
            new GatewayErrorResponse("That bot token is already used by another channel bot on this account."),
            KautukaJsonContext.Default.GatewayErrorResponse,
            statusCode: StatusCodes.Status409Conflict);

    private static bool HasDraftChannelSettings(JsonElement body)
    {
        if (body.TryGetProperty("settings", out JsonElement settingsElement)
            && settingsElement.ValueKind == JsonValueKind.Object)
        {
            return true;
        }

        return body.TryGetProperty("defaultTargetType", out _)
            || body.TryGetProperty("defaultTargetId", out _)
            || body.TryGetProperty("hitlTetherMode", out _);
    }

    private static string ResolveHitlConversationId(JsonElement body, string? updatedExternalUserId, string? configuredExternalUserId)
    {
        string explicitConversationId = body.GetStringProperty("chatId", body.GetStringProperty("chat_id", string.Empty)).Trim();
        if (!string.IsNullOrWhiteSpace(explicitConversationId))
        {
            return explicitConversationId;
        }

        return updatedExternalUserId ?? configuredExternalUserId ?? string.Empty;
    }

    private static IResult ClearUserExternalLogin(
        string userId,
        string provider,
        IGatewayUserStore users,
        IGatewayTokenStore tokens,
        IGatewayAuthGuard auth,
        HttpContext context)
    {
        IResult? unauthorized = auth.RequireAdmin(context, out GatewayUser? actor);
        if (unauthorized is not null)
        {
            return unauthorized;
        }

        if (actor is null)
        {
            return Results.Json(new GatewayErrorResponse("Not authenticated."), KautukaJsonContext.Default.GatewayErrorResponse, statusCode: StatusCodes.Status401Unauthorized);
        }

        return ClearExternalLogin(users, tokens, actor.Id, userId, provider, revoke: !string.Equals(actor.Id, userId, StringComparison.Ordinal));
    }

    private static IResult ClearMyExternalLogin(
        string provider,
        IGatewayUserStore users,
        IGatewayTokenStore tokens,
        IGatewayAuthGuard auth,
        HttpContext context)
    {
        if (!auth.TryAuthorize(context, out GatewayUser? actor) || actor is null)
        {
            return Results.Json(new GatewayErrorResponse("Not authenticated."), KautukaJsonContext.Default.GatewayErrorResponse, statusCode: StatusCodes.Status401Unauthorized);
        }

        return ClearExternalLogin(users, tokens, actor.Id, actor.Id, provider, revoke: false);
    }

    private static IResult ClearExternalLogin(
        IGatewayUserStore users,
        IGatewayTokenStore tokens,
        string actorId,
        string userId,
        string provider,
        bool revoke)
    {
        if (!users.TryClearExternalLogin(userId, provider, actorId, out string? error))
        {
            return Results.Json(new GatewayErrorResponse(error ?? "Sign-in link was not found."), KautukaJsonContext.Default.GatewayErrorResponse, statusCode: StatusCodes.Status400BadRequest);
        }

        if (revoke)
        {
            tokens.RevokeUserSessions(userId);
        }

        return Results.Json(new GatewayBooleanSuccessResponse(true), KautukaJsonContext.Default.GatewayBooleanSuccessResponse);
    }
}
