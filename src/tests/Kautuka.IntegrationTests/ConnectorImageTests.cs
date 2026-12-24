using System.Text.Json;
using System.Text.Json.Nodes;

using Microsoft.Extensions.AI;

namespace Kautuka.IntegrationTests;

public sealed class ConnectorImageTests
{
    [Fact]
    public void ResultIdentitySeparatesCallsAndImagesNeverReplay()
    {
        static JsonObject Result() => (JsonObject)ConnectorImageChatClient.Extract(JsonNode.Parse("""
            {"content":[{"type":"text","text":"Kept"},{"type":"image","data_base64":"/9j/AAECAwQF","mime_type":"image/jpeg"}]}
            """))!;
        JsonObject first = Result();
        JsonObject second = Result();
        Assert.DoesNotContain("base64", first.ToJsonString(), StringComparison.Ordinal);
        Assert.Contains("Kept", first.ToJsonString(), StringComparison.Ordinal);
        first.Clear();
        first["savedFiles"] = new JsonArray("Final.pdf");
        ChatMessage a = new(ChatRole.Tool, [new FunctionResultContent("same", first)]);
        ChatMessage b = new(ChatRole.Tool, [new FunctionResultContent("same", second)]);
        Assert.Single(ConnectorImageChatClient.Attach([b], false));
        Assert.Single(ConnectorImageChatClient.Attach([b], true));
        List<ChatMessage> messages = ConnectorImageChatClient.Attach([a], true);
        Assert.Single(messages.Last().Contents.OfType<DataContent>());
        Assert.Single(ConnectorImageChatClient.Attach([a], true));
    }

    [Fact]
    public async Task OnlyTheFirstPictureTriggersDiscovery()
    {
        int calls = 0;
        using var model = new PictureModel();
        using var client = new ConnectorImageChatClient(model, _ =>
        {
            calls++;
            return ValueTask.FromResult(true);
        });
        var ct = TestContext.Current.CancellationToken;
        await client.GetResponseAsync("text only", cancellationToken: ct);
        Assert.Equal(0, calls);
        for (int i = 0; i < 2; i++)
        {
            var result = ConnectorImageChatClient.Extract(JsonNode.Parse("""
                {"content":[{"type":"image","data_base64":"/9j/AAECAwQF","mime_type":"image/jpeg"}]}
                """));
            var response = await client.GetResponseAsync(
                [new ChatMessage(ChatRole.Tool, [new FunctionResultContent("picture", result)])], cancellationToken: ct);
            Assert.Equal("received", response.Messages.Last().Text);
        }
        Assert.Equal(1, calls);
    }

    [Fact]
    public async Task McpFunctionContinuationReceivesImageWithoutPersistingBinary()
    {
        using JsonDocument schema = JsonDocument.Parse("""{"type":"object","properties":{}}""");
        var tool = new Kautuka.Gateway.Infrastructure.Agents.McpProxyAIFunction(
            "get_picture", "Return picture", schema.RootElement,
            (_, _) => ValueTask.FromResult<object?>(ConnectorImageChatClient.Extract(JsonNode.Parse("""
                {"content":[{"type":"image","data_base64":"/9j/AAECAwQF","mime_type":"image/jpeg"}]}
                """))));
        using var model = new PictureModel();
        using var client = new FunctionInvokingChatClient(new ConnectorImageChatClient(model, _ => ValueTask.FromResult(true)));
        ChatResponse result = await client.GetResponseAsync(
            [new ChatMessage(ChatRole.User, "test")], new ChatOptions { Tools = [tool] }, TestContext.Current.CancellationToken);
        Assert.Equal("received", result.Messages.Last().Text);
        Assert.Empty(result.Messages.SelectMany(m => m.Contents).OfType<DataContent>());
    }

    private sealed class PictureModel : IChatClient
    {
        public Task<ChatResponse> GetResponseAsync(IEnumerable<ChatMessage> messages, ChatOptions? options = null,
            CancellationToken cancellationToken = default)
        {
            List<ChatMessage> list = messages.ToList();
            if (list.Count == 1)
                return Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant,
                    [new FunctionCallContent("id", "get_picture", new Dictionary<string, object?>())])));
            Assert.Single(list.Last().Contents.OfType<DataContent>());
            return Task.FromResult(new ChatResponse(new ChatMessage(ChatRole.Assistant, "received")));
        }

        public IAsyncEnumerable<ChatResponseUpdate> GetStreamingResponseAsync(IEnumerable<ChatMessage> messages,
            ChatOptions? options = null, CancellationToken cancellationToken = default) => throw new NotSupportedException();

        public object? GetService(Type serviceType, object? serviceKey = null) => null;

        public void Dispose() { }
    }
}
