using System.Net;
using System.Text.Json;

using Kautuka.Gateway.Domain.Memory;

using Microsoft.Extensions.Hosting;

namespace Kautuka.IntegrationTests;

[Collection(ProcessEnvironmentTestGroup.Name)]
public sealed class OrganizationDocumentConsentTests
{
    [Theory]
    [InlineData("What is my own home address?", false)]
    [InlineData("May I use my usual payment method?", false)]
    [InlineData("Which workspace do I prefer?", false)]
    [InlineData("Can I use my own keyboard at the office?", true)]
    [InlineData("Do I have to bring my own boots?", true)]
    [InlineData("Do I need to bring my own charger?", true)]
    [InlineData("Do I usually bring my own boots?", false)]
    [InlineData("Do I need a supervisor if I open the shop on my own?", true)]
    public void PermissionQuestionsAreDistinctFromPersonalPreferences(string question, bool eligible)
        => Assert.Equal(eligible, RetainedChatSearch.CanSearchOrganization(question));

    [Fact]
    public async Task DocumentSearchRequiresExplicitConsentToTheCurrentProviderAndRejectsStaleOffers()
    {
        await using var fixture = await PersonaSettingsEndpointsTests.PersonaApiFixture.CreateAsync(services =>
        {
            // This test is limited to the admin contract. Never contact a live model.
            foreach (var service in services.Where(s => s.ServiceType == typeof(IHostedService)
                && s.ImplementationType == typeof(AgentMemoryEmbeddingReconciliationService)).ToArray())
                services.Remove(service);
        });
        var admin = await fixture.LoginAsBootstrapAdminAsync();
        const string settings = "/api/settings/advanced";
        const string providers = "/api/settings/providers/save";
        const string models = "/api/settings/models/save";
        async Task Save(string path, object body)
        {
            using var result = await fixture.SendAsync(path == settings ? HttpMethod.Put : HttpMethod.Post, path, body, admin);
            result.EnsureSuccessStatusCode();
        }
        async Task<JsonElement> Memory()
        {
            using var response = await fixture.SendJsonAsync(HttpMethod.Get, settings, null, admin);
            return response.RootElement.GetProperty("memory").Clone();
        }
        Task Provider(string address) => Save(providers, new { id = "local", type = "ollama", settings = new { base_url = address } });
        Task Model(string name) => Save(models, new { id = "search", providerId = "local", modelName = name, settings = new { } });
        Task Consent(string? offer) => Save(settings, new { memory = new { organizationEmbeddingConsent = offer } });
        async Task Reject(string offer)
        {
            using var failure = await fixture.SendAsync(HttpMethod.Put, settings,
                new { memory = new { organizationEmbeddingConsent = offer } }, admin);
            Assert.Equal(HttpStatusCode.BadRequest, failure.StatusCode);
            Assert.Equal("off", (await Memory()).GetProperty("organizationEmbeddingStatus").GetString());
        }

        await Provider("http://localhost:11434");
        await Model("embeddinggemma:300m");
        await Save(settings, new { memory = new { embeddingsEnabled = true, embeddingModelId = "search" } });
        var initial = await Memory();
        Assert.Equal("off", initial.GetProperty("organizationEmbeddingStatus").GetString());
        Assert.Equal("localhost:11434", initial.GetProperty("organizationEmbeddingDestination").GetString());
        string offer = initial.GetProperty("organizationEmbeddingOffer").GetString()!;
        await Reject("other-model");
        await Consent(offer);
        Assert.NotEqual("off", (await Memory()).GetProperty("organizationEmbeddingStatus").GetString());
        await Save(settings, new { memory = new { maxInjectedFacts = 4 } });
        Assert.NotEqual("off", (await Memory()).GetProperty("organizationEmbeddingStatus").GetString());
        await Consent(null);
        await Reject(offer);
        offer = (await Memory()).GetProperty("organizationEmbeddingOffer").GetString()!;
        await Consent(offer);
        // A second port has no network grant. A rejected change must leave the approved profile intact.
        using (var blocked = await fixture.SendAsync(HttpMethod.Post, providers, new
        {
            id = "local",
            type = "ollama",
            settings = new { base_url = "http://localhost:11435" }
        }, admin))
            Assert.Equal(HttpStatusCode.Conflict, blocked.StatusCode);
        Assert.NotEqual("off", (await Memory()).GetProperty("organizationEmbeddingStatus").GetString());
        await Provider("http://localhost:11434/second");
        await Provider("http://localhost:11434");
        await Reject(offer);
        offer = (await Memory()).GetProperty("organizationEmbeddingOffer").GetString()!;
        await Consent(offer);
        await Model("embeddinggemma-2:740m");
        await Reject(offer);
        await Model("embeddinggemma:300m");
        await Reject(offer);
        await Consent((await Memory()).GetProperty("organizationEmbeddingOffer").GetString());
        await Save(settings, new { memory = new { embeddingsEnabled = false } });
        Assert.Equal("off", (await Memory()).GetProperty("organizationEmbeddingStatus").GetString());
        await Save(settings, new { memory = new { embeddingsEnabled = true } });
        Assert.Equal("off", (await Memory()).GetProperty("organizationEmbeddingStatus").GetString());
    }
}
