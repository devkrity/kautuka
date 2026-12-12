using System.Reflection;

namespace Kautuka.Gateway.Infrastructure.Database;

internal static class SqliteEmbeddedSql
{
    public static readonly string GatewayCurrent = Load("baseline.current.sql");
    public static readonly string GatewayLegacy20261010 = Load("gateway-2026-10-10.1.sql");
    public static readonly string AgentMemorySearch = Load("agent-memory-search.sql");
    public static readonly string AgentMemorySkipped = Load("agent-memory-skipped.sql");
    public static readonly string AgentMemoryDeletedClaims = Load("agent-memory-deleted-claims.sql");
    public static readonly string AgentChatHistory = Load("agent-chat-history.sql");
    public static readonly string AgentHistorySharing = Load("agent-history-sharing.sql");
    public static readonly string AgentMemoryRevisions = Load("agent-memory-revisions.sql");
    public static readonly string AgentFactSharing = Load("agent-fact-sharing.sql");
    public static readonly string AgentStoreCurrent = Load("baseline.agent.current.sql") + "\n" + AgentMemorySearch + "\n" + AgentMemorySkipped + "\n" + AgentMemoryDeletedClaims + "\n" + AgentChatHistory + "\n" + AgentHistorySharing + "\n" + AgentMemoryRevisions + "\n" + AgentFactSharing;
    public static readonly string BaselineUsageV1 = Load("baseline.usage.v1.sql");

    private static string Load(string fileName)
    {
        Assembly assembly = typeof(SqliteEmbeddedSql).Assembly;
        string suffix = $".Database.Sql.{fileName}";
        string? resourceName = assembly
            .GetManifestResourceNames()
            .FirstOrDefault(name => name.EndsWith(suffix, StringComparison.Ordinal));

        if (resourceName is null)
        {
            throw new InvalidOperationException($"Embedded SQL resource '{fileName}' was not found.");
        }

        using Stream? stream = assembly.GetManifestResourceStream(resourceName);
        if (stream is null)
        {
            throw new InvalidOperationException($"Embedded SQL resource '{resourceName}' could not be opened.");
        }

        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }
}
