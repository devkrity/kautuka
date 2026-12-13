using System.Text.Json;

using Kautuka.Gateway.Endpoints.Runtime;

namespace Kautuka.IntegrationTests;

public sealed class NaradRequestParsingTests
{
    [Fact]
    public void ExtractAssetIdsReadsDirectAssetIdList()
    {
        using JsonDocument document = JsonDocument.Parse("""
            {
              "message": "Review this file.",
              "assetIds": ["asset-1", "asset-2"]
            }
            """);

        IReadOnlyList<string> assetIds = NaradRequestParsing.ExtractAssetIds(document.RootElement);
        Assert.Equal(["asset-1", "asset-2"], assetIds);
    }

    [Fact]
    public void EmptyMessageIsAcceptedWhenExtractingUserMessage()
    {
        using JsonDocument document = JsonDocument.Parse("""{"message":"   "}""");

        NaradUserMessage? message = NaradRequestParsing.TryExtractUserMessage(document.RootElement);
        Assert.NotNull(message);
        Assert.Equal(string.Empty, message.Content);
    }

    [Fact]
    public void DirectMessageFieldIsPreferredOverMessagesArray()
    {
        using JsonDocument document = JsonDocument.Parse("""
            {
              "message": "direct",
              "messages": [{ "role": "user", "content": "ignored" }]
            }
            """);

        NaradUserMessage? message = NaradRequestParsing.TryExtractUserMessage(document.RootElement);
        Assert.NotNull(message);
        Assert.Equal("direct", message.Content);
    }

    [Fact]
    public void ExtractWorkspaceFilePathsReadsHashReferencesFromMessageText()
    {
        using JsonDocument document = JsonDocument.Parse("""
            {
              "message": "Summarize #reports/weekly notes.txt please"
            }
            """);

        IReadOnlyList<string> paths = NaradRequestParsing.ExtractWorkspaceFilePaths(document.RootElement);
        string[] variants = [.. NaradRequestParsing.GetWorkspaceFileCandidateVariants(paths.Single())];

        Assert.Equal(["reports/weekly notes.txt please"], paths);
        Assert.Contains("reports/weekly notes.txt", variants);
    }

    [Fact]
    public void PaletteInPromptPreservesMessageWithoutWorkspaceAttachments()
    {
        const string prompt = "Use our violet and amber colours, #582C83 and #FFB000.";
        using JsonDocument document = JsonDocument.Parse($$"""{"message":"{{prompt}}"}""");

        Assert.Empty(NaradRequestParsing.ExtractWorkspaceFilePaths(document.RootElement));
        Assert.Equal(prompt, NaradRequestParsing.TryExtractUserMessage(document.RootElement)?.Content);
    }

    [Fact]
    public void HexColorsInTextPartsDoNotHideFollowingWorkspaceReferences()
    {
        using JsonDocument document = JsonDocument.Parse("""
            {
              "messages": [{ "role":"user", "content":[
                {"type":"text","text":"#abc #report.txt"},
                {"type":"text","text":"(#aB09), [#12ac34] and #ff00FF80; see #reports/weekly notes.txt"}
              ] }]
            }
            """);

        Assert.Equal(["report.txt", "reports/weekly notes.txt"],
            NaradRequestParsing.ExtractWorkspaceFilePaths(document.RootElement));
    }

    [Fact]
    public void ExplicitAndHexPrefixedWorkspaceFilesStillResolve()
    {
        using JsonDocument document = JsonDocument.Parse("""
            {
              "workspaceFiles": ["abc", {"path":"FFAABB"}],
              "message": "#abc #/a123 #abc.txt #abcdef/weekly notes.txt #12345 #abcde12 #abc123XYZ"
            }
            """);

        Assert.Equal(["abc", "FFAABB", "a123", "abc.txt", "abcdef/weekly notes.txt", "12345", "abcde12", "abc123XYZ"],
            NaradRequestParsing.ExtractWorkspaceFilePaths(document.RootElement));
    }

    [Fact]
    public void OversizeMessageThrowsValidationException()
    {
        string huge = new('x', NaradRequestParsing.MaxMessageLength + 1);
        using JsonDocument document = JsonDocument.Parse($$"""{"message":"{{huge}}"}""");

        Assert.Throws<NaradRequestValidationException>(() => NaradRequestParsing.TryExtractUserMessage(document.RootElement));
    }
}
