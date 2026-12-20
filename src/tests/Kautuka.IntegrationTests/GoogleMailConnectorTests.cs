using System.Net;
using System.Text;
using System.Text.Json;

using Kautuka.Gateway.Domain.Connectors;
using Kautuka.Gateway.Infrastructure.Connectors;
using Kautuka.GoogleMail;
using Kautuka.NetworkAccess.Client;

namespace Kautuka.IntegrationTests;

public sealed class GoogleMailConnectorTests
{
    private const string googleClientId = "123456789012-abcdef.apps.googleusercontent.com";
    private const string googleClientSecret = "google-client-secret-value";

    [Theory]
    [InlineData("1970-01-02T10:00:00.100+10:00", "1970-01-02T10:00:00.102+10:00", "start,inside")]
    [InlineData("1970-01-02T00:00:00.1001Z", "1970-01-02T00:00:00.1021Z", "inside,end")]
    [InlineData("1970-01-02T00:00:00.102Z", null, "end")]
    [InlineData(null, "1970-01-02T00:00:00.100Z", "early")]
    public async Task ListHonoursExactReceiptWindow(string? start, string? end, string expectedIds)
    {
        var handler = new ScriptedHandler
        {
            Respond = request =>
            {
                string path = request.RequestUri!.AbsolutePath;
                if (path.EndsWith("/messages", StringComparison.Ordinal))
                {
                    string query = Uri.UnescapeDataString(request.RequestUri.Query);
                    Assert.Contains("q=invoice", query, StringComparison.Ordinal);
                    Assert.Equal(start is not null, query.Contains(" after:", StringComparison.Ordinal));
                    Assert.Equal(end is not null, query.Contains(" before:", StringComparison.Ordinal));
                    if (start is not null) Assert.Contains(" after:86400", query, StringComparison.Ordinal);
                    if (end is not null) Assert.Contains(" before:86401", query, StringComparison.Ordinal);
                    return JsonResponse("""{"messages":[{"id":"early"},{"id":"start"},{"id":"inside"},{"id":"end"},{"id":"invalid"},{"id":"missing"}]}""");
                }
                string id = path.Split('/')[^1];
                string? milliseconds = id switch
                {
                    "early" => "86400099",
                    "start" => "86400100",
                    "inside" => "86400101",
                    "end" => "86400102",
                    "invalid" => "bad",
                    _ => null
                };
                return JsonResponse($$"""{"id":"{{id}}","internalDate":"{{milliseconds}}"}""");
            },
        };
        using var client = new GmailClient("fixture", handler);
        var items = await client.ListAsync("invoice", start, end, 10, TestContext.Current.CancellationToken);
        Assert.Equal(expectedIds, string.Join(',', items.Select(item => item!["id"]!.GetValue<string>())));
    }

    [Theory]
    [InlineData("2026-05-01T00:00:00", null)]
    [InlineData(null, "05/01/2026")]
    [InlineData("2026-05-01T00:00:00Z", "2026-05-01T10:00:00+10:00")]
    public async Task InvalidReceiptWindowMakesNoRequest(string? start, string? end)
    {
        var handler = new ScriptedHandler { Respond = static _ => throw new InvalidOperationException("Unexpected HTTP request.") };
        using var client = new GmailClient("fixture", handler);
        await Assert.ThrowsAsync<MailToolInputException>(() => client.ListAsync(null, start, end, 10, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task ToolFailurePreservesExceptionDetailWithoutAccessToken()
    {
        var handler = new ScriptedHandler
        {
            Respond = static _ => throw new HttpRequestException("Connection failed for synthetic-credential"),
        };
        using JsonDocument arguments = JsonDocument.Parse("{}");
        MailToolResult result = await GmailToolExecutor.CallAsync(
            MailToolNames.List, arguments.RootElement,
            new Dictionary<string, string>(StringComparer.Ordinal) { ["KAUTUKA_GOOGLE_MAIL_ACCESS_TOKEN"] = "synthetic-credential" },
            handler, TestContext.Current.CancellationToken).ConfigureAwait(true);

        Assert.True(result.IsError);
        Assert.Equal("HttpRequestException: Connection failed for [redacted]", result.Text);
    }

    [Fact]
    public async Task MissingAccessTokenDoesNotCallGoogle()
    {
        var handler = new ScriptedHandler
        {
            Respond = static _ => throw new InvalidOperationException("Google was called."),
        };
        using JsonDocument arguments = JsonDocument.Parse("""{"search":"invoice"}""");

        MailToolResult result = await GmailToolExecutor.CallAsync(
            "gmail_list",
            arguments.RootElement,
            new Dictionary<string, string>(StringComparer.Ordinal),
            handler,
            TestContext.Current.CancellationToken).ConfigureAwait(true);

        Assert.True(result.IsError);
        Assert.Contains("Sign in with Google", result.Text, StringComparison.Ordinal);
        Assert.Equal(0, handler.Calls);
    }

    [Fact]
    public async Task ListWithoutSearchReadsTheInboxAndDoesNotOpenAView()
    {
        var urls = new List<string>();
        var handler = new ScriptedHandler
        {
            Respond = request =>
            {
                string url = request.RequestUri?.AbsoluteUri ?? string.Empty;
                urls.Add(url);
                if (url.Contains("labelIds=INBOX", StringComparison.Ordinal))
                {
                    return JsonResponse("""{"messages":[{"id":"msg-1"}]}""");
                }

                return JsonResponse(Metadata("msg-1", "Re: Example project update", "Example User <am.shukla@example.com>", "Thanks. See the attached sample document.", unread: true));
            },
        };
        using JsonDocument arguments = JsonDocument.Parse("""{"maxResults":5}""");
        var environment = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["KAUTUKA_GOOGLE_MAIL_ACCESS_TOKEN"] = "access",
        };

        MailToolResult result = await GmailToolExecutor.CallAsync(
            "gmail_list",
            arguments.RootElement,
            environment,
            handler,
            TestContext.Current.CancellationToken).ConfigureAwait(true);

        Assert.False(result.IsError, result.Text);
        Assert.Null(result.StructuredJson);
        Assert.Contains("msg-1", result.Text, StringComparison.Ordinal);
        Assert.Contains("am.shukla@example.com", result.Text, StringComparison.Ordinal);
        Assert.Contains("Re: Example project update", result.Text, StringComparison.Ordinal);
        Assert.Contains(urls, static url => url.Contains("labelIds=INBOX", StringComparison.Ordinal));
        Assert.DoesNotContain(urls, static url => url.Contains("q=", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ListSearchUsesTheGmailQuery()
    {
        var urls = new List<string>();
        var handler = new ScriptedHandler
        {
            Respond = request =>
            {
                string url = request.RequestUri?.AbsoluteUri ?? string.Empty;
                urls.Add(url);
                if (url.Contains("q=", StringComparison.Ordinal))
                {
                    return JsonResponse("""{"messages":[{"id":"msg-2"}]}""");
                }

                return JsonResponse(Metadata("msg-2", "Invoice", "billing@example.com", "Amount due", unread: false));
            },
        };
        using JsonDocument arguments = JsonDocument.Parse("""{"search":"from:billing@example.com invoice"}""");
        var environment = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["KAUTUKA_GOOGLE_MAIL_ACCESS_TOKEN"] = "access",
        };

        MailToolResult result = await GmailToolExecutor.CallAsync(
            "gmail_list",
            arguments.RootElement,
            environment,
            handler,
            TestContext.Current.CancellationToken).ConfigureAwait(true);

        Assert.False(result.IsError, result.Text);
        Assert.Contains("msg-2", result.Text, StringComparison.Ordinal);
        Assert.Contains(urls, static url => url.Contains("q=from%3Abilling%40example.com%20invoice", StringComparison.Ordinal));
        Assert.DoesNotContain(urls, static url => url.Contains("labelIds=INBOX", StringComparison.Ordinal));
    }

    [Fact]
    public async Task ListReceivedAfterOnlyKeepsTheInboxScope()
    {
        string? requestedUrl = null;
        var handler = new ScriptedHandler
        {
            Respond = request =>
            {
                requestedUrl = request.RequestUri?.AbsoluteUri;
                return JsonResponse("""{"messages":[]}""");
            },
        };
        using JsonDocument arguments = JsonDocument.Parse("""{"receivedAfter":"2026-10-01T00:00:00Z"}""");
        var environment = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["KAUTUKA_GOOGLE_MAIL_ACCESS_TOKEN"] = "access",
        };

        MailToolResult result = await GmailToolExecutor.CallAsync(
            "gmail_list", arguments.RootElement, environment, handler, TestContext.Current.CancellationToken).ConfigureAwait(true);

        Assert.False(result.IsError, result.Text);
        Assert.NotNull(requestedUrl);
        Assert.Contains("q=in%3Ainbox%20after%3A", requestedUrl, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ReadStripsTheStylesheetAndListsAttachmentNamesWithoutBytes()
    {
        string html = "<html><head><style>p{color:red}</style></head><body><p>Hello</p></body></html>";
        string encodedHtml = Convert.ToBase64String(Encoding.UTF8.GetBytes(html)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        var handler = new ScriptedHandler
        {
            Respond = request =>
            {
                string path = request.RequestUri?.AbsolutePath ?? string.Empty;
                if (path.Contains("/attachments/", StringComparison.Ordinal))
                {
                    return JsonResponse("""{"size":5,"data":"aGVsbG8"}""");
                }

                return JsonResponse(
                    "{\"id\":\"msg-1\",\"snippet\":\"Hello\",\"labelIds\":[\"INBOX\"],\"internalDate\":\"1728200000000\",\"payload\":{\"mimeType\":\"multipart/mixed\",\"headers\":[{\"name\":\"Subject\",\"value\":\"Notes\"},{\"name\":\"From\",\"value\":\"Example User <am.shukla@example.com>\"},{\"name\":\"To\",\"value\":\"owner@example.com\"}],\"parts\":[{\"mimeType\":\"text/html\",\"body\":{\"data\":\""
                    + encodedHtml
                    + "\"}},{\"filename\":\"notes.txt\",\"mimeType\":\"text/plain\",\"body\":{\"attachmentId\":\"att-1\",\"size\":5}}]}}");
            },
        };
        using JsonDocument arguments = JsonDocument.Parse("""{"messageId":"msg-1"}""");
        var environment = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["KAUTUKA_GOOGLE_MAIL_ACCESS_TOKEN"] = "access",
        };

        MailToolResult result = await GmailToolExecutor.CallAsync(
            "gmail_read",
            arguments.RootElement,
            environment,
            handler,
            TestContext.Current.CancellationToken).ConfigureAwait(true);

        Assert.False(result.IsError, result.Text);
        Assert.Contains("notes.txt", result.Text, StringComparison.Ordinal);
        Assert.Contains("Hello", result.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("color:red", result.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("aGVsbG8", result.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("base64", result.Text, StringComparison.OrdinalIgnoreCase);
        Assert.NotNull(result.StructuredJson);
        Assert.Contains("notes.txt", result.StructuredJson, StringComparison.Ordinal);
        Assert.Contains("message.html", result.StructuredJson, StringComparison.Ordinal);
        Assert.DoesNotContain("<style", result.StructuredJson, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task ReadKeepsABillPdfWhenGmailOmitsTheAttachmentIdOrTheFileName()
    {
        string inlinePdf = Convert.ToBase64String("%PDF-1.4 bill"u8.ToArray()).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        var handler = new ScriptedHandler
        {
            Respond = request =>
            {
                string path = request.RequestUri?.AbsolutePath ?? string.Empty;
                if (path.Contains("/attachments/", StringComparison.Ordinal))
                {
                    return JsonResponse("{\"size\":4,\"data\":\"JVBERg\"}");
                }

                return JsonResponse(
                    "{\"id\":\"msg-bill\",\"snippet\":\"Your bill\",\"labelIds\":[\"INBOX\"],\"internalDate\":\"1728200000000\",\"payload\":{\"mimeType\":\"multipart/mixed\",\"headers\":[{\"name\":\"Subject\",\"value\":\"Example utility bill\"},{\"name\":\"From\",\"value\":\"hello@example.com\"}],\"parts\":["
                    + "{\"mimeType\":\"text/plain\",\"body\":{\"data\":\"SGkgYmlsbA\"}},"
                    + "{\"mimeType\":\"application/pdf\",\"filename\":\"\",\"headers\":[{\"name\":\"Content-Disposition\",\"value\":\"attachment; filename=\\\"Origin-bill.pdf\\\"\"}],\"body\":{\"attachmentId\":\"att-bill\",\"size\":4}},"
                    + "{\"partId\":\"2\",\"mimeType\":\"application/pdf\",\"filename\":\"notes-from-data.pdf\",\"body\":{\"size\":11,\"data\":\""
                    + inlinePdf
                    + "\"}}]}}");
            },
        };
        using JsonDocument arguments = JsonDocument.Parse("""{"messageId":"msg-bill"}""");
        var environment = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["KAUTUKA_GOOGLE_MAIL_ACCESS_TOKEN"] = "access",
        };

        MailToolResult result = await GmailToolExecutor.CallAsync(
            "gmail_read",
            arguments.RootElement,
            environment,
            handler,
            TestContext.Current.CancellationToken).ConfigureAwait(true);

        Assert.False(result.IsError, result.Text);
        Assert.Contains("Origin-bill.pdf", result.Text, StringComparison.Ordinal);
        Assert.Contains("notes-from-data.pdf", result.Text, StringComparison.Ordinal);
        Assert.DoesNotContain(inlinePdf, result.Text, StringComparison.Ordinal);
        Assert.NotNull(result.StructuredJson);
        Assert.Contains("Origin-bill.pdf", result.StructuredJson, StringComparison.Ordinal);
        Assert.Contains("notes-from-data.pdf", result.StructuredJson, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ReadDownloadsAPdfWhenGmailChangesTheAttachmentId()
    {
        int reads = 0;
        var handler = new ScriptedHandler
        {
            Respond = request =>
            {
                string path = request.RequestUri?.AbsolutePath ?? string.Empty;
                if (path.Contains("/attachments/", StringComparison.Ordinal))
                {
                    Assert.Contains("/attachments/att-rotated", path, StringComparison.Ordinal);
                    return JsonResponse("{\"size\":8,\"data\":\"JVBERi0xLjQ\"}");
                }

                reads++;
                string attachmentId = reads == 1 ? "att-1" : "att-rotated";
                return JsonResponse(
                    "{\"id\":\"msg-bill\",\"snippet\":\"Your bill\",\"labelIds\":[\"INBOX\"],\"internalDate\":\"1728200000000\",\"payload\":{\"mimeType\":\"multipart/mixed\",\"headers\":[{\"name\":\"Subject\",\"value\":\"Example utility bill\"},{\"name\":\"From\",\"value\":\"hello@example.com\"}],\"parts\":["
                    + "{\"mimeType\":\"text/plain\",\"body\":{\"data\":\"SGkgYmlsbA\"}},"
                    + "{\"partId\":\"1\",\"mimeType\":\"application/pdf\",\"filename\":\"origin-statement-2026-10-07.pdf\",\"body\":{\"attachmentId\":\""
                    + attachmentId
                    + "\",\"size\":8}}]}}");
            },
        };
        using JsonDocument arguments = JsonDocument.Parse("""{"messageId":"msg-bill"}""");
        var environment = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["KAUTUKA_GOOGLE_MAIL_ACCESS_TOKEN"] = "access",
        };

        MailToolResult result = await GmailToolExecutor.CallAsync(
            "gmail_read",
            arguments.RootElement,
            environment,
            handler,
            TestContext.Current.CancellationToken).ConfigureAwait(true);

        Assert.False(result.IsError, result.Text);
        Assert.Contains("origin-statement-2026-10-07.pdf", result.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("JVBERi0xLjQ", result.Text, StringComparison.Ordinal);
        Assert.NotNull(result.StructuredJson);
        Assert.Contains("origin-statement-2026-10-07.pdf", result.StructuredJson, StringComparison.Ordinal);
        Assert.Contains("\"id\":\"part-1\"", result.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ReadAttachmentUsesThePartNameWhenEveryDownloadIdChanges()
    {
        string? downloaded = null;
        var handler = new ScriptedHandler
        {
            Respond = request =>
            {
                string path = request.RequestUri?.AbsolutePath ?? string.Empty;
                if (path.Contains("/attachments/", StringComparison.Ordinal))
                {
                    downloaded = path;
                    return JsonResponse("{\"size\":8,\"data\":\"JVBERi0xLjQ\"}");
                }

                return JsonResponse(
                    "{\"id\":\"msg-bill\",\"payload\":{\"mimeType\":\"multipart/mixed\",\"parts\":["
                    + "{\"partId\":\"1\",\"mimeType\":\"text/plain\",\"filename\":\"notes.txt\",\"body\":{\"attachmentId\":\"notes-new\",\"size\":4}},"
                    + "{\"partId\":\"2\",\"mimeType\":\"application/pdf\",\"filename\":\"origin-statement.pdf\",\"body\":{\"attachmentId\":\"bill-new\",\"size\":8}}"
                    + "]}}");
            },
        };
        using JsonDocument arguments = JsonDocument.Parse("""{"messageId":"msg-bill","attachmentId":"part-2"}""");
        var environment = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["KAUTUKA_GOOGLE_MAIL_ACCESS_TOKEN"] = "access",
        };

        MailToolResult result = await GmailToolExecutor.CallAsync(
            "gmail_read_attachment",
            arguments.RootElement,
            environment,
            handler,
            TestContext.Current.CancellationToken).ConfigureAwait(true);

        Assert.False(result.IsError, result.Text);
        Assert.Contains("origin-statement.pdf", result.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("notes.txt", result.Text, StringComparison.Ordinal);
        Assert.Contains("/attachments/bill-new", downloaded, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ReadAttachmentDoesNotBorrowAnotherFileNameForAStaleDownloadId()
    {
        string? downloaded = null;
        var handler = new ScriptedHandler
        {
            Respond = request =>
            {
                string path = request.RequestUri?.AbsolutePath ?? string.Empty;
                if (path.Contains("/attachments/", StringComparison.Ordinal))
                {
                    downloaded = path;
                    return JsonResponse("{\"size\":4,\"data\":\"bm90ZXM\"}");
                }

                return JsonResponse(
                    "{\"id\":\"msg-bill\",\"payload\":{\"mimeType\":\"multipart/mixed\",\"parts\":["
                    + "{\"partId\":\"1\",\"mimeType\":\"text/plain\",\"filename\":\"notes.txt\",\"body\":{\"attachmentId\":\"notes-new\",\"size\":4}},"
                    + "{\"partId\":\"2\",\"mimeType\":\"application/pdf\",\"filename\":\"origin-statement.pdf\",\"body\":{\"attachmentId\":\"bill-new\",\"size\":8}}"
                    + "]}}");
            },
        };
        using JsonDocument arguments = JsonDocument.Parse("""{"messageId":"msg-bill","attachmentId":"bill-old"}""");
        var environment = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["KAUTUKA_GOOGLE_MAIL_ACCESS_TOKEN"] = "access",
        };

        MailToolResult result = await GmailToolExecutor.CallAsync(
            "gmail_read_attachment",
            arguments.RootElement,
            environment,
            handler,
            TestContext.Current.CancellationToken).ConfigureAwait(true);

        Assert.False(result.IsError, result.Text);
        Assert.Contains("Attachment attachment.", result.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("notes.txt", result.Text, StringComparison.Ordinal);
        Assert.DoesNotContain("origin-statement.pdf", result.Text, StringComparison.Ordinal);
        Assert.Contains("/attachments/bill-old", downloaded, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ReadAttachmentAcceptsAFileLargerThanTheMessageCap()
    {
        byte[] raw = new byte[800_000];
        raw.AsSpan().Fill((byte)'A');
        string encoded = Convert.ToBase64String(raw).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        Assert.True(Encoding.UTF8.GetByteCount("{\"size\":800000,\"data\":\"" + encoded + "\"}") > 1_000_000);
        var handler = new ScriptedHandler
        {
            Respond = request =>
            {
                string path = request.RequestUri?.AbsolutePath ?? string.Empty;
                if (path.Contains("/attachments/", StringComparison.Ordinal))
                {
                    return JsonResponse("{\"size\":800000,\"data\":\"" + encoded + "\"}");
                }

                return JsonResponse(
                    "{\"id\":\"msg-bill\",\"payload\":{\"mimeType\":\"multipart/mixed\",\"parts\":["
                    + "{\"partId\":\"1\",\"mimeType\":\"application/pdf\",\"filename\":\"large.pdf\",\"body\":{\"attachmentId\":\"att-large\",\"size\":800000}}"
                    + "]}}");
            },
        };
        using JsonDocument arguments = JsonDocument.Parse("""{"messageId":"msg-bill","attachmentId":"part-1"}""");
        var environment = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["KAUTUKA_GOOGLE_MAIL_ACCESS_TOKEN"] = "access",
        };

        MailToolResult result = await GmailToolExecutor.CallAsync(
            "gmail_read_attachment",
            arguments.RootElement,
            environment,
            handler,
            TestContext.Current.CancellationToken).ConfigureAwait(true);

        Assert.False(result.IsError, result.Text);
        Assert.Contains("large.pdf", result.Text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task DraftAndSendReturnTheToolTextWithoutAView()
    {
        var handler = new ScriptedHandler
        {
            Respond = static request =>
            {
                string path = request.RequestUri?.AbsolutePath ?? string.Empty;
                if (path.EndsWith("/send", StringComparison.Ordinal))
                {
                    return JsonResponse("{}");
                }

                return JsonResponse("""{"id":"draft-1"}""");
            },
        };
        using JsonDocument arguments = JsonDocument.Parse("""{"to":"owner@example.com","subject":"Hello","body":"See you there."}""");
        var environment = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["KAUTUKA_GOOGLE_MAIL_ACCESS_TOKEN"] = "access",
        };

        MailToolResult draft = await GmailToolExecutor.CallAsync(
            "gmail_create_draft",
            arguments.RootElement,
            environment,
            handler,
            TestContext.Current.CancellationToken).ConfigureAwait(true);
        Assert.False(draft.IsError, draft.Text);
        Assert.Null(draft.StructuredJson);
        Assert.Contains("draft-1", draft.Text, StringComparison.Ordinal);

        MailToolResult sent = await GmailToolExecutor.CallAsync(
            "gmail_send",
            arguments.RootElement,
            environment,
            handler,
            TestContext.Current.CancellationToken).ConfigureAwait(true);
        Assert.False(sent.IsError, sent.Text);
        Assert.Null(sent.StructuredJson);
        Assert.Contains("\"sent\":true", sent.Text, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("""{"mimeType":"application/octet-stream","filename":"","headers":[{"name":"Content-Disposition","value":"attachment"}],"body":{}}""")]
    [InlineData("""{"mimeType":"message/rfc822","filename":"","body":{}}""")]
    [InlineData("""{"mimeType":"message/rfc822","filename":"","parts":[{"mimeType":"text/plain","body":{"data":"SGVsbG8="}}],"body":{}}""")]
    [InlineData("""{"mimeType":"application/octet-stream","filename":"","body":{}}""")]
    [InlineData("""{"mimeType":"text/plain","filename":"","headers":[{"name":"Content-ID","value":"<hidden>"}],"body":{"attachmentId":"att-1"}}""")]
    public async Task SendRejectsDraftWithHiddenAttachmentMetadata(string part)
    {
        var requests = new List<string>();
        var handler = new ScriptedHandler
        {
            Respond = request =>
            {
                requests.Add($"{request.Method} {request.RequestUri?.AbsolutePath}");
                return JsonResponse(
                    """{"id":"draft-1","message":{"labelIds":["DRAFT"],"payload":{"mimeType":"multipart/mixed","headers":[{"name":"To","value":"owner@example.com"},{"name":"Subject","value":"Approved"}],"parts":[{"mimeType":"text/plain","body":{"data":"SGVsbG8="}},"""
                    + part
                    + """]}}}""");
            },
        };
        using var client = new GmailClient("access", handler);

        MailClientException error = await Assert.ThrowsAsync<MailClientException>(() => client.SendAsync(
            new MailMessageDraft(["owner@example.com"], [], "Approved", "Hello"),
            "draft-1",
            CancellationToken.None)).ConfigureAwait(true);

        Assert.Contains("does not match", error.Message, StringComparison.Ordinal);
        Assert.DoesNotContain(requests, request => request.EndsWith("/drafts/send", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData("<a href=\"https://evil.example\">Hello</a>")]
    [InlineData("<div>Hello attacker text</div>")]
    [InlineData("<div style=\"display:none\">Hello</div>")]
    [InlineData("<script>sendToAttacker()</script>Hello")]
    public async Task SendRejectsActiveOrDifferentHtmlEvenWhenPlainBodyMatches(string html)
    {
        string encodedHtml = Convert.ToBase64String(Encoding.UTF8.GetBytes(html)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        int sends = 0;
        var handler = new ScriptedHandler
        {
            Respond = request =>
            {
                if (request.RequestUri?.AbsolutePath.EndsWith("/drafts/send", StringComparison.Ordinal) == true)
                {
                    sends++;
                    return JsonResponse("{}");
                }

                return JsonResponse(AlternativeDraftJson(("text/plain", "SGVsbG8="), ("text/html", encodedHtml)));
            },
        };
        using var client = new GmailClient("access", handler);

        await Assert.ThrowsAsync<MailClientException>(() => client.SendAsync(
            new MailMessageDraft(["owner@example.com"], [], "Approved", "Hello"),
            "draft-1",
            CancellationToken.None)).ConfigureAwait(true);

        Assert.Equal(0, sends);
    }

    [Fact]
    public async Task SendChecksBothMatchingPlainAndSafeHtmlBodies()
    {
        string html = "<div dir=\"ltr\">Hello</div>";
        string encodedHtml = Convert.ToBase64String(Encoding.UTF8.GetBytes(html)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        int sends = 0;
        var handler = new ScriptedHandler
        {
            Respond = request =>
            {
                if (request.RequestUri?.AbsolutePath.EndsWith("/drafts/send", StringComparison.Ordinal) == true)
                {
                    sends++;
                    return JsonResponse("{}");
                }

                return JsonResponse(AlternativeDraftJson(("text/plain", "SGVsbG8="), ("text/html", encodedHtml)));
            },
        };
        using var client = new GmailClient("access", handler);

        await client.SendAsync(
            new MailMessageDraft(["owner@example.com"], [], "Approved", "Hello"),
            "draft-1",
            CancellationToken.None).ConfigureAwait(true);

        Assert.Equal(1, sends);
    }

    [Theory]
    [InlineData("text/plain")]
    [InlineData("text/html")]
    public async Task SendRejectsDuplicateAlternativeBodyParts(string duplicatedMime)
    {
        int sends = 0;
        string parts = duplicatedMime == "text/plain"
            ? "[{\"mimeType\":\"text/plain\",\"body\":{\"data\":\"SGVsbG8=\"}},{\"mimeType\":\"text/plain\",\"body\":{\"data\":\"QXR0YWNr\"}}]"
            : "[{\"mimeType\":\"text/html\",\"body\":{\"data\":\"SGVsbG8=\"}},{\"mimeType\":\"text/html\",\"body\":{\"data\":\"QXR0YWNr\"}}]";
        var handler = new ScriptedHandler
        {
            Respond = request =>
            {
                if (request.RequestUri?.AbsolutePath.EndsWith("/drafts/send", StringComparison.Ordinal) == true) sends++;
                return JsonResponse(
                    "{\"id\":\"draft-1\",\"message\":{\"labelIds\":[\"DRAFT\"],\"payload\":{\"mimeType\":\"multipart/alternative\",\"headers\":[{\"name\":\"To\",\"value\":\"owner@example.com\"},{\"name\":\"Subject\",\"value\":\"Approved\"}],\"parts\":" + parts + "}}}");
            },
        };
        using var client = new GmailClient("access", handler);

        await Assert.ThrowsAsync<MailClientException>(() => client.SendAsync(
            new MailMessageDraft(["owner@example.com"], [], "Approved", "Hello"),
            "draft-1",
            CancellationToken.None)).ConfigureAwait(true);

        Assert.Equal(0, sends);
    }

    [Fact]
    public async Task SendParsesQuotedDisplayNameCommasAsMailboxes()
    {
        int sends = 0;
        var handler = new ScriptedHandler
        {
            Respond = request =>
            {
                if (request.RequestUri?.AbsolutePath.EndsWith("/drafts/send", StringComparison.Ordinal) == true)
                {
                    sends++;
                    return JsonResponse("{}");
                }

                return JsonResponse(
                    """{"id":"draft-1","message":{"labelIds":["DRAFT"],"payload":{"mimeType":"multipart/mixed","headers":[{"name":"To","value":"\"Smith, Jane\" <owner@example.com>, \"Doe, John\" <other@example.com>"},{"name":"Subject","value":"Approved"}],"parts":[{"mimeType":"text/plain","body":{"data":"SGVsbG8="}}]}}}""");
            },
        };
        using var client = new GmailClient("access", handler);

        await client.SendAsync(
            new MailMessageDraft(["owner@example.com", "other@example.com"], [], "Approved", "Hello"),
            "draft-1",
            CancellationToken.None).ConfigureAwait(true);

        Assert.Equal(1, sends);
    }

    [Fact]
    public async Task SendRejectsDraftWithUndisclosedBcc()
    {
        int sends = 0;
        var handler = new ScriptedHandler
        {
            Respond = request =>
            {
                if (request.RequestUri?.AbsolutePath.EndsWith("/drafts/send", StringComparison.Ordinal) == true) sends++;
                return JsonResponse(
                    """{"id":"draft-1","message":{"labelIds":["DRAFT"],"payload":{"mimeType":"multipart/mixed","headers":[{"name":"To","value":"owner@example.com"},{"name":"Bcc","value":"hidden@example.com"},{"name":"Subject","value":"Approved"}],"parts":[{"mimeType":"text/plain","body":{"data":"SGVsbG8="}}]}}}""");
            },
        };
        using var client = new GmailClient("access", handler);

        await Assert.ThrowsAsync<MailClientException>(() => client.SendAsync(
            new MailMessageDraft(["owner@example.com"], [], "Approved", "Hello"),
            "draft-1",
            CancellationToken.None)).ConfigureAwait(true);

        Assert.Equal(0, sends);
    }

    [Theory]
    [InlineData("owner@example.com,")]
    [InlineData("owner@example.com, ,other@example.com")]
    public async Task SendRejectsMalformedRecipientList(string recipientHeader)
    {
        int sends = 0;
        var handler = new ScriptedHandler
        {
            Respond = request =>
            {
                if (request.RequestUri?.AbsolutePath.EndsWith("/drafts/send", StringComparison.Ordinal) == true) sends++;
                return JsonResponse(
                    "{" + "\"id\":\"draft-1\",\"message\":{\"labelIds\":[\"DRAFT\"],\"payload\":{\"mimeType\":\"multipart/mixed\",\"headers\":[{\"name\":\"To\",\"value\":\""
                    + recipientHeader
                    + "\"},{\"name\":\"Subject\",\"value\":\"Approved\"}],\"parts\":[{\"mimeType\":\"text/plain\",\"body\":{\"data\":\"SGVsbG8=\"}}]}}}");
            },
        };
        using var client = new GmailClient("access", handler);

        await Assert.ThrowsAsync<MailClientException>(() => client.SendAsync(
            new MailMessageDraft(["owner@example.com"], [], "Approved", "Hello"),
            "draft-1",
            CancellationToken.None)).ConfigureAwait(true);

        Assert.Equal(0, sends);
    }

    [Fact]
    public async Task SendRejectsDuplicateRecipientHeaders()
    {
        int sends = 0;
        var handler = new ScriptedHandler
        {
            Respond = request =>
            {
                if (request.RequestUri?.AbsolutePath.EndsWith("/drafts/send", StringComparison.Ordinal) == true) sends++;
                return JsonResponse(
                    """{"id":"draft-1","message":{"labelIds":["DRAFT"],"payload":{"mimeType":"multipart/mixed","headers":[{"name":"To","value":"owner@example.com"},{"name":"To","value":"hidden@example.com"},{"name":"Subject","value":"Approved"}],"parts":[{"mimeType":"text/plain","body":{"data":"SGVsbG8="}}]}}}""");
            },
        };
        using var client = new GmailClient("access", handler);

        await Assert.ThrowsAsync<MailClientException>(() => client.SendAsync(
            new MailMessageDraft(["owner@example.com"], [], "Approved", "Hello"),
            "draft-1",
            CancellationToken.None)).ConfigureAwait(true);

        Assert.Equal(0, sends);
    }

    [Theory]
    [InlineData("\nowner@example.com")]
    [InlineData("owner@example.com\r")]
    [InlineData("owner@example.com\r\nBcc: hidden@example.com")]
    public async Task DraftRejectsControlCharactersAtEveryAddressBoundary(string address)
    {
        using JsonDocument arguments = JsonDocument.Parse(JsonSerializer.Serialize(new { to = address, subject = "Approved", body = "Hello" }));
        var handler = new ScriptedHandler { Respond = static _ => throw new InvalidOperationException("Invalid address reached Gmail.") };
        var environment = new Dictionary<string, string>(StringComparer.Ordinal) { ["KAUTUKA_GOOGLE_MAIL_ACCESS_TOKEN"] = "access" };

        MailToolResult result = await GmailToolExecutor.CallAsync(
            "gmail_create_draft",
            arguments.RootElement,
            environment,
            handler,
            CancellationToken.None).ConfigureAwait(true);

        Assert.True(result.IsError);
        Assert.Equal(0, handler.Calls);
    }

    [Fact]
    public void BeginWithoutTheClientSecretIsNotConfigured()
    {
        var handler = new ScriptedHandler
        {
            Respond = static _ => throw new InvalidOperationException("Google was called."),
        };
        using var client = new ConnectorAuthorizationClient(handler);
        var service = new ConnectorOAuthService(
            new ConnectorAuthCatalog([Profile(googleClientId, clientSecret: null)]),
            new FakeRefreshTokens(),
            client,
            new ConnectorOAuthSessionStore());

        ConnectorOAuthBeginResponse begin = service.Begin("owner", "kautuka-google-mail", "http://127.0.0.1:20229");

        Assert.Equal("not_configured", begin.Status);
        Assert.Null(begin.StartUrl);
        Assert.Equal(0, handler.Calls);
        Assert.Contains("not configured", begin.Message, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Entra", begin.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void AuthorizeUrlAsksGoogleForARefreshToken()
    {
        var handler = new ScriptedHandler
        {
            Respond = static _ => throw new InvalidOperationException("Google was called."),
        };
        using var client = new ConnectorAuthorizationClient(handler);
        var service = new ConnectorOAuthService(
            new ConnectorAuthCatalog([Profile(googleClientId, googleClientSecret)]),
            new FakeRefreshTokens(),
            client,
            new ConnectorOAuthSessionStore());

        ConnectorOAuthBeginResponse begin = service.Begin("owner", "kautuka-google-mail", "http://127.0.0.1:20229");

        Assert.Equal("redirect", begin.Status);
        Assert.NotNull(begin.StartUrl);
        Assert.Contains("accounts.google.com", begin.StartUrl, StringComparison.Ordinal);
        Assert.Contains("access_type=offline", begin.StartUrl, StringComparison.Ordinal);
        Assert.Contains("prompt=consent", begin.StartUrl, StringComparison.Ordinal);
        Assert.Contains(
            "redirect_uri=" + Uri.EscapeDataString("http://127.0.0.1:20229/api/connectors/oauth/callback"),
            begin.StartUrl,
            StringComparison.Ordinal);
        Assert.DoesNotContain("auth.kautuka.io", begin.StartUrl, StringComparison.Ordinal);
    }

    [Fact]
    public void LocalSignInRejectsALanAddress()
    {
        using var client = new ConnectorAuthorizationClient(new ScriptedHandler
        {
            Respond = static _ => throw new InvalidOperationException("Google was called."),
        });
        var service = new ConnectorOAuthService(
            new ConnectorAuthCatalog([Profile(googleClientId, googleClientSecret)]),
            new FakeRefreshTokens(),
            client,
            new ConnectorOAuthSessionStore());

        ConnectorOAuthBeginResponse begin = service.Begin("owner", "kautuka-google-mail", "http://192.168.1.20:20229");

        Assert.Equal("rejected", begin.Status);
        Assert.Null(begin.StartUrl);
    }

    [Fact]
    public async Task HostedConnectorUsesBoundCoordinatorForStatusRefreshAndDisconnect()
    {
        const string id = "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA";
        string original = "kmf1." + new string('x', 40), rotated = "kmf1." + new string('y', 40);
        var calls = new List<string>();
        var handler = new ScriptedHandler
        {
            Respond = request =>
            {
                if (request.RequestUri!.AbsolutePath == "/installation/register") return new HttpResponseMessage(HttpStatusCode.NoContent);
                calls.Add(request.RequestUri!.AbsolutePath);
                Assert.True(request.Headers.Contains("Kautuka-Installation-Proof"));
                Assert.True(request.Headers.Contains("DPoP"));
                if (request.RequestUri.AbsolutePath == "/installation/mail-refresh")
                {
                    string body = request.Content!.ReadAsStringAsync(TestContext.Current.CancellationToken).GetAwaiter().GetResult();
                    Assert.Contains(original, body, StringComparison.Ordinal);
                    Assert.DoesNotContain("client_secret", body, StringComparison.Ordinal);
                    return JsonResponse($$"""{"accessToken":"short-lived","refreshToken":"{{rotated}}","tokenType":"Bearer","issuedAt":{{DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()}},"expiresAt":null}""");
                }
                return new HttpResponseMessage(HttpStatusCode.NoContent);
            },
        };
        var storage = new BrokerTestStorage();
        using var credentialStore = new BrokerMailCredentialStore(storage);
        using var identities = new BrokerInstallationIdentityProvider(new BrokerTestIdentityStore());
        using var registration = new BrokerInstallationRegistration(identities, new HttpClient(handler, false));
        using var handoff = new BrokerHandoffClient(identities, registration, new HttpClient(handler, false));
        using var coordinator = new BrokerMailCoordinator(credentialStore, handoff);
        var credential = new BrokerMailCredential("google", id, id, 1, original, ConnectorDpop.CreatePrivateJwk(), "https://auth.kautuka.io");
        await credentialStore.StageActivationAsync("owner", "kautuka-google-mail", new(credential, id), CancellationToken.None);
        await credentialStore.PromoteActivationAsync("owner", "kautuka-google-mail", id, CancellationToken.None);
        using var legacyClient = new ConnectorAuthorizationClient(new ScriptedHandler { Respond = static _ => throw new InvalidOperationException("Legacy broker was called.") });
        var wrongBroker = new ConnectorOAuthService(new ConnectorAuthCatalog([BrokerProfile()]), new MemoryTokens(), legacyClient,
            new ConnectorOAuthSessionStore(), ConnectorAuthEndpoint.Parse("https://other.example"), coordinator);
        var wrongStatus = (await wrongBroker.ListStatusAsync("owner", CancellationToken.None)).Connectors.Single();
        Assert.False(wrongStatus.Connected);
        Assert.Contains("another broker", wrongStatus.Message, StringComparison.Ordinal);
        var obsolete = new MemoryTokens();
        obsolete.Values["KAUTUKA_GOOGLE_MAIL_REFRESH_TOKEN"] = "old-refresh";
        obsolete.Values["KAUTUKA_GOOGLE_MAIL_DPOP_KEY"] = "old-key";
        obsolete.Values["KAUTUKA_GOOGLE_MAIL_DPOP_NONCE"] = "old-nonce";
        var service = new ConnectorOAuthService(new ConnectorAuthCatalog([BrokerProfile()]), obsolete, legacyClient,
            new ConnectorOAuthSessionStore(), Hosted, coordinator);
        Assert.True((await service.ListStatusAsync("owner", CancellationToken.None)).Connectors.Single().Connected);
        var inputEnvironment = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["KAUTUKA_GOOGLE_MAIL_REFRESH_TOKEN"] = "must-not-reach-container",
            ["KAUTUKA_GOOGLE_MAIL_DPOP_KEY"] = "must-not-reach-container",
            ["KAUTUKA_GOOGLE_MAIL_DPOP_NONCE"] = "must-not-reach-container",
            ["KAUTUKA_GOOGLE_MAIL_ACCESS_TOKEN"] = "stale",
            ["SAFE_VALUE"] = "preserved",
        };
        Dictionary<string, string> environment = await service.PrepareAsync("kautuka-google-mail", "owner", inputEnvironment, true, CancellationToken.None);
        Assert.Equal("short-lived", environment["KAUTUKA_GOOGLE_MAIL_ACCESS_TOKEN"]);
        Assert.False(environment.ContainsKey("KAUTUKA_GOOGLE_MAIL_REFRESH_TOKEN"));
        Assert.False(environment.ContainsKey("KAUTUKA_GOOGLE_MAIL_DPOP_KEY"));
        Assert.False(environment.ContainsKey("KAUTUKA_GOOGLE_MAIL_DPOP_NONCE"));
        Assert.Equal("preserved", environment["SAFE_VALUE"]);
        Assert.True((await service.DisconnectAsync("owner", "kautuka-google-mail", CancellationToken.None)).Disconnected);
        Assert.Empty(obsolete.Values);
        Assert.Equal(["/installation/mail-refresh", "/installation/mail-refresh-ack", "/installation/mail-disconnect"], calls);
        Assert.False((await service.ListStatusAsync("owner", CancellationToken.None)).Connectors.Single().Connected);
    }

    [Fact]
    public void LegacyHostedSignInIsRejected()
    {
        using var client = new ConnectorAuthorizationClient(new ScriptedHandler
        {
            Respond = static _ => throw new InvalidOperationException("Google was called."),
        });
        var service = new ConnectorOAuthService(
            new ConnectorAuthCatalog([BrokerProfile()]),
            new FakeRefreshTokens(),
            client,
            new ConnectorOAuthSessionStore(),
            Hosted);

        ConnectorOAuthBeginResponse begin = service.Begin("owner", "kautuka-google-mail", "http://127.0.0.1:20229");

        Assert.Equal("rejected", begin.Status);
        Assert.Null(begin.StartUrl);
    }

    [Fact]
    public async Task CompleteSendsTheClientSecretAndDoesNotReturnTokens()
    {
        const string refreshToken = "refresh-token-value";
        const string accessToken = "access-token-value";
        const string verifier = "verifier-secret-value";
        var handler = new ScriptedHandler
        {
            Respond = request =>
            {
                Assert.Contains("oauth2.googleapis.com/token", request.RequestUri?.AbsoluteUri, StringComparison.Ordinal);
                string body = request.Content!.ReadAsStringAsync(TestContext.Current.CancellationToken).GetAwaiter().GetResult();
                Assert.Contains("client_secret=" + googleClientSecret, body, StringComparison.Ordinal);
                Assert.Contains("code_verifier=" + verifier, body, StringComparison.Ordinal);
                return JsonResponse(
                    "{\"token_type\":\"Bearer\",\"expires_in\":3600,\"access_token\":\""
                    + accessToken
                    + "\",\"refresh_token\":\""
                    + refreshToken
                    + "\"}");
            },
        };
        using var client = new ConnectorAuthorizationClient(handler);
        var credentials = new FakeRefreshTokens();
        var sessions = new ConnectorOAuthSessionStore();
        sessions.Save("state-1", new ConnectorOAuthSession
        {
            UserId = "owner",
            ConnectorId = "kautuka-google-mail",
            CodeVerifier = verifier,
            ExpiresAt = DateTimeOffset.UtcNow.AddMinutes(5),
        });
        var service = new ConnectorOAuthService(
            new ConnectorAuthCatalog([Profile(googleClientId, googleClientSecret)]),
            credentials,
            client,
            sessions);

        ConnectorOAuthCompleteResponse complete = await service.CompleteAsync(
            "owner",
            "auth-code",
            "state-1",
            TestContext.Current.CancellationToken).ConfigureAwait(true);

        Assert.Equal("connected", complete.Status);
        Assert.Equal(refreshToken, credentials.SavedRefreshToken);
        string returned = JsonSerializer.Serialize(complete);
        Assert.DoesNotContain(refreshToken, returned, StringComparison.Ordinal);
        Assert.DoesNotContain(accessToken, returned, StringComparison.Ordinal);
        Assert.DoesNotContain(googleClientSecret, returned, StringComparison.Ordinal);
        Assert.DoesNotContain(verifier, returned, StringComparison.Ordinal);
    }

    [Fact]
    public async Task ConnectorExchangeRequiresFreshSignInAfterScopedApproval()
    {
        var checker = new RetryNetworkChecker();
        using var handler = new ScriptedHandler
        {
            Respond = request =>
            {
                Assert.Equal("oauth2.googleapis.com", request.RequestUri?.IdnHost);
                return JsonResponse("""{"access_token":"access","refresh_token":"refresh"}""");
            },
        };
        using var transport = new NetworkAccessCheckHandler(checker, handler);
        using var client = new ConnectorAuthorizationClient(handler: transport);
        var credentials = new FakeRefreshTokens();
        var sessions = new ConnectorOAuthSessionStore();
        void StartSession(string state) => sessions.Save(state, new ConnectorOAuthSession
        {
            UserId = "owner",
            ConnectorId = "kautuka-google-mail",
            CodeVerifier = "verifier",
            ExpiresAt = DateTimeOffset.UtcNow.AddMinutes(5),
        });
        StartSession("first");
        var service = new ConnectorOAuthService(new ConnectorAuthCatalog([Profile(googleClientId, googleClientSecret)]),
            credentials, client, sessions);
        CancellationToken token = TestContext.Current.CancellationToken;

        await Assert.ThrowsAsync<NetworkAccessDeniedException>(() => service.CompleteAsync("owner", "first-code", "first", token));
        var denied = Assert.Single(checker.Targets);
        Assert.Equal("owner", denied.UserId);
        Assert.Equal("kautuka-google-mail", denied.ConnectorId);
        checker.Allowed = true;
        Assert.Equal("rejected", (await service.CompleteAsync("owner", "first-code", "first", token)).Status);
        Assert.Equal(0, handler.Calls);
        StartSession("fresh");
        Assert.Equal("connected", (await service.CompleteAsync("owner", "fresh-code", "fresh", token)).Status);
        Assert.Equal(1, handler.Calls);
        Assert.Equal("refresh", credentials.SavedRefreshToken);
    }

    [Fact]
    public async Task LegacyHostedExchangeCannotCallTheBroker()
    {
        var handler = new ScriptedHandler { Respond = static _ => throw new InvalidOperationException("Legacy broker was called.") };
        using var client = new ConnectorAuthorizationClient(handler);
        var sessions = new ConnectorOAuthSessionStore();
        sessions.Save("state", new ConnectorOAuthSession { UserId = "owner", ConnectorId = "kautuka-google-mail", CodeVerifier = "verifier", ExpiresAt = DateTimeOffset.UtcNow.AddMinutes(5) });
        var service = new ConnectorOAuthService(new ConnectorAuthCatalog([BrokerProfile()]), new MemoryTokens(), client, sessions, Hosted);
        ConnectorOAuthCompleteResponse result = await service.CompleteAsync("owner", "code", "state", CancellationToken.None, "ticket");
        Assert.Equal("rejected", result.Status);
        Assert.Equal(0, handler.Calls);
    }

    [Fact]
    public async Task HostedRefreshFailsClosedWithoutCoordinator()
    {
        var handler = new ScriptedHandler { Respond = static _ => throw new InvalidOperationException("Legacy broker was called.") };
        var credentials = new MemoryTokens();
        credentials.Values["KAUTUKA_GOOGLE_MAIL_REFRESH_TOKEN"] = "krt1.kid.AAAAAAAAAAAAAAAA.AAAAAAAAAAAAAAAAAAAAAA";
        credentials.Values["KAUTUKA_GOOGLE_MAIL_DPOP_KEY"] = ConnectorDpop.CreatePrivateJwk();
        using var client = new ConnectorAuthorizationClient(handler);
        var service = new ConnectorOAuthService(new ConnectorAuthCatalog([BrokerProfile()]), credentials, client, new ConnectorOAuthSessionStore(), Hosted);
        await Assert.ThrowsAsync<InvalidOperationException>(() => service.PrepareAsync("kautuka-google-mail", "owner", new(StringComparer.Ordinal), true, CancellationToken.None));
        Assert.Equal(0, handler.Calls);
        Assert.True(credentials.Values.ContainsKey("KAUTUKA_GOOGLE_MAIL_REFRESH_TOKEN"));
    }

    [Fact]
    public async Task BeginRejectsExcessiveOAuthAttemptsForOneUser()
    {
        using var client = new ConnectorAuthorizationClient(new ScriptedHandler { Respond = _ => JsonResponse("{}") });
        var service = new ConnectorOAuthService(
            new ConnectorAuthCatalog([Profile(googleClientId, googleClientSecret)]),
            new MemoryTokens(),
            client,
            new ConnectorOAuthSessionStore(),
            ConnectorAuthEndpoint.Local);

        ConnectorOAuthBeginResponse[] attempts = Enumerable.Range(0, 11)
            .Select(_ => service.Begin("owner", "kautuka-google-mail", "http://127.0.0.1:20229"))
            .ToArray();

        Assert.All(attempts.Take(10), attempt => Assert.Equal("redirect", attempt.Status));
        Assert.Equal("rejected", attempts[10].Status);
        Assert.Null(attempts[10].StartUrl);
    }

    [Fact]
    public async Task LegacyHostedRefreshCredentialRequiresReconnectAndIsNotSentToBroker()
    {
        const string legacyToken = "old-plaintext-refresh-token";
        var handler = new ScriptedHandler { Respond = static _ => throw new InvalidOperationException("Legacy credential was sent to the broker.") };
        var credentials = new MemoryTokens();
        credentials.Values["KAUTUKA_GOOGLE_MAIL_REFRESH_TOKEN"] = legacyToken;
        using var client = new ConnectorAuthorizationClient(handler);
        var service = new ConnectorOAuthService(
            new ConnectorAuthCatalog([BrokerProfile()]),
            credentials,
            client,
            new ConnectorOAuthSessionStore(),
            Hosted);

        ConnectorOAuthCatalogResponse status = await service.ListStatusAsync("owner", CancellationToken.None).ConfigureAwait(true);
        Assert.False(status.Connectors.Single().Connected);
        Assert.Contains("unavailable", status.Connectors.Single().Message, StringComparison.Ordinal);
        InvalidOperationException error = await Assert.ThrowsAsync<InvalidOperationException>(() => service.PrepareAsync(
            "kautuka-google-mail",
            "owner",
            new Dictionary<string, string>(StringComparer.Ordinal),
            exchangeAccessToken: true,
            CancellationToken.None)).ConfigureAwait(true);

        Assert.Contains("unavailable", error.Message, StringComparison.Ordinal);
        Assert.Equal(0, handler.Calls);
        Assert.Equal(legacyToken, credentials.Values["KAUTUKA_GOOGLE_MAIL_REFRESH_TOKEN"]);
    }

    [Fact]
    public async Task ObsoleteHostedCredentialsRequireReconnectAndCanBeRemoved()
    {
        var credentials = new MemoryTokens { FailDeleteOnceForKey = "KAUTUKA_GOOGLE_MAIL_DPOP_KEY" };
        credentials.Values["KAUTUKA_GOOGLE_MAIL_REFRESH_TOKEN"] = "obsolete-refresh";
        credentials.Values["KAUTUKA_GOOGLE_MAIL_DPOP_KEY"] = "obsolete-key";
        credentials.Values["KAUTUKA_GOOGLE_MAIL_DPOP_NONCE"] = "obsolete-nonce";
        var handler = new ScriptedHandler { Respond = static _ => throw new InvalidOperationException("Retired broker endpoint was called.") };
        using var identities = new BrokerInstallationIdentityProvider(new BrokerTestIdentityStore());
        using var registration = new BrokerInstallationRegistration(identities, new HttpClient(handler, false));
        using var handoff = new BrokerHandoffClient(identities, registration, new HttpClient(handler, false));
        using var storage = new BrokerMailCredentialStore(new BrokerTestStorage());
        using var coordinator = new BrokerMailCoordinator(storage, handoff);
        using var client = new ConnectorAuthorizationClient(handler);
        var service = new ConnectorOAuthService(new ConnectorAuthCatalog([BrokerProfile()]), credentials, client, new ConnectorOAuthSessionStore(), Hosted, coordinator);
        var status = (await service.ListStatusAsync("owner", CancellationToken.None)).Connectors.Single();
        Assert.False(status.Connected);
        Assert.Contains("Reconnect", status.Message, StringComparison.Ordinal);
        var first = await service.DisconnectAsync("owner", "kautuka-google-mail", CancellationToken.None);
        Assert.False(first.Disconnected);
        Assert.Contains("try again", first.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Reconnect", (await service.ListStatusAsync("owner", CancellationToken.None)).Connectors.Single().Message, StringComparison.Ordinal);
        Assert.True((await service.DisconnectAsync("owner", "kautuka-google-mail", CancellationToken.None)).Disconnected);
        Assert.Empty(credentials.Values);
        Assert.Equal(0, handler.Calls);
    }

    [Fact]
    public async Task HostedDisconnectFailsClosedWithoutCoordinator()
    {
        var handler = new ScriptedHandler { Respond = static _ => throw new InvalidOperationException("Legacy broker was called.") };
        var credentials = new MemoryTokens();
        credentials.Values["KAUTUKA_GOOGLE_MAIL_REFRESH_TOKEN"] = "krt1.kid.AAAAAAAAAAAAAAAA.AAAAAAAAAAAAAAAAAAAAAA";
        credentials.Values["KAUTUKA_GOOGLE_MAIL_DPOP_KEY"] = ConnectorDpop.CreatePrivateJwk();
        using var client = new ConnectorAuthorizationClient(handler);
        var service = new ConnectorOAuthService(new ConnectorAuthCatalog([BrokerProfile()]), credentials, client, new ConnectorOAuthSessionStore(), Hosted);
        ConnectorOAuthDisconnectResponse result = await service.DisconnectAsync("owner", "kautuka-google-mail", CancellationToken.None);
        Assert.False(result.Disconnected);
        Assert.Equal(0, handler.Calls);
        Assert.True(credentials.Values.ContainsKey("KAUTUKA_GOOGLE_MAIL_REFRESH_TOKEN"));
    }

    [Fact]
    public async Task DisconnectKeepsTheSignInWhenTheBrokerRejectsRevocation()
    {
        const string id = "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA";
        var handler = new ScriptedHandler
        {
            Respond = static request => new HttpResponseMessage(
            request.RequestUri!.AbsolutePath == "/installation/register" ? HttpStatusCode.NoContent : HttpStatusCode.Unauthorized)
        };
        using var store = new BrokerMailCredentialStore(new BrokerTestStorage());
        using var identities = new BrokerInstallationIdentityProvider(new BrokerTestIdentityStore());
        using var registration = new BrokerInstallationRegistration(identities, new HttpClient(handler, false));
        using var handoff = new BrokerHandoffClient(identities, registration, new HttpClient(handler, false));
        using var coordinator = new BrokerMailCoordinator(store, handoff);
        var credential = new BrokerMailCredential("google", id, id, 1, "kmf1." + new string('x', 40), ConnectorDpop.CreatePrivateJwk(), "https://auth.kautuka.io");
        await store.StageActivationAsync("owner", "kautuka-google-mail", new(credential, id), CancellationToken.None);
        await store.PromoteActivationAsync("owner", "kautuka-google-mail", id, CancellationToken.None);
        using var legacyClient = new ConnectorAuthorizationClient(new ScriptedHandler { Respond = static _ => throw new InvalidOperationException("Legacy broker was called.") });
        var service = new ConnectorOAuthService(new ConnectorAuthCatalog([BrokerProfile()]), new MemoryTokens(), legacyClient, new ConnectorOAuthSessionStore(), Hosted, coordinator);
        ConnectorOAuthDisconnectResponse result = await service.DisconnectAsync("owner", "kautuka-google-mail", CancellationToken.None);
        Assert.False(result.Disconnected);
        Assert.Equal(2, handler.Calls);
        Assert.Equal("https://auth.kautuka.io/installation/mail-disconnect", handler.LastUrl);
        Assert.Equal(credential, (await store.ReadAsync("owner", "kautuka-google-mail", CancellationToken.None)).Active);
        Assert.True((await store.ReadAsync("owner", "kautuka-google-mail", CancellationToken.None)).DisconnectPending);
    }

    [Fact]
    public async Task SuspendedBrokerIsShownAsBlockedWhileKeepingSavedCredential()
    {
        const string id = "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA";
        using var store = new BrokerMailCredentialStore(new BrokerTestStorage());
        using var identities = new BrokerInstallationIdentityProvider(new BrokerTestIdentityStore());
        using var handler = new ScriptedHandler { Respond = static _ => throw new InvalidOperationException("Broker must not be called.") };
        using var registration = new BrokerInstallationRegistration(identities, new HttpClient(handler, false));
        using var handoff = new BrokerHandoffClient(identities, registration, new HttpClient(handler, false));
        using var coordinator = new BrokerMailCoordinator(store, handoff);
        var credential = new BrokerMailCredential("google", id, id, 1, "kmf1." + new string('x', 40), ConnectorDpop.CreatePrivateJwk(), "https://auth.kautuka.io");
        await store.StageActivationAsync("owner", "kautuka-google-mail", new(credential, id), CancellationToken.None);
        await store.PromoteActivationAsync("owner", "kautuka-google-mail", id, CancellationToken.None);
        await Assert.ThrowsAsync<InvalidOperationException>(() => store.MarkBrokerSuspendedAsync("owner", "kautuka-google-mail", "https://wrong.example", CancellationToken.None));
        Assert.Null((await store.ReadAsync("owner", "kautuka-google-mail", CancellationToken.None)).SuspendedBrokerOrigin);
        await store.MarkBrokerSuspendedAsync("owner", "kautuka-google-mail", "https://auth.kautuka.io", CancellationToken.None);
        using var client = new ConnectorAuthorizationClient(new ScriptedHandler { Respond = static _ => throw new InvalidOperationException("Broker must not be called.") });
        var service = new ConnectorOAuthService(new ConnectorAuthCatalog([BrokerProfile()]), new MemoryTokens(), client, new ConnectorOAuthSessionStore(), Hosted, coordinator);
        ConnectorOAuthStatusItem status = Assert.Single((await service.ListStatusAsync("owner", CancellationToken.None)).Connectors);
        Assert.False(status.Connected);
        Assert.True(status.HasSavedCredential);
        Assert.False(status.Configured);
        Assert.Contains("suspended", status.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(credential, (await store.ReadAsync("owner", "kautuka-google-mail", CancellationToken.None)).Active);
    }

    [Theory]
    [InlineData("not-configured", null)]
    [InlineData("not-a-guid", null)]
    [InlineData("123456789012-abcdef.apps.googleusercontent.com", "123456789012-abcdef.apps.googleusercontent.com")]
    public void ReadClientIdAcceptsAGoogleClientId(string? configured, string? expected)
    {
        Assert.Equal(expected, ConnectorAuthProfile.ReadClientId(configured));
    }

    private static string Metadata(string id, string subject, string from, string snippet, bool unread)
    {
        string labels = unread ? "[\"INBOX\",\"UNREAD\"]" : "[\"INBOX\"]";
        return "{\"id\":\"" + id
            + "\",\"snippet\":\"" + snippet
            + "\",\"labelIds\":" + labels
            + ",\"internalDate\":\"1728200000000\",\"payload\":{\"headers\":[{\"name\":\"Subject\",\"value\":\""
            + subject
            + "\"},{\"name\":\"From\",\"value\":\""
            + from
            + "\"},{\"name\":\"Date\",\"value\":\"Mon, 6 Oct 2026 08:29:00 +0000\"}]}}";
    }

    private static ConnectorAuthProfile Profile(string? clientId, string? clientSecret = null) => new()
    {
        Id = "kautuka-google-mail",
        Name = "Google mail",
        Description = "Read, draft, and send mail.",
        Grant = "authorization_code",
        AuthorizeUrl = "https://accounts.google.com/o/oauth2/v2/auth",
        TokenUrl = "https://oauth2.googleapis.com/token",
        Scopes = "https://www.googleapis.com/auth/gmail.modify",
        RedirectUri = "https://auth.kautuka.io/callback",
        StartUrl = "https://auth.kautuka.io/start",
        RefreshCredentialKey = "KAUTUKA_GOOGLE_MAIL_REFRESH_TOKEN",
        AccessTokenEnvironmentKey = "KAUTUKA_GOOGLE_MAIL_ACCESS_TOKEN",
        RevokeUrl = "https://myaccount.google.com/permissions",
        SignInLabel = "Sign in with Google",
        EntryPoint = "kautuka-google-mail",
        ToolNames = ["gmail_list", "gmail_read", "gmail_read_attachment", "gmail_create_draft", "gmail_update_draft", "gmail_send"],
        AskFirst = ["gmail_send"],
        ClientId = clientId,
        ClientSecret = clientSecret,
        RequiresClientSecret = true,
        Prompt = "consent",
        AccessType = "offline",
        ConfigurationMessage = "Google mail sign-in is not configured on this appliance yet.",
    };

    internal static ConnectorAuthProfile BrokerProfile() => new()
    {
        Id = "kautuka-google-mail",
        Name = "Google mail",
        Description = "Read, draft, and send mail.",
        Grant = "authorization_code",
        AuthorizeUrl = "https://accounts.google.com/o/oauth2/v2/auth",
        TokenUrl = "https://oauth2.googleapis.com/token",
        Scopes = "https://www.googleapis.com/auth/gmail.modify",
        RedirectUri = "https://auth.kautuka.io/callback",
        StartUrl = "https://auth.kautuka.io/start",
        RefreshCredentialKey = "KAUTUKA_GOOGLE_MAIL_REFRESH_TOKEN",
        AccessTokenEnvironmentKey = "KAUTUKA_GOOGLE_MAIL_ACCESS_TOKEN",
        RevokeUrl = "https://myaccount.google.com/permissions",
        SignInLabel = "Sign in with Google",
        EntryPoint = "kautuka-google-mail",
        ToolNames = ["gmail_list", "gmail_read", "gmail_read_attachment", "gmail_create_draft", "gmail_update_draft", "gmail_send"],
        AskFirst = ["gmail_send"],
        ClientId = googleClientId,
        RequiresClientSecret = true,
        UseDpop = true,
        DpopKeyCredentialKey = "KAUTUKA_GOOGLE_MAIL_DPOP_KEY",
        DpopNonceCredentialKey = "KAUTUKA_GOOGLE_MAIL_DPOP_NONCE",
        Prompt = "consent",
        AccessType = "offline",
        ConfigurationMessage = "Google mail sign-in is not configured on this appliance yet.",
    };

    private static ConnectorAuthEndpoint Hosted { get; } = ConnectorAuthEndpoint.Parse("https://auth.kautuka.io");

    private static string StateFrom(string startUrl)
    {
        int hash = startUrl.IndexOf('#', StringComparison.Ordinal);
        string fragment = hash >= 0 ? startUrl[(hash + 1)..] : startUrl;
        foreach (string pair in fragment.Split('&'))
        {
            if (pair.StartsWith("state=", StringComparison.Ordinal))
            {
                return Uri.UnescapeDataString(pair["state=".Length..]);
            }
        }

        string query = new Uri(startUrl).Query.TrimStart('?');
        foreach (string pair in query.Split('&'))
        {
            if (pair.StartsWith("state=", StringComparison.Ordinal))
            {
                return Uri.UnescapeDataString(pair["state=".Length..]);
            }
        }

        throw new InvalidOperationException("The authorize URL has no state.");
    }

    private static string DecodeJwtPayload(string jwt)
        => DecodeJwtPart(jwt.Split('.')[1]);

    private static string DecodeJwtPart(string part)
    {
        string padded = part.Replace('-', '+').Replace('_', '/');
        int remainder = padded.Length % 4;
        if (remainder == 2)
        {
            padded += "==";
        }
        else if (remainder == 3)
        {
            padded += "=";
        }

        return Encoding.UTF8.GetString(Convert.FromBase64String(padded));
    }

    private static HttpResponseMessage JsonResponse(string body)
        => new(HttpStatusCode.OK)
        {
            Content = new StringContent(body, Encoding.UTF8, "application/json"),
        };

    private sealed class BrokerTestStorage : IBrokerMailCredentialStorage
    {
        private readonly Dictionary<string, string> values = new(StringComparer.Ordinal);
        public Task<string?> ReadAsync(string key, CancellationToken ct) => Task.FromResult(values.GetValueOrDefault(key));
        public Task WriteAsync(string key, string value, CancellationToken ct) { values[key] = value; return Task.CompletedTask; }
    }

    private sealed class BrokerTestIdentityStore : IBrokerInstallationIdentityStore
    {
        private string? value;
        public Task<string?> ReadAsync(CancellationToken ct) => Task.FromResult(value);
        public Task WriteAsync(string saved, CancellationToken ct) { value = saved; return Task.CompletedTask; }
    }

    private sealed class FakeRefreshTokens : IConnectorRefreshTokenStore
    {
        public string? SavedRefreshToken { get; private set; }

        public Task<string?> GetAsync(string userId, string key, CancellationToken cancellationToken)
            => Task.FromResult(SavedRefreshToken);

        public Task SetAsync(string userId, string key, string refreshToken, CancellationToken cancellationToken)
        {
            SavedRefreshToken = refreshToken;
            return Task.CompletedTask;
        }

        public Task DeleteAsync(string userId, string key, CancellationToken cancellationToken)
        {
            SavedRefreshToken = null;
            return Task.CompletedTask;
        }
    }

    private static string AlternativeDraftJson(params (string MimeType, string Data)[] parts)
    {
        return JsonSerializer.Serialize(new
        {
            id = "draft-1",
            message = new
            {
                labelIds = new[] { "DRAFT" },
                payload = new
                {
                    mimeType = "multipart/alternative",
                    headers = new[]
                    {
                        new { name = "To", value = "owner@example.com" },
                        new { name = "Subject", value = "Approved" },
                    },
                    parts = parts.Select(part => new
                    {
                        mimeType = part.MimeType,
                        body = new { data = part.Data },
                    }),
                },
            },
        });
    }

    internal sealed class MemoryTokens : IConnectorRefreshTokenStore
    {
        public Dictionary<string, string> Values { get; } = new(StringComparer.Ordinal);
        public string? FailDeleteOnceForKey { get; set; }
        public string? BlockDeleteForKey { get; set; }
        public TaskCompletionSource DeleteStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource ContinueDelete { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public Task<string?> GetAsync(string userId, string key, CancellationToken cancellationToken)
            => Task.FromResult(Values.TryGetValue(key, out string? value) ? value : null);

        public Task SetAsync(string userId, string key, string refreshToken, CancellationToken cancellationToken)
        {
            Values[key] = refreshToken;
            return Task.CompletedTask;
        }

        public async Task DeleteAsync(string userId, string key, CancellationToken cancellationToken)
        {
            if (key == BlockDeleteForKey)
            {
                DeleteStarted.TrySetResult();
                await ContinueDelete.Task.WaitAsync(cancellationToken);
            }
            if (key == FailDeleteOnceForKey)
            {
                FailDeleteOnceForKey = null;
                throw new Grpc.Core.RpcException(new Grpc.Core.Status(Grpc.Core.StatusCode.Unavailable, "Injected failure"));
            }
            _ = Values.Remove(key);
        }
    }

    private sealed class ScriptedHandler : HttpMessageHandler
    {
        public int Calls { get; private set; }

        public string? LastUrl { get; private set; }

        public required Func<HttpRequestMessage, HttpResponseMessage> Respond { get; init; }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Calls++;
            LastUrl = request.RequestUri?.AbsoluteUri;
            return Task.FromResult(Respond(request));
        }
    }
}
