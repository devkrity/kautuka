using Narad.Contracts;

namespace Kautuka.Gateway.Domain.Execution;

internal interface IRuntimeEventHistoryReader
{
    IReadOnlyList<NaradPersistedEvent> ReadRootHistory(string rootRunId);

    IReadOnlyList<NaradPersistedEvent> ReadToolHistory(string rootRunId, string runId)
        => ReadRootHistory(rootRunId);

    IReadOnlyList<NaradPersistedEvent> ReadSessionHistory(string rootAgentId, string sessionId);
}
