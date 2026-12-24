using System.Text.Json;
using System.Text.Json.Nodes;

using Kautuka.Manager.RuntimeContainer.Hosting.NetworkAccess;

namespace Kautuka.OciHook;

/// <summary>Only for unrelated offline containers on a shared development machine.</summary>
internal static class OfflinePolicy
{
    internal static bool IsPrivate(string config)
    {
        using var doc = JsonDocument.Parse(config);
        JsonElement root = doc.RootElement;
        HookInput.RejectDuplicateProperties(root);
        var networks = root.GetProperty("linux").GetProperty("namespaces").EnumerateArray()
            .Where(static ns => ns.GetProperty("type").GetString() == "network").ToArray();
        if (networks.Length != 1 || networks[0].EnumerateObject().Count() != 1) return false;
        foreach (var set in root.GetProperty("process").GetProperty("capabilities").EnumerateObject())
            foreach (var cap in set.Value.EnumerateArray())
                if (cap.GetString() is null or "CAP_NET_ADMIN" or "CAP_NET_RAW" or "CAP_SYS_ADMIN" or "CAP_BPF")
                    return false;
        return true;
    }

    internal static bool OnlyLoopback(string addresses, string links)
    {
        using var ips = JsonDocument.Parse(addresses);
        using var devices = JsonDocument.Parse(links);
        return ips.RootElement.GetArrayLength() == 1 && devices.RootElement.GetArrayLength() == 1
            && ips.RootElement[0].GetProperty("ifname").GetString() == "lo"
            && ips.RootElement[0].GetProperty("flags").EnumerateArray().Any(static f => f.GetString() == "LOOPBACK")
            && devices.RootElement[0].GetProperty("ifname").GetString() == "lo"
            && devices.RootElement[0].GetProperty("link_type").GetString() == "loopback";
    }

    // Create (never replace) the table atomically. Verify exactly the same objects after installation.
    private const string Rules = """
        [
          {"table":{"family":"inet","name":"kautuka_offline"}},
          {"chain":{"family":"inet","table":"kautuka_offline","name":"input","hook":"input","type":"filter","prio":0,"policy":"drop"}},
          {"chain":{"family":"inet","table":"kautuka_offline","name":"output","hook":"output","type":"filter","prio":0,"policy":"drop"}},
          {"chain":{"family":"inet","table":"kautuka_offline","name":"forward","hook":"forward","type":"filter","prio":0,"policy":"drop"}},
          {"rule":{"family":"inet","table":"kautuka_offline","chain":"input","expr":[{"match":{"left":{"meta":{"key":"iifname"}},"op":"==","right":"lo"}},{"accept":null}]}},
          {"rule":{"family":"inet","table":"kautuka_offline","chain":"output","expr":[{"match":{"left":{"meta":{"key":"oifname"}},"op":"==","right":"lo"}},{"accept":null}]}}
        ]
        """;

    internal static string Batch()
    {
        var batch = new JsonArray();
        foreach (var item in JsonNode.Parse(Rules)!.AsArray())
            batch.Add((JsonNode)new JsonObject { [batch.Count == 0 ? "create" : "add"] = item!.DeepClone() });
        return new JsonObject { ["nftables"] = batch }.ToJsonString();
    }

    internal static bool Verified(string observed, out string hash)
    {
        hash = NftRulesetCanonicalizer.ComputeHash(observed);
        return hash == NftRulesetCanonicalizer.ComputeHash(Rules);
    }
}
