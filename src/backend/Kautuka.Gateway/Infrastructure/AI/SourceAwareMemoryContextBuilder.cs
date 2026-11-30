using Kautuka.Gateway.Domain.Sessions;
using Kautuka.Gateway.Domain.Stores;

namespace Kautuka.Gateway.Infrastructure.AI;

internal sealed class SourceAwareMemoryContextBuilder(IMemoryFactFormatter formatter,
    IPlatformConfigurationProvider? configuration = null, IGatewaySettingsStore? settings = null) : IInjectedMemoryContextBuilder
{
    public string Build(IReadOnlyList<InjectedMemoryFact> facts)
    {
        MemorySettings limits = configuration?.GetCurrent().Memory ?? new MemorySettings();
        string introduction = HelperSetupTemplates.Load(settings).Render("notes");
        int remaining = limits.InjectionTokenBudget - SessionContextEstimator.EstimateTextTokens(introduction + "\n");
        var lines = new List<string>();
        foreach (InjectedMemoryFact fact in facts.Where(fact => fact.SourceScope == "agent" && !string.IsNullOrWhiteSpace(fact.Content))
            .OrderByDescending(fact => DateTimeOffset.TryParse(fact.UpdatedAt, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal, out DateTimeOffset date) ? date : DateTimeOffset.MinValue))
        {
            if (lines.Count >= limits.MaxInjectedFacts || remaining <= 0) break;
            string line = formatter.Format(fact, limits);
            int cost = SessionContextEstimator.EstimateTextTokens(line + "\n");
            if (line.Length == 0 || cost > remaining) continue;
            lines.Add(line);
            remaining -= cost;
        }
        return lines.Count == 0 ? string.Empty : introduction + "\n" + string.Join("\n", lines);
    }
}
