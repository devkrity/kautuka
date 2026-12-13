using Kautuka.Gateway.Domain.Memory;

namespace Kautuka.Gateway.Domain.Stores;

internal sealed class MemoryManagementService(GatewayState state, OrganizationDocumentIndex index)
{
    internal GatewayMemoryFact[] ListPersonal(string owner) => state.PersonalMemory.List(owner);

    internal bool? SavePersonalMemory(string agent, string owner, string id, string expected)
        => state.SavePersonalMemory(agent, owner, id, expected);

    internal bool UpdatePersonal(string owner, string id, string title, string content, string category, string expected)
        => state.PersonalMemory.Update(owner, id, title, content, category, expected);

    internal bool DeletePersonal(string owner, string id) => state.PersonalMemory.Delete(owner, id);

    internal HelperMemoryPreferences GetPreferences(string owner, string agent)
        => state.MemoryPreferences.Get(owner, agent);

    internal bool SavePreferences(string owner, string agent, HelperMemoryPreferences value, string? expected)
        => state.MemoryPreferences.Save(owner, agent, value, expected);

    internal bool SetHistorySharing(GatewaySession session, bool shared) => state.SetHistorySharing(session, shared);

    internal OrganizationNote[] ListNotes() => state.OrganizationKnowledge.List();

    internal OrganizationNote? PublishNote(string actor, string? id, string title, string content, int? revision)
        => state.OrganizationKnowledge.Publish(actor, id, title, content, revision);

    internal bool DeleteNote(string id, int revision) => state.OrganizationKnowledge.Delete(id, revision);

    internal OrganizationDocument[] Documents() => state.OrganizationKnowledge.Documents();

    internal bool CanParse(string extension)
    {
        var settings = state.SystemSettings;
        return settings.DocumentIngestionEnabled && settings.DocumentIngestionParseRequiredExtensions
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Any(e => e.TrimStart('.').Equals(extension.TrimStart('.'), StringComparison.OrdinalIgnoreCase));
    }

    internal OrganizationDocument? PublishDocument(string actor, string? id, int revision, string name,
        IReadOnlyList<OrganizationSection> sections, CancellationToken cancellationToken)
    {
        var saved = state.OrganizationKnowledge.PublishDocument(actor, id, revision, name, sections, cancellationToken);
        if (saved is not null) index.Invalidate();
        return saved;
    }

    internal bool WithdrawDocument(string id, int revision)
    {
        if (!state.OrganizationKnowledge.WithdrawDocument(id, revision)) return false;
        index.Invalidate();
        return true;
    }
}
