using Kautuka.Gateway.Domain.Execution;
using Kautuka.Gateway.Domain.Memory;
using Kautuka.Gateway.Domain.Sessions;

namespace Kautuka.IntegrationTests;

public sealed class ChannelExecutionSourceTests
{
    [Theory]
    [InlineData("telegram")]
    [InlineData("slack")]
    [InlineData("new-provider")]
    [InlineData("workflow")]
    public void OnlyTrustedChannelContextClassifiesProviderRequestsAsInteractive(string provider)
    {
        Assert.False(ExecutionSource.AllowsExplicitMemory(provider, null));
        Assert.False(ExecutionSource.RequiresBusySessionQueue(provider, null));
        var trusted = new ChannelExecutionContext(provider, "Example channel");
        Assert.True(ExecutionSource.AllowsExplicitMemory(provider, trusted));
        Assert.True(ExecutionSource.RequiresBusySessionQueue(provider, trusted));
        Assert.False(RetainedChatSearch.IsPrivateReply("channel", null));
    }

    [Theory]
    [InlineData("workflow")]
    [InlineData("workflow_test")]
    [InlineData("autopilot")]
    [InlineData("agent_tool")]
    [InlineData("unknown")]
    public void AutomatedAndUnknownSourcesKeepTheirExistingRestrictions(string source)
    {
        Assert.False(ExecutionSource.AllowsExplicitMemory(source, null));
        Assert.False(ExecutionSource.RequiresBusySessionQueue(source, null));
        Assert.False(ExecutionSource.IsDirectConversation(source));
    }

    [Theory]
    [InlineData("Telegram")]
    [InlineData("Slack")]
    [InlineData("New provider")]
    public void ChannelTitlesUseTrustedProviderDisplayName(string displayName)
    {
        var context = new ChannelExecutionContext("provider-key", displayName);
        Assert.Equal("[" + displayName + "] New Chat", new SessionTitleService().InitialTitle(context.Originator));
    }

    [Theory]
    [InlineData("telegram", "Telegram")]
    [InlineData("slack", "Slack")]
    public void HistoricalSessionOriginatorsKeepTheirStoredDisplayPrefix(string legacy, string display)
    {
        string title = new SessionTitleService().ResolveTitle("[" + display + "] New Chat", legacy, "agent", "helper",
            [new GatewayMessage("message", "user", "Plan the launch", DateTimeOffset.UtcNow.ToString("O"), false, null, null)]);
        Assert.Equal("[" + display + "] Plan the launch", title);
    }

    [Fact]
    public void HistoricalUnknownLabelsDoNotBecomeInteractiveAuthority()
    {
        Assert.Equal("Archive job", SessionTitleService.ResolvePrefix("archive job", "[Archive job] New Chat"));
        Assert.False(ExecutionSource.IsDirectConversation("archive job"));
        Assert.False(ExecutionSource.AllowsExplicitMemory("archive job", null));
        Assert.False(ExecutionSource.RequiresBusySessionQueue("archive job", null));
    }
}
