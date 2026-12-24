namespace Kautuka.Gateway.Domain.Connectors;

internal static class ConnectorImportRequests
{
    // Hosted discovery uses the catalog image without caller-supplied commands or credentials.
    internal static GatewayConnectorTestRequest BuildImportValidationRequest(string serverId, GatewayConnectorUpsertRequest connector, string userId, bool hosted)
        => new()
        {
            Id = serverId,
            UserId = userId,
            SaveDiscovery = true,
            Transport = connector.Transport ?? "container",
            LocalCommand = hosted ? null : connector.LocalCommand,
            LocalArgs = hosted ? null : connector.LocalArgs,
            ContainerImage = connector.ContainerImage,
            ContainerCommand = connector.ContainerCommand,
            ContainerArgs = connector.ContainerArgs,
            ContainerSidecarName = hosted ? null : connector.ContainerSidecarName,
            BundlePath = connector.BundlePath,
            ServerType = connector.ServerType,
            ReadinessTimeoutSeconds = connector.ReadinessTimeoutSeconds,
            JitCooldownSeconds = connector.JitCooldownSeconds,
            McpProtocolVersion = hosted ? null : connector.McpProtocolVersion,
            EnvKeys = hosted ? null : connector.EnvKeys,
            TestEnv = hosted || connector.DiscoveryEnv is null ? null : connector.DiscoveryEnv
                .Where(pair => connector.EnvKeys?.Contains(pair.Key, StringComparer.Ordinal) == true)
                .ToDictionary(static pair => pair.Key, static pair => pair.Value, StringComparer.Ordinal),
        };

    internal static GatewayConnectorUpsertRequest BuildActivatedImportRequest(
        GatewayConnectorUpsertRequest connector,
        McpConnectorTestResult validation, bool hosted)
        => new()
        {
            Scope = connector.Scope,
            Name = connector.Name,
            Description = connector.Description,
            IconUrl = connector.IconUrl,
            PresetId = connector.PresetId,
            Transport = connector.Transport,
            HttpUrl = connector.HttpUrl,
            LocalCommand = connector.LocalCommand,
            LocalArgs = connector.LocalArgs,
            ContainerImage = connector.ContainerImage,
            ContainerCommand = connector.ContainerCommand,
            ContainerArgs = connector.ContainerArgs,
            ContainerSidecarName = connector.ContainerSidecarName,
            BundlePath = connector.BundlePath,
            ServerType = connector.ServerType,
            RuntimeArtifactType = connector.RuntimeArtifactType,
            RuntimeArtifactSourceDigest = validation.Success && !string.IsNullOrWhiteSpace(connector.BundlePath) ? validation.SourceDigest : connector.RuntimeArtifactSourceDigest,
            RuntimeArtifactBuildStatus = connector.RuntimeArtifactType is null ? connector.RuntimeArtifactBuildStatus : "ready",
            ReadinessTimeoutSeconds = connector.ReadinessTimeoutSeconds,
            JitCooldownSeconds = connector.JitCooldownSeconds,
            HealthcheckUrl = connector.HealthcheckUrl,
            HealthcheckIntervalMilliseconds = connector.HealthcheckIntervalMilliseconds,
            McpProtocolVersion = hosted ? null : connector.McpProtocolVersion,
            EnvKeys = connector.EnvKeys,
            Credentials = hosted ? null : connector.Credentials,
            HttpHeaders = hosted ? null : connector.HttpHeaders,
            ConfirmLegacyAuthReplacement = !hosted && connector.ConfirmLegacyAuthReplacement,
            Enabled = connector.Enabled,
            ToolCount = validation.ToolCount,
            ToolNames = validation.ToolNames?.ToArray(),
            LocalToolDefinitions = validation.ToolDefinitions,
            LocalSkills = validation.Skills,
            LocalArtifactDigest = validation.Success && !string.IsNullOrWhiteSpace(connector.BundlePath) ? validation.SourceDigest : null,
            LocalImageDigest = validation.ImageDigest,
            LocalDiscoveryAttempted = true,
        };

    internal static bool IsCanonicalImageDigest(string? digest)
        => digest is { Length: 71 } && digest.StartsWith("sha256:", StringComparison.Ordinal)
            && digest.AsSpan(7).ToString().All(Uri.IsHexDigit);

    internal static bool IsCanonicalSourceDigest(string? digest)
        => digest is { Length: 64 } && digest.All(Uri.IsHexDigit);
}
