namespace NovaIvr.Data.Tests;

public sealed class WorkflowVersionTests : IvrSqlTestBase
{
    [SqlFact]
    public async Task FirstPublishIsVersionOneThenTwo()
    {
        var workflowId = await Store.CreateWorkflowAsync("Branch line");

        await Store.SaveDraftAsync(workflowId, TestFlows.Valid);
        var first = await Store.PublishAsync(workflowId, "admin", "first");

        Assert.True(first.Succeeded, Describe(first));
        Assert.Equal(1, first.Version!.VersionNumber);
        Assert.Equal(TestFlows.Valid, first.Version.DefinitionJson);
        Assert.Equal("admin", first.Version.PublishedBy);
        Assert.Equal("first", first.Version.Note);

        await Store.SaveDraftAsync(workflowId, TestFlows.ValidSecondVersion);
        var second = await Store.PublishAsync(workflowId, "admin");

        Assert.True(second.Succeeded, Describe(second));
        Assert.Equal(2, second.Version!.VersionNumber);
    }

    [SqlFact]
    public async Task InvalidDraftIsRefusedWithItsErrorsAndAddsNoVersion()
    {
        var workflowId = await Store.CreateWorkflowAsync("Branch line");

        await Store.SaveDraftAsync(workflowId, TestFlows.Invalid);
        var refused = await Store.PublishAsync(workflowId, "admin");

        Assert.False(refused.Succeeded);
        Assert.Null(refused.Version);
        Assert.NotEmpty(refused.Errors);
        Assert.Contains(refused.Errors, issue => issue.StepId == "greeting" && issue.Message.Contains("audio"));
        Assert.Empty(await Store.ListVersionsAsync(workflowId));
        Assert.Null(await Store.GetPublishedAsync(workflowId));
    }

    [SqlFact]
    public async Task DraftThatIsNotJsonIsRefusedAtPublish()
    {
        var workflowId = await Store.CreateWorkflowAsync("Branch line");

        await Store.SaveDraftAsync(workflowId, TestFlows.NotJson);   // any text is saved
        Assert.Equal(TestFlows.NotJson, await Store.GetDraftAsync(workflowId));

        var refused = await Store.PublishAsync(workflowId, "admin");

        Assert.False(refused.Succeeded);
        Assert.NotEmpty(refused.Errors);
        Assert.Empty(await Store.ListVersionsAsync(workflowId));
    }

    [SqlFact]
    public async Task TenPublishesAtTheSameTimeGiveTenNumbers()
    {
        var workflowId = await Store.CreateWorkflowAsync("Branch line");
        await Store.SaveDraftAsync(workflowId, TestFlows.Valid);

        var publishes = await Task.WhenAll(Enumerable.Range(0, 10)
            .Select(_ => Store.PublishAsync(workflowId, "admin")));

        Assert.All(publishes, publish => Assert.True(publish.Succeeded, Describe(publish)));
        Assert.Equal(
            Enumerable.Range(1, 10),
            publishes.Select(p => p.Version!.VersionNumber).OrderBy(n => n).ToArray());

        var versions = await Store.ListVersionsAsync(workflowId);
        Assert.Equal(10, versions.Count);
        Assert.Equal(Enumerable.Range(1, 10).Reverse(), versions.Select(v => v.VersionNumber).ToArray());
    }

    [SqlFact]
    public async Task GetPublishedReturnsTheNewest()
    {
        var workflowId = await Store.CreateWorkflowAsync("Branch line");
        await Store.SaveDraftAsync(workflowId, TestFlows.Valid);
        await Store.PublishAsync(workflowId);
        await Store.SaveDraftAsync(workflowId, TestFlows.ValidSecondVersion);
        await Store.PublishAsync(workflowId);

        var published = await Store.GetPublishedAsync(workflowId);

        Assert.NotNull(published);
        Assert.Equal(2, published!.VersionNumber);
        Assert.Equal(TestFlows.ValidSecondVersion, published.DefinitionJson);
    }

    [SqlFact]
    public async Task PublishingAVersionDoesNotChangeOlderVersions()
    {
        var workflowId = await Store.CreateWorkflowAsync("Branch line");
        await Store.SaveDraftAsync(workflowId, TestFlows.Valid);
        await Store.PublishAsync(workflowId);

        // A run that loaded version 1 keeps that copy.
        var loaded = await Store.GetVersionAsync(workflowId, 1);
        Assert.NotNull(loaded);

        await Store.SaveDraftAsync(workflowId, TestFlows.ValidSecondVersion);
        await Store.PublishAsync(workflowId);

        var again = await Store.GetVersionAsync(workflowId, 1);
        Assert.Equal(loaded!.DefinitionJson, again!.DefinitionJson);
        Assert.Equal(TestFlows.Valid, again.DefinitionJson);
        Assert.Equal(loaded.PublishedUtc, again.PublishedUtc);
    }

    [SqlFact]
    public async Task RollbackCopiesTheOldContentIntoANewVersion()
    {
        var workflowId = await Store.CreateWorkflowAsync("Branch line");
        await Store.SaveDraftAsync(workflowId, TestFlows.Valid);
        await Store.PublishAsync(workflowId, "admin", "one");
        await Store.SaveDraftAsync(workflowId, TestFlows.ValidSecondVersion);
        await Store.PublishAsync(workflowId, "admin", "two");

        var rolledBack = await Store.RollbackAsync(workflowId, 1, "admin");

        Assert.True(rolledBack.Succeeded, Describe(rolledBack));
        Assert.Equal(3, rolledBack.Version!.VersionNumber);
        Assert.Equal(TestFlows.Valid, rolledBack.Version.DefinitionJson);
        Assert.Equal(TestFlows.Valid, await Store.GetDraftAsync(workflowId));

        // The old versions are still their own.
        Assert.Equal(TestFlows.Valid, (await Store.GetVersionAsync(workflowId, 1))!.DefinitionJson);
        Assert.Equal(TestFlows.ValidSecondVersion, (await Store.GetVersionAsync(workflowId, 2))!.DefinitionJson);
        Assert.Equal(3, (await Store.GetPublishedAsync(workflowId))!.VersionNumber);
    }

    [SqlFact]
    public async Task RollbackOfAMissingVersionIsRefused()
    {
        var workflowId = await Store.CreateWorkflowAsync("Branch line");

        var refused = await Store.RollbackAsync(workflowId, 7, "admin");

        Assert.False(refused.Succeeded);
        Assert.NotEmpty(refused.Errors);
        Assert.Empty(await Store.ListVersionsAsync(workflowId));
    }

    [SqlFact]
    public void TheStoreHasNoWayToChangeAPublishedVersion()
    {
        var names = typeof(IvrStore).GetMethods()
            .Where(method => method.DeclaringType == typeof(IvrStore))
            .Select(method => method.Name)
            .ToArray();

        Assert.DoesNotContain(names, name => name.Contains("UpdateVersion", StringComparison.Ordinal));
        Assert.DoesNotContain(names, name => name.Contains("DeleteVersion", StringComparison.Ordinal));
        Assert.DoesNotContain(names, name => name.Contains("EditVersion", StringComparison.Ordinal));
        Assert.DoesNotContain(names, name => name.Contains("DeleteWorkflow", StringComparison.Ordinal));
    }

    private static string Describe(PublishResult result)
        => string.Join(" | ", result.Errors.Select(issue => issue.ToString()));
}
