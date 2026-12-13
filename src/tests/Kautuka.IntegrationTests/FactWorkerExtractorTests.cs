using Kautuka.Gateway.Domain.Memory;

namespace Kautuka.IntegrationTests;

public sealed class FactWorkerExtractorTests
{
    [Fact]
    public async Task WorkerReturnsScopedCorrectionWithoutAssistantOrOtherOwnersText()
    {
        var original = new GatewayMemoryFact("prior", "agent", "helper", "owner", "Commute", "I take a tram to the café.",
            "preference", "model-extraction", 0.9, "", "")
        { SubjectKey = "self" };
        var other = original with { Id = "unrelated", OwnerUserId = "somebody-else", Content = "Private bike shed" };
        using var client = new ModelMemoryFactExtractorTests.RecordingChatClient("""
            {"memories":[{"title":"Commute","content":"I cycle to the café.","replaces":1,"subject":"self","evidence":"I cycle to the café.","previousValue":"tram","newValue":"cycle"}]}
            """);
        var facts = await new FactWorkerExtractor().ExtractAsync(client, "agent", "helper", "owner",
            "I cycle to the café.", "Private assistant detail", DateTimeOffset.UtcNow, [original, other], TestContext.Current.CancellationToken);
        var result = Assert.Single(facts);
        Assert.Equal("I cycle to the café.", result.Content);
        Assert.Same(original, result.Replaces);
        Assert.Equal("self", result.SubjectKey);
        Assert.Equal("I cycle to the café.", result.SourceQuote);
        Assert.Single(client.PromptHistory);
        Assert.DoesNotContain("Private bike shed", client.LastPrompt, StringComparison.Ordinal);
        Assert.DoesNotContain("Private assistant detail", client.LastPrompt, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("not JSON", "InvalidModelOutput")]
    [InlineData("""{"memories":[{"title":"Commute","content":"I cycle.","evidence":"PRIVATE unrelated quotation"}]}""", "MissingOwnerQuote")]
    public async Task WorkerReturnsOnlyTheSafeFailureReason(string response, string category)
    {
        using var client = new ModelMemoryFactExtractorTests.RecordingChatClient(response);
        var error = await Assert.ThrowsAsync<InvalidDataException>(() => new FactWorkerExtractor().ExtractAsync(client,
            "agent", "helper", "owner", "I cycle.", "", DateTimeOffset.UtcNow, cancellationToken: TestContext.Current.CancellationToken));
        Assert.Equal(category, FactWorkerErrors.Reason(error)?.ToString());
        Assert.DoesNotContain("PRIVATE", error.Message, StringComparison.Ordinal);
        Assert.Single(client.PromptHistory);
    }
}
