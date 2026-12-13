namespace Kautuka.IntegrationTests;

[Collection(ProcessEnvironmentTestGroup.Name)]
public sealed class OrganizationDocumentLexicalTests
{
    [Fact]
    public void NaturalQuestionsUseInflectedDocumentTermsButNotesStillRequireAllTerms()
    {
        using var fixture = new ChatMemoryAssemblerTests.MemoryFixture();
        var store = CreateStore(fixture);
        Publish(store, """
            ## Voucher allocation
            An apprentice receives two vouchers each month.
            ## Catering
            Vouchers are optional. Vouchers expire at closing.
            """);
        store.Publish("admin", null, "Apprentice vouchers", "See reception.", null);

        var result = Assert.Single(store.Search("How many vouchers can apprentices request online?", 10));
        Assert.Contains("Voucher allocation", result.Title, StringComparison.Ordinal);
        Assert.Empty(store.Search("Which damaged vouchers can I replace?", 10));
        Assert.Empty(store.Search("Can I order a replacement printer?", 10));
        Assert.Empty(store.Search("vouchers", 0));
        Assert.Contains(store.Search("apprentice vouchers", 10), x => x.Category == "organization knowledge");
    }

    [Fact]
    public void ExactHitsKeepPriorityAndUnrelatedSiblingsStayOut()
    {
        using var fixture = new ChatMemoryAssemblerTests.MemoryFixture();
        var store = CreateStore(fixture);
        Publish(store, """
            # Handbook
            ## Cleaning
            Wash reusable plastic cups after each shift.
            ## Supplies
            Reusable plastic folders are in the cupboard.
            """);
        var result = Assert.Single(store.Search("reusable plastic cups", 10));
        Assert.Contains("Cleaning", result.Title, StringComparison.Ordinal);
    }

    [Fact]
    public void IncludeAdjacentExceptionEvenWhenItDoesNotRepeatTheQuestion()
    {
        using var fixture = new ChatMemoryAssemblerTests.MemoryFixture();
        var store = CreateStore(fixture);
        Publish(store, """
            # Storage
            ## Locker assignment
            Each new hire gets an individual locker.
            ## Exceptions
            Interns must share.
            ## Reporting
            File a ticket with maintenance.
            """);
        var result = store.Search("locker assignment", 10);
        Assert.Equal(["Each new hire gets an individual locker.", "Interns must share."], result.Select(x => x.Content));
        Assert.Equal(result[0], Assert.Single(store.Search("locker assignment", 1)));
        Assert.Equal(result.Reverse(), store.Search("interns", 10));
        Assert.Single(store.Search("maintenance", 10));
    }

    [Fact]
    public void CommonTemplateTextCannotIdentifyTheSubjectOrJustifyACompanion()
    {
        using var fixture = new ChatMemoryAssemblerTests.MemoryFixture();
        var store = CreateStore(fixture);
        string[] subjects = ["Orchid", "Maple", "Elm", "Cedar", "Birch", "Ash", "Oak", "Pine", "Palm", "Alder", "Beech", "Ivy"];
        Publish(store, string.Join("\n", subjects.Select((subject, index) =>
            $"## {subject} review schedule\nPlease contact your local supervisor in room {index} to arrange the appointment.")));
        Assert.Empty(store.Search("What is the review schedule for performance bonuses?", 10));
        Assert.Contains("Orchid", Assert.Single(store.Search("Orchid review schedule", 10)).Title, StringComparison.Ordinal);
        Assert.Contains("Orchid", Assert.Single(store.Search("Please explain the Orchid review schedule.", 10)).Title, StringComparison.Ordinal);
    }

    [Fact]
    public void SpecificOverlappingRulesRemainVisibleBeyondTheFirstPair()
    {
        using var fixture = new ChatMemoryAssemblerTests.MemoryFixture();
        var store = CreateStore(fixture);
        Publish(store, """
            ## Shipping
            Export crates must be blue.
            ## Freight
            Export crates must be green.
            ## Receiving
            Export crates must be orange.
            """);
        var hits = store.Search("What colour are export crates supposed to be?", 10);
        Assert.Equal(3, hits.Length);
        Assert.Equal(3, hits.Select(hit => hit.Title).Distinct().Count());
    }

    [Fact]
    public void RelatedWordingCanRevealAConflictAcrossHeadingsWithoutCrossingEditions()
    {
        using var fixture = new ChatMemoryAssemblerTests.MemoryFixture();
        var store = CreateStore(fixture);
        var document = Publish(store, """
            ## Ordering
            Order courier deliveries via dispatch. Courier deliveries cost five credits.
            ## Invoices
            Submit receipts by noon.
            ## Price list
            A courier delivery costs ten credits.
            """);
        var result = store.Search("ordering dispatch", 2);
        Assert.Equal(2, result.Length);
        Assert.Contains("Price list", result[1].Title, StringComparison.Ordinal);
        var updated = store.PublishDocument("admin", document.Id, 1, document.FileName,
            OrganizationSection.Split("## Ordering\nOrdering via dispatch costs seven credits."), TestContext.Current.CancellationToken)!;
        var live = Assert.Single(store.Search("ordering dispatch", 2));
        Assert.Contains("(v2)", live.Title, StringComparison.Ordinal);
        Assert.True(store.WithdrawDocument(document.Id, updated.Revision));
        Assert.Empty(store.Search("ordering dispatch", 2));
    }

    private static OrganizationKnowledgeStore CreateStore(ChatMemoryAssemblerTests.MemoryFixture fixture)
    {
        var db = new KautukaDatabase(fixture.Configuration);
        db.EnsureReady();
        return new OrganizationKnowledgeStore(db);
    }

    private static OrganizationDocument Publish(OrganizationKnowledgeStore store, string text)
        => store.PublishDocument("admin", null, 0, "Guide.md", OrganizationSection.Split(text), TestContext.Current.CancellationToken)!;
}
