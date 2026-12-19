using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Configuration;

namespace Kautuka.IntegrationTests;

public sealed class AgentDefinitionReadTests
{
    [Fact]
    public void WarmReadsAvoidVectorMetadataWritesAndObserveChangesAndRecreation()
    {
        string root = Directory.CreateTempSubdirectory("kautuka-definition-read-").FullName;
        IConfiguration config = new ConfigurationBuilder().AddInMemoryCollection(
            new Dictionary<string, string?> { ["Kautuka:ContainerStateRoot"] = root }).Build();
        var store = new SqliteAgentDefinitionStore(config);
        const string key = "test-agent";
        long Save(string model) => store.SaveDefinition(key, new AgentDefinition
        {
            Id = key,
            Scope = GatewayOwnershipScopes.User,
            Enabled = true,
            Name = "Test",
            ModelId = model,
            SystemPrompt = string.Empty,
            SuperExecMode = "disabled",
        });

        try
        {
            long first = Save("original");
            string path = Path.Combine(root, "agents", key, "agent.db");
            using (var observer = new SqliteConnection(new SqliteConnectionStringBuilder
            {
                DataSource = path,
                Mode = SqliteOpenMode.ReadOnly,
                Pooling = false,
            }.ToString()))
            {
                observer.Open();
                using var version = observer.CreateCommand();
                version.CommandText = "PRAGMA data_version";
                object? before = version.ExecuteScalar();
                Assert.Equal("original", store.TryLoadLatestDefinition(key, out long loaded)?.ModelId);
                Assert.Equal(first, loaded);
                Assert.Equal(before, version.ExecuteScalar());
                long next = Save("updated");
                Assert.Equal("updated", store.TryLoadLatestDefinition(key, out loaded)?.ModelId);
                Assert.Equal(next, loaded);
                Assert.NotEqual(before, version.ExecuteScalar());
            }

            Assert.True(store.DeleteStore(key));
            Assert.Null(store.TryLoadLatestDefinition(key));
            Save("replacement");
            Assert.Equal("replacement", store.TryLoadLatestDefinition(key)?.ModelId);
        }
        finally
        {
            store.DeleteStore(key);
            Directory.Delete(root, recursive: true);
        }
    }
}
