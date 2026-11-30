using System.Globalization;
using System.Text.Json.Serialization;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

using Kautuka.Gateway.Domain.Execution;

using Microsoft.Agents.AI;

namespace Kautuka.Gateway.Infrastructure.Agents;

internal sealed record HelperPromptSnapshot(int Version, string BaseInstructions, string Notes, [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ExecutionSource, JsonObject Templates);

internal static partial class HelperPromptComposer
{
    internal static string Clean(string value) => Whitespace().Replace(value, " ").Trim();

    internal static string BuildBase(HelperSetupTemplates copy, AgentDefinition agent, JsonObject persona,
        GatewayUser? owner, GatewayOrganizationSettings organization, AgentToolSurfaceCatalogue catalogue,
        IReadOnlyList<string> connectors, string skills, string providerGuidance)
    {
        var sections = new List<string> { copy.Render("identity", ("helper_name", Clean(agent.Name))) };
        if (owner is not null) sections.Add(copy.Render("owner", ("owner_name", Clean(owner.DisplayName ?? owner.Username))));
        if (agent.Scope == GatewayOwnershipScopes.System) sections.Add(copy.Render("shared"));
        string? company = Optional(persona, "companyName") ?? organization.Name;
        string? industry = Optional(persona, "industry") ?? organization.Industry;
        if (!string.IsNullOrWhiteSpace(company)) sections.Add(copy.Render("company", ("company_name", Clean(company))));
        if (!string.IsNullOrWhiteSpace(industry)) sections.Add(copy.Render("industry", ("industry", Clean(industry))));
        sections.Add(copy.Render("voice", ("style", Clean(Optional(persona, "style") ?? "professional")),
            ("tone", Clean(Optional(persona, "tone") ?? "neutral")), ("verbosity", Clean(Optional(persona, "verbosity") ?? "concise"))));
        if (!string.IsNullOrWhiteSpace(agent.SystemPrompt))
        {
            sections.Add(agent.SystemPrompt);
            sections.Add(HelperSetupTemplates.OwnerBoundary);
        }
        if (catalogue.Entries.Count > 0)
        {
            if (catalogue.Entries.Any(entry => entry.Source == AgentToolSurfaceSources.Shell)) sections.Add(copy.Render("workspace"));
            if (connectors.Count > 0) sections.Add(copy.Render("connectors", ("connector_names", string.Join(", ", connectors.Select(Clean)))));
            sections.Add(copy.Render("approval"));
            sections.Add(copy.Render("network"));
        }
        sections.Add(copy.Render("external_information"));
        sections.Add(copy.Render("honesty"));
        if (!string.IsNullOrEmpty(providerGuidance) && catalogue.Entries.Count > 0) sections.Add(providerGuidance);
        if (!string.IsNullOrWhiteSpace(skills)) sections.Add(skills);
        return string.Join("\n\n", sections);
    }

    internal static EffectiveRuntimeGrounding Grounding(string locale, string zoneId, TimeProvider clock, HelperSetupTemplates copy)
    {
        DateTimeOffset utc = clock.GetUtcNow().ToUniversalTime();
        TimeZoneInfo? zone = RegionalSettings.Zone(zoneId);
        DateTimeOffset local = TimeZoneInfo.ConvertTime(utc, zone ?? TimeZoneInfo.Utc);
        string line = zone is null
            ? copy.Render("unknown_time", ("zone_status", string.IsNullOrWhiteSpace(zoneId) ? "unset" : "unrecognised"),
                ("utc_date", utc.ToString("dddd d MMMM yyyy, HH:mm", CultureInfo.InvariantCulture)))
            : copy.Render("time", ("local_time", local.ToString("dddd d MMMM yyyy, HH:mm", CultureInfo.InvariantCulture)),
                ("time_zone", zone.Id), ("utc_offset", local.ToString("zzz", CultureInfo.InvariantCulture)),
                ("utc_time", utc.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture)));
        return new(utc.ToString("O", CultureInfo.InvariantCulture), line, RegionalSettings.Culture(locale)?.Name ?? RegionalSettings.DefaultLocale, zone?.Id ?? "UTC");
    }

    internal static string Suffix(HelperSetupTemplates copy, string notes, GatewayUser? person, string source, EffectiveRuntimeGrounding time)
    {
        var parts = new List<string>();
        if (!string.IsNullOrWhiteSpace(notes)) parts.Add(notes);
        if (person is not null)
        {
            bool automated = source.ToUpperInvariant() is not ("WEB" or "CHAT" or "BROWSER" or "SLACK" or "TELEGRAM" or "CHANNEL" or "NARAD");
            string language = RegionalSettings.Culture(time.Locale)?.EnglishName ?? "English (United States)";
            parts.Add(copy.Render(automated ? "automated_person" : "person", ("person_name", Clean(person.DisplayName ?? person.Username)),
                ("person_role", person.Role == "admin" ? "an administrator" : "a member"),
                ("language", $"{language} ({time.Locale})"), ("execution_source", SourceLabel(source))));
        }
        parts.Add(time.CurrentLocal);
        return string.Join("\n\n", parts);
    }

    internal static string SourceLabel(string source) => source.ToUpperInvariant() switch
    {
        "AUTOPILOT" or "CRON" or "SCHEDULED" or "SCHEDULED_RUN" => "a scheduled run",
        "WORKFLOW" => "a workflow",
        "WORKFLOW_TEST" or "TEST" => "a test run",
        "AGENT_TOOL" or "AGENT_AS_TOOL" or "DELEGATED" or "AAAT" => "another helper",
        "HITL" or "APPROVAL" or "APPROVAL_RESUME" or "APPROVAL_CONTINUATION" or "CONTINUATION" => "an approval continuation",
        _ => "an automated task",
    };

    private static string? Optional(JsonObject persona, string key) => persona[key] is JsonValue value && value.TryGetValue(out string? text) && !string.IsNullOrWhiteSpace(text) ? text : null;

    [GeneratedRegex(@"[\s\p{Cc}\p{Cf}]+", RegexOptions.CultureInvariant)]
    private static partial Regex Whitespace();
}

internal sealed class HelperRunContextProvider(string suffix) : AIContextProvider
{
    protected override ValueTask<AIContext> ProvideAIContextAsync(InvokingContext context, CancellationToken cancellationToken = default)
        => ValueTask.FromResult(new AIContext { Instructions = suffix });
}
