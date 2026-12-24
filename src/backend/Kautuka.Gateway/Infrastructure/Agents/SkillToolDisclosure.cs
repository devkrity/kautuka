using System.Text.Json;

using Kautuka.Gateway.Domain.Execution;
using Kautuka.Gateway.Domain.Skills;

using Microsoft.Extensions.AI;

namespace Kautuka.Gateway.Infrastructure.Agents;

// Only successful skill IDs cross turns. Never persist tools or permission decisions.
// Always reuse the final policy- and concurrency-wrapped functions from this run.
internal sealed class SkillToolDisclosure
{
    internal const string StateKey = "KautukaActiveConnectorSkills";

    internal static List<string> ReadActive(JsonElement? state)
        => state is { ValueKind: JsonValueKind.Object } saved
            && saved.TryGetProperty("stateBag", out var bag) && bag.ValueKind == JsonValueKind.Object
            && bag.TryGetProperty(StateKey, out var ids) && ids.ValueKind == JsonValueKind.Array
            ? [.. ids.Deserialize(KautukaJsonContext.Default.StringArray) ?? []] : [];

    private readonly Dictionary<string, List<AITool>> bySkill = new(StringComparer.Ordinal);
    private readonly Dictionary<string, int?> activation = new(StringComparer.Ordinal);
    private readonly Lock gate = new();
    private List<string> active = [];

    internal bool Configure(IReadOnlyList<EffectiveSkillManifestEntry> skills, AgentToolSurfaceCatalogue catalogue,
        ChatOptions options, List<string> restored)
    {
        if (options.Tools is not { } tools)
            return false;

        active = restored;
        foreach (var skill in skills)
        {
            if (skill.ConnectorSkill is not { } document)
                continue;

            foreach (string name in SkillPackageService.ConnectorTools(document.Instructions))
            {
                // Metadata cannot select a built-in, another connector or a filtered tool.
                if (!catalogue.Entries.Any(e => e.Source == AgentToolSurfaceSources.Mcp
                    && e.SourceId == skill.SourceOwnerId && e.Name == name)
                    || tools.SingleOrDefault(t => t.Name == name) is not { } tool)
                    continue;

                if (!bySkill.TryGetValue(skill.SkillId, out var selected))
                    bySkill[skill.SkillId] = selected = [];
                selected.Add(tool);
                activation.TryAdd(name, null);
                if (active.Contains(skill.SkillId))
                    activation[name] = 0;
            }
        }

        active.RemoveAll(id => !bySkill.ContainsKey(id));
        if (activation.Count == 0)
            return false;
        options.Tools = [.. tools.Where(t => !activation.TryGetValue(t.Name, out var iteration) || iteration.HasValue)];
        return true;
    }

    internal void Activate(string skillId, FunctionInvocationContext? invocation)
    {
        if (!bySkill.TryGetValue(skillId, out var tools) || invocation?.Options is not { } options)
            return;
        lock (gate)
        {
            if (active.Contains(skillId))
                return;
            active.Add(skillId);
            var added = tools.Where(tool => activation[tool.Name] is null).Distinct().ToArray();
            foreach (var tool in added)
                activation[tool.Name] = invocation.Iteration;
            options.Tools = [.. options.Tools ?? [], .. added];
        }
    }

    internal void CheckInvocation(string name, FunctionInvocationContext? invocation)
    {
        // A model can guess a second call in the same batch before seeing the skill.
        lock (gate)
        {
            if (activation.TryGetValue(name, out int? iteration)
                && (iteration is null || (iteration > 0 && iteration == invocation?.Iteration)))
                throw new InvalidOperationException("Load the associated skill and wait for its instructions before calling this tool.");
        }
    }
}
