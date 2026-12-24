using Kautuka.Manager.RuntimeContainer.Hosting.NetworkAccess;

using System.Net;
using System.Net.Sockets;

namespace Kautuka.OciHook;

/// <summary>Pure policy decision, independent of namespace and filesystem operations.</summary>
internal static class HookPolicy
{
    internal sealed record State(string Id, int Pid, string? Role = null, string? ImageId = null, string? OfflineBundle = null);
    internal sealed record Infrastructure(string? Role, IReadOnlyList<string> ExpectedIpv4,
        IReadOnlyList<IReadOnlyList<string>>? Alternates = null, string? ImageDigest = null);
    internal sealed record Decision(bool Allowed, string Reason, string? ApplianceRole = null);

    public static Decision Decide(State? state, IReadOnlyList<string>? ips,
        IReadOnlyDictionary<string, Infrastructure> allowlist,
        IReadOnlyDictionary<string, string?> owners, string? inode,
        bool allowlistValid = true, string? allowlistReason = null,
        bool ownersValid = true, string? ownersReason = null)
    {
        static Decision Refuse(string reason) => new(false, reason);
        static Decision Allow(string reason) => new(true, reason);
        if (state is null || state.Pid <= 0) return Refuse("missing_pid");
        if (string.IsNullOrWhiteSpace(state.Id)) return Refuse("invalid_state");
        if (ips is null) return Refuse("no_ip");
        string? applianceAddress = WorkloadRulesetRenderer.FindApplianceAddress(state.Role);
        if (ips.Count == 0)
        {
            // Some keep-id runtimes attach the veth after createRuntime. Only the
            // exact allowlisted appliance service can proceed to the normal identity and
            // owner checks below; the caller must preserve the observed empty set.
            if (applianceAddress is null) return Refuse("no_ip");
            ips = [applianceAddress];
        }
        if (!ValidSet(ips)) return Refuse("bad_workload_ip");
        if (!ips.Any(static ip => ip.StartsWith("10.247.", StringComparison.Ordinal)))
        {
            if (state.Role is "workload" or "package-proxy" || applianceAddress is not null)
                return Refuse(ownersValid ? "workload_off_network" : ownersReason ?? "owners_unreadable");
            if (allowlist.ContainsKey(state.Id)) return Refuse("infra_ip_mismatch");
            return Allow("outside_boundary");
        }
        if (!allowlistValid) return Refuse(allowlistReason ?? "missing_allowlist");
        if (allowlist.TryGetValue(state.Id, out Infrastructure? entry))
        {
            if (!ValidSet(entry.ExpectedIpv4)) return Refuse("infra_ip_mismatch");
            bool matches = SameSet(ips, entry.ExpectedIpv4);
            if (entry.Alternates is not null)
            {
                if (entry.Role != "egress-boundary" || entry.Alternates.Count != 1 ||
                    !SameSet(entry.ExpectedIpv4, ["10.247.0.2", "10.248.0.2"]))
                    return Refuse("infra_ip_mismatch");
                foreach (IReadOnlyList<string> alternate in entry.Alternates)
                {
                    if (!ValidSet(alternate) || !SameSet(alternate, ["10.247.0.2", "10.248.0.2", "10.248.0.3"]))
                        return Refuse("infra_ip_mismatch");
                    matches |= SameSet(ips, alternate);
                }
            }
            if (!matches) return Refuse("infra_ip_mismatch");
            if (WorkloadRulesetRenderer.FindApplianceAddress(entry.Role) is { } expectedIp)
            {
                string prefix = entry.Role!.Replace('-', '_');
                if (entry.ExpectedIpv4.Count != 1 || entry.ExpectedIpv4[0] != expectedIp ||
                    state.Role != entry.Role || !IsImmutableImageId(entry.ImageDigest) || state.ImageId != entry.ImageDigest)
                    return Refuse(prefix + "_identity_mismatch");
                if (!ownersValid) return Refuse(ownersReason ?? "owners_unreadable");
                if (inode is null) return Refuse("missing_netns_inode");
                if (owners.TryGetValue(inode, out string? applianceOwner) && applianceOwner != state.Id) return Refuse("shared_netns");
                return new Decision(true, prefix + "_rules", entry.Role);
            }
            if (applianceAddress is not null)
                return Refuse(state.Role!.Replace('-', '_') + "_identity_mismatch");
            foreach (string ip in ips)
            {
                if (WorkloadRulesetRenderer.FindApplianceRole(ip) is { } reservedRole)
                    return Refuse(reservedRole.Replace('-', '_') + "_identity_mismatch");
            }
            if (entry.Role != "pkgs-proxy" && state.Role != "package-proxy"
                && !ips.Contains(WorkloadRulesetRenderer.PackageProxyIp)) return Allow("infra_allowlisted");
            if (entry.Role != "pkgs-proxy" || entry.ExpectedIpv4.Count != 1 ||
                entry.ExpectedIpv4[0] != WorkloadRulesetRenderer.PackageProxyIp ||
                state.Role != "package-proxy" || !IsImmutableImageId(entry.ImageDigest) || state.ImageId != entry.ImageDigest)
                return Refuse("package_proxy_identity_mismatch");
            if (!ownersValid) return Refuse(ownersReason ?? "owners_unreadable");
            if (inode is null) return Refuse("missing_netns_inode");
            if (owners.TryGetValue(inode, out string? proxyOwner) && proxyOwner != state.Id) return Refuse("shared_netns");
            return Allow("package_proxy_rules");
        }
        if (applianceAddress is not null) return Refuse(state.Role!.Replace('-', '_') + "_identity_mismatch");
        if (!ownersValid) return Refuse(ownersReason ?? "owners_unreadable");
        if (ips.Any(static ip => ip.StartsWith("10.247.0.", StringComparison.Ordinal) && ip.Split('.').Length == 4))
            return Refuse("reserved_range");
        if (ips.Count != 1) return Refuse("bad_workload_ip");
        if (ips[0].EndsWith(".255", StringComparison.Ordinal)) return Refuse("bad_workload_ip");
        if (inode is null) return Refuse("missing_netns_inode");
        if (owners.TryGetValue(inode, out string? owner) && owner != state.Id) return Refuse("shared_netns");
        return Allow("workload_rules");
    }

    private static bool IsImmutableImageId(string? value) => value is { Length: 71 } &&
        value.StartsWith("sha256:", StringComparison.Ordinal) &&
        value.Skip(7).All(static ch => ch is >= '0' and <= '9' or >= 'a' and <= 'f');

    private static bool ValidSet(IReadOnlyList<string> ips) => ips.Count > 0 &&
        ips.All(static ip => IPAddress.TryParse(ip, out IPAddress? parsed) &&
            parsed.AddressFamily == AddressFamily.InterNetwork && parsed.ToString() == ip) &&
        ips.Distinct(StringComparer.Ordinal).Count() == ips.Count;

    private static bool SameSet(IReadOnlyList<string> first, IReadOnlyList<string> second) =>
        first.Count == second.Count && first.ToHashSet(StringComparer.Ordinal).SetEquals(second);
}
