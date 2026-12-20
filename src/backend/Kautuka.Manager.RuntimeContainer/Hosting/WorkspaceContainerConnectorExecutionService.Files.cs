namespace Kautuka.Manager.RuntimeContainer.Hosting;

public sealed partial class WorkspaceContainerConnectorExecutionService
{
    private volatile bool fileGrantAuditPending;
    public bool FileGrantAuditPending => fileGrantAuditPending;

    private const string FileGrantLockKey = "file-admission";
    private readonly AsyncKeyedLockPool fileGrantLocks = new();

    // Hold admission until MCP initialization completes. After this lock is released,
    // both short-lived and persistent file users are observable by their immutable ID.
    public async Task RevokeRemovedFileGrantsAsync(CancellationToken cancellationToken)
    {
        fileGrantAuditPending = true;
        await using var admission = (await fileGrantLocks.AcquireAsync(FileGrantLockKey, cancellationToken)
            .ConfigureAwait(false)).ConfigureAwait(false);
        var snapshot = desiredStateStore.Snapshot;
        var grants = new HashSet<string>(StringComparer.Ordinal);
        foreach (var binding in snapshot.DesiredSandboxConnectorBindings)
        {
            foreach (var workspace in snapshot.DesiredWorkspaces.Where(w => w.ScopeType == binding.ScopeType && w.ScopeId == binding.ScopeId))
            {
                foreach (string connector in binding.ReadableConnectorIds ?? [])
                {
                    if (ConnectorFileAccess.Allows(snapshot, workspace, connector, false))
                        grants.Add(ConnectorFileAccess.GrantId(workspace, connector, false));
                }
                foreach (string connector in binding.EditableConnectorIds ?? [])
                {
                    if (ConnectorFileAccess.CanEdit(snapshot, workspace, connector))
                        grants.Add(ConnectorFileAccess.GrantId(workspace, connector));
                }
            }
        }

        var inventory = await podmanCommandRunner.RunAsync(
            ["ps", "-a", "--no-trunc", "--filter", "label=kautuka.managed=manager", "--filter", "label=kautuka.role=connector",
             "--filter", "label=io.kautuka.exec-context=isolated-with-agent-files", "--format", "{{.ID}} {{.Names}} {{.Label \"io.kautuka.file-grant\"}}"],
            30, cancellationToken).ConfigureAwait(false);
        if (inventory.ExitCode != 0)
            throw new InvalidOperationException("Manager could not verify which connectors have file access.");

        foreach (string line in inventory.StdOut.Split('\n', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries))
        {
            string[] parts = line.Split(' ', 3, StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length is < 2 or > 3 || !PodmanContainerIdentity.IsCanonicalContainerId(parts[0]))
                throw new InvalidOperationException("Manager could not identify a connector file user.");
            if (parts.Length == 3 && grants.Contains(parts[2])) continue;
            var inspection = await InspectContainerStateAsync(parts[0], null, null, cancellationToken).ConfigureAwait(false);
            if (inspection.Exists && !await RemoveConnectorContainerAsync(parts[1], inspection, cancellationToken).ConfigureAwait(false))
                throw new InvalidOperationException("Manager could not withdraw connector file access.");
            foreach (var entry in trackedConnectorContainers.Where(pair => pair.Value == parts[1]))
                trackedConnectorContainers.TryRemove(entry.Key, out _);
        }
        fileGrantAuditPending = false;
    }
}
