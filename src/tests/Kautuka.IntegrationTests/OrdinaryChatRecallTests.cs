namespace Kautuka.IntegrationTests;

public sealed class OrdinaryChatRecallTests
{
    [Fact]
    public void LocalHistoryFindsRequestedObjectsAcrossChatsAndRejectsUnrelatedLocations()
    {
        using var fixture = new ChatMemoryAssemblerTests.MemoryFixture();
        using var connection = fixture.Database.OpenCurrentConnection("studio");
        using var cmd = connection.CreateCommand();
        cmd.CommandText = """
            INSERT INTO runtime_sessions(id,target_type,target_id,owner_user_id,originator,created_at,updated_at)
            VALUES ('old','agent','studio','owner','chat','2026-01-01','2026-01-01'),
                   ('other','agent','studio','another-owner','chat','2026-01-01','2026-01-01'),
                   ('dest','agent','studio','owner','chat','2026-02-01','2026-02-01');
            INSERT INTO runtime_session_messages(session_id,sequence,message_id,message_json)
            SELECT id,1,'record-'||id,json_object('role','user','source','narad','internal',0,'compact',0,'content',
                CASE id WHEN 'old' THEN 'I get to my Thursday pottery class by tram. My friend Nia drives to hers. The studio keeps spare aprons in the teal cupboard by reception. We did first aid training. My kit needs repairs. I store spare batteries in the yellow drawer.'
                ELSE 'The first-aid kit at the studio is in a red cupboard.' END, 'timestamp','2026-01-01T12:00:00Z')
            FROM runtime_sessions WHERE id IN ('old','other');
            INSERT INTO history_shared_chats(session_id) VALUES('old');
            """;
        cmd.ExecuteNonQuery();
        IReadOnlyList<InjectedMemoryFact> Search(string query, bool automatic, bool shared = false)
            => fixture.Repository.SearchHistory("studio", "studio", "owner", "dest", query, automatic, sharedOnly: shared);
        foreach (bool automatic in new[] { true, false })
        {
            var apron = Assert.Single(Search("Where can I find a spare apron at the studio?", automatic));
            Assert.Equal("old", apron.SourceId);
            Assert.Equal("The studio keeps spare aprons in the teal cupboard by reception.", apron.Content);
            Assert.Empty(Search("Where is the first-aid kit at the studio?", automatic));
            Assert.Equal("I store spare batteries in the yellow drawer.", Assert.Single(Search("Where are spare batteries stored?", automatic)).Content);
            Assert.Contains("I store spare batteries", Assert.Single(Search("Where is a spare battery?", automatic)).Content, StringComparison.Ordinal);
            Assert.Contains("Nia drives", Assert.Single(Search("How does Nia get to her pottery class?", automatic)).Content, StringComparison.Ordinal);
        }
        Assert.Equal("The studio keeps spare aprons in the teal cupboard by reception.",
            Assert.Single(Search("Where can I find a spare apron at the studio?", automatic: true, shared: true)).Content);
        Assert.Empty(fixture.Repository.SearchHistory("studio", "studio", "owner", "dest", "studio",
            automatic: false, sharedOnly: true, originalQuestion: "Where is the first-aid kit at the studio?"));
        cmd.CommandText = "DELETE FROM history_shared_chats WHERE session_id='old'";
        cmd.ExecuteNonQuery();
        Assert.Empty(Search("Where can I find a spare apron at the studio?", automatic: true, shared: true));
        Assert.Empty(Search("How do I usually get to the violin class these days?", automatic: true));
        Assert.Contains("by tram", Assert.Single(Search("How do I usually get to pottery class these days?", automatic: true)).Content, StringComparison.Ordinal);
    }
}
