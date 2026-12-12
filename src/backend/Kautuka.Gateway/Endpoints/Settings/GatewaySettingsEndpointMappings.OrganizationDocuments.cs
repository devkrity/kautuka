using System.IO.Compression;
using System.Text;

using Kautuka.Gateway.Domain.Assets;
using Kautuka.Gateway.Domain.Memory;

namespace Kautuka.Gateway.Endpoints.Settings;

internal static partial class GatewaySettingsEndpointMappings
{
    private const int maxDocumentBytes = 2 * 1024 * 1024;

    private static void MapOrganizationDocuments(WebApplication app)
    {
        const string path = "/api/settings/organization/documents";
        app.MapGet(path, (GatewayState state, IGatewayAuthGuard auth, HttpContext context) =>
        {
            var denied = auth.RequireAdmin(context, out _);
            if (denied is not null) return denied;
            context.Response.Headers.CacheControl = "private, no-store";
            return Results.Json(state.OrganizationKnowledge.Documents(), KautukaJsonContext.Default.OrganizationDocumentArray);
        });
        app.MapPost(path, (GatewayState state, IGatewayAuthGuard auth, IDocumentParsingClient parser, HttpContext context) =>
            PublishDocument(null, 0, state, auth, parser, context));
        app.MapPut(path + "/{id}", (string id, int revision, GatewayState state, IGatewayAuthGuard auth,
            IDocumentParsingClient parser, HttpContext context) => PublishDocument(id, revision, state, auth, parser, context));
        app.MapDelete(path + "/{id}", (string id, int revision, GatewayState state, IGatewayAuthGuard auth, HttpContext context) =>
        {
            var denied = auth.RequireAdmin(context, out _);
            if (denied is not null) return denied;
            if (!state.OrganizationKnowledge.WithdrawDocument(id, revision)) return Results.Conflict();
            context.RequestServices.GetService<OrganizationDocumentIndex>()?.Invalidate();
            return Results.NoContent();
        });
    }

    private static async Task<IResult> PublishDocument(string? id, int revision, GatewayState state,
        IGatewayAuthGuard auth, IDocumentParsingClient parser, HttpContext context)
    {
        var denied = auth.RequireAdmin(context, out var admin);
        if (denied is not null) return denied;
        if (id is not null && revision is <= 0 or int.MaxValue) return Results.BadRequest();
        var request = context.Request;
        var ct = context.RequestAborted;
        if (!request.HasFormContentType) return Results.StatusCode(StatusCodes.Status415UnsupportedMediaType);
        const long maxRequest = maxDocumentBytes + 65536;
        if (request.ContentLength > maxRequest) return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
        var size = context.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpMaxRequestBodySizeFeature>();
        if (size is { IsReadOnly: false } && (size.MaxRequestBodySize is null || size.MaxRequestBodySize > maxRequest))
            size.MaxRequestBodySize = maxRequest;
        try
        {
            var form = await request.ReadFormAsync(ct).ConfigureAwait(false);
            if (form.Files.Count != 1 || form.Files.GetFile("file") is not { } file) return Results.BadRequest();
            if (file.Length > maxDocumentBytes) return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
            var name = Path.GetFileName(file.FileName.Replace('\\', '/')).Trim();
            if (name.Length is 0 or > 160 || name.Any(char.IsControl) || file.Length == 0) return Results.UnprocessableEntity();
            var extension = Path.GetExtension(name).ToUpperInvariant();
            if (extension is not (".MD" or ".TXT" or ".PDF" or ".DOCX"))
                return Results.StatusCode(StatusCodes.Status415UnsupportedMediaType);
            using var stream = file.OpenReadStream();
            string? text;
            if (extension is ".MD" or ".TXT")
            {
                using var reader = new StreamReader(stream, new UTF8Encoding(false, true), detectEncodingFromByteOrderMarks: false);
                text = (await reader.ReadToEndAsync(ct).ConfigureAwait(false)).TrimStart('\uFEFF');
            }
            else
            {
                var settings = state.SystemSettings;
                if (!settings.DocumentIngestionEnabled || !settings.DocumentIngestionParseRequiredExtensions
                    .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                    .Any(e => e.TrimStart('.').Equals(extension[1..], StringComparison.OrdinalIgnoreCase)))
                    return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
                using var buffer = new MemoryStream((int)file.Length);
                await stream.CopyToAsync(buffer, ct).ConfigureAwait(false);
                buffer.Position = 0;
                if (extension == ".DOCX")
                {
                    using var archive = new ZipArchive(buffer, ZipArchiveMode.Read, leaveOpen: true);
                    if (archive.GetEntry("word/document.xml") is null || archive.Entries.Count > 4096 ||
                        archive.Entries.Sum(e => e.Length) > 32 * 1024 * 1024) return Results.UnprocessableEntity();
                }
                else if (!buffer.GetBuffer().AsSpan(0, (int)buffer.Length).StartsWith("%PDF-"u8))
                    return Results.UnprocessableEntity();
                buffer.Position = 0;
                var parsed = await parser.ParseAsync(name, buffer, ct).ConfigureAwait(false);
                if (!parsed.Success) return Results.StatusCode(StatusCodes.Status503ServiceUnavailable);
                if (!string.IsNullOrWhiteSpace(parsed.Warning)) return Results.UnprocessableEntity();
                text = parsed.NormalizedMarkdown;
            }
            if (string.IsNullOrWhiteSpace(text) || text.Contains('\0', StringComparison.Ordinal)) return Results.UnprocessableEntity();
            if (text.Length > maxDocumentBytes) return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
            var sections = OrganizationSection.Split(text);
            if (sections.Count == 0) return Results.UnprocessableEntity();
            var saved = state.OrganizationKnowledge.PublishDocument(admin!.Id, id, revision, name, sections, ct);
            if (saved is not null) context.RequestServices.GetService<OrganizationDocumentIndex>()?.Invalidate();
            return saved is null ? Results.Conflict() : Results.Json(saved, KautukaJsonContext.Default.OrganizationDocument);
        }
        catch (DecoderFallbackException) { return Results.UnprocessableEntity(); }
        catch (InvalidDataException) { return Results.UnprocessableEntity(); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { return Results.StatusCode(StatusCodes.Status503ServiceUnavailable); }
    }
}
