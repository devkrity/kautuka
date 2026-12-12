using Kautuka.Gateway.Domain.Memory;

namespace Kautuka.IntegrationTests;

public sealed class ChatMemoryFollowUpTests
{
    [Theory]
    [InlineData("How does Erin May get around now?", "Erin May's transportation preference", "transportation")]
    [InlineData("What does Erin May use?", "Erin May's sketching medium", "sketching medium")]
    [InlineData("What about Erin Mayfield?", "Erin May's sketching medium", "")]
    [InlineData("What does Erin May like?", "Erin May's general preference", "")]
    public void OwnerComparisonUsesTheNamedSubjectsTopic(string previousQuestion, string title, string expected)
    {
        var fact = new GatewayMemoryFact("id", "agent", "helper", "owner", title, "A saved assertion", "routine",
            "model-extraction", 1, "now", "now")
        { SubjectKey = "named:Erin May" };
        Assert.Equal(expected, ChatMemoryAssembler.ComparisonTopic(previousQuestion, [fact]));
        Assert.Empty(ChatMemoryAssembler.ComparisonTopic(previousQuestion, [fact with { SubjectKey = "self" }]));
    }
}
