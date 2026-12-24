using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

using Kautuka.Manager.RuntimeContainer.Configuration;
using Kautuka.Manager.RuntimeContainer.Sandbox;
using Kautuka.Manager.RuntimeContainer.Sandbox.Models;

namespace Kautuka.Manager.RuntimeContainer.Hosting;

internal static class ConnectorFileAccess
{
    internal const string Label = "io.kautuka.file-grant";

    internal static bool CanEdit(WorkspaceDesiredStateSnapshot state, ContainerContext? workspace, string connector)
        => Allows(state, workspace, connector, true);

    internal static bool Allows(WorkspaceDesiredStateSnapshot state, ContainerContext? workspace, string connector, bool edit)
        => workspace is { ScopeType: "agent", UserId.Length: > 0 }
        && connector.StartsWith(workspace.UserId + "::", StringComparison.Ordinal)
        && state.DesiredWorkspaces.Any(w => w.ScopeType == workspace.ScopeType && w.ScopeId == workspace.ScopeId
            && w.UserId == workspace.UserId && w.HostWorkspacePath == workspace.HostWorkspacePath
            && w.ContainerWorkspacePath == workspace.ContainerWorkspacePath)
        && state.DesiredContainerConnectors.Any(c => c.ConnectorId == connector && c.Enabled && !c.IsInternalSystemConnector)
        && state.DesiredSandboxConnectorBindings.Any(b => b.ScopeType == workspace.ScopeType && b.ScopeId == workspace.ScopeId
            && (edit ? b.EditableConnectorIds : b.ReadableConnectorIds)?.Contains(connector, StringComparer.Ordinal) == true);

    internal static string GrantId(ContainerContext workspace, string connector, bool edit = true)
        => (edit ? "" : "read-") + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(string.Join('\0',
            workspace.ScopeType, workspace.ScopeId, workspace.UserId, workspace.HostWorkspacePath, workspace.ContainerWorkspacePath, connector))));

    internal static WorkspaceSidecarVolumeBinding[] Mounts(ContainerContext workspace, bool editable = true)
    {
        string root = workspace.HostWorkspacePath;
        string target = workspace.ContainerWorkspacePath.TrimEnd('/');
        return [
            new(root, target, !editable),
            new(Path.Combine(root, "attachments"), target + "/attachments", true),
            new(workspace.CanEditAgentFiles() ? Path.Combine(root, ".kautuka")
                : Path.Combine(root, ".kautuka", "empty-connector-mount"), target + "/.kautuka", true),
        ];
    }

    internal static void Prepare(ContainerContext workspace)
    {
        string root = WorkspaceAuthorityPolicy.CanonicalizeRoot(workspace.WorkspaceBaseRoot);
        foreach (var mount in Mounts(workspace))
        {
            string dir = WorkspaceAuthorityPolicy.ValidateDescendant(root, mount.HostPath);
            for (var parent = new DirectoryInfo(dir); parent is not null && parent.FullName != root; parent = parent.Parent)
            {
                if (parent.LinkTarget is not null)
                    throw new InvalidOperationException("File mounts require real workspace directories.");
            }
            Directory.CreateDirectory(dir);
        }
        if (!workspace.CanEditAgentFiles() && Directory.EnumerateFileSystemEntries(Mounts(workspace)[2].HostPath).Any())
            throw new InvalidOperationException("The connector's internal directory mask must be empty.");
    }

    internal static bool Matches(JsonElement mounts, IReadOnlyList<WorkspaceSidecarVolumeBinding> expected)
    {
        if (mounts.ValueKind != JsonValueKind.Array) return false;
        var remaining = expected.ToList();
        foreach (var mount in mounts.EnumerateArray())
        {
            if (mount.GetProperty("Type").GetString() != "bind") continue;
            int i = remaining.FindIndex(v => v.ContainerPath == mount.GetProperty("Destination").GetString()
                && LiveContainerSpec.MountSourceMatches(v.HostPath, mount.GetProperty("Source").GetString() ?? "")
                && mount.TryGetProperty("RW", out var rw) && rw.ValueKind == (v.ReadOnly ? JsonValueKind.False : JsonValueKind.True));
            if (i < 0) return false;
            remaining.RemoveAt(i);
        }
        return remaining.Count == 0;
    }
}
