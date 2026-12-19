namespace NovaIvr.Data.Tests;

public sealed class WorkflowStoreTests : IvrSqlTestBase
{
    [SqlFact]
    public async Task CreateRenameAndListWorkflows()
    {
        var first = await Store.CreateWorkflowAsync("Branch line", "The main line");
        var second = await Store.CreateWorkflowAsync("Night line");

        var list = await Store.ListWorkflowsAsync();
        Assert.Equal(2, list.Count);
        Assert.Equal(new[] { "Branch line", "Night line" }, list.Select(w => w.Name).ToArray());
        Assert.Equal("The main line", list[0].Description);
        Assert.All(list, workflow => Assert.False(workflow.IsDefault));

        await Store.RenameWorkflowAsync(first, "Day line");

        var renamed = await Store.ListWorkflowsAsync();
        Assert.Equal(new[] { "Day line", "Night line" }, renamed.Select(w => w.Name).ToArray());
        Assert.DoesNotContain(renamed, workflow => workflow.Id == second && workflow.Name == "Branch line");
    }

    [SqlFact]
    public async Task NamesAreUniqueAndNotEmpty()
    {
        await Store.CreateWorkflowAsync("Branch line");

        await Assert.ThrowsAsync<InvalidOperationException>(() => Store.CreateWorkflowAsync("  Branch line  "));
        await Assert.ThrowsAsync<ArgumentException>(() => Store.CreateWorkflowAsync("   "));

        var other = await Store.CreateWorkflowAsync("Night line");
        await Assert.ThrowsAsync<InvalidOperationException>(() => Store.RenameWorkflowAsync(other, "Branch line"));
    }

    [SqlFact]
    public async Task OnlyOneWorkflowCanBeTheDefault()
    {
        var first = await Store.CreateWorkflowAsync("Branch line");
        var second = await Store.CreateWorkflowAsync("Night line");

        await Store.SetDefaultWorkflowAsync(first);
        await Store.SetDefaultWorkflowAsync(second);

        var list = await Store.ListWorkflowsAsync();
        Assert.Single(list, workflow => workflow.IsDefault);
        Assert.True(list.Single(workflow => workflow.IsDefault).Id == second);

        await Store.SetDefaultWorkflowAsync(null);
        Assert.DoesNotContain(await Store.ListWorkflowsAsync(), workflow => workflow.IsDefault);
    }

    [SqlFact]
    public async Task DraftRoundTripsAndCanBeReplaced()
    {
        var workflowId = await Store.CreateWorkflowAsync("Branch line");

        Assert.Null(await Store.GetDraftAsync(workflowId));

        await Store.SaveDraftAsync(workflowId, TestFlows.Valid, "first user");
        Assert.Equal(TestFlows.Valid, await Store.GetDraftAsync(workflowId));

        await Store.SaveDraftAsync(workflowId, "not a workflow at all", "second user");
        Assert.Equal("not a workflow at all", await Store.GetDraftAsync(workflowId));
    }

    [SqlFact]
    public async Task DraftOfAMissingWorkflowIsRefused()
    {
        await Assert.ThrowsAsync<InvalidOperationException>(() => Store.SaveDraftAsync(9999, TestFlows.Valid));
        Assert.Null(await Store.GetDraftAsync(9999));
    }

    [SqlFact]
    public async Task EntryPointWinsTheDefaultIsTheFallback()
    {
        var entry = await Store.CreateWorkflowAsync("Entry flow");
        var fallback = await Store.CreateWorkflowAsync("Fallback flow");

        await Store.SaveDraftAsync(entry, TestFlows.Valid);
        await Store.PublishAsync(entry);
        await Store.SaveDraftAsync(fallback, TestFlows.ValidSecondVersion);
        await Store.PublishAsync(fallback);

        await Store.SetEntryPointAsync("1000", entry);
        await Store.SetDefaultWorkflowAsync(fallback);

        Assert.Equal(entry, (await Store.ResolveForCallAsync("1000"))!.WorkflowId);
        Assert.Equal(fallback, (await Store.ResolveForCallAsync("2000"))!.WorkflowId);
        Assert.Equal(fallback, (await Store.ResolveForCallAsync(null))!.WorkflowId);

        await Store.SetDefaultWorkflowAsync(null);
        Assert.Null(await Store.ResolveForCallAsync("2000"));
    }

    [SqlFact]
    public async Task ResolveForCallUsesTheNewestPublishedVersion()
    {
        var workflowId = await Store.CreateWorkflowAsync("Entry flow");
        await Store.SaveDraftAsync(workflowId, TestFlows.Valid);
        await Store.PublishAsync(workflowId);
        await Store.SaveDraftAsync(workflowId, TestFlows.ValidSecondVersion);
        await Store.PublishAsync(workflowId);
        await Store.SetEntryPointAsync("1000", workflowId);

        var resolved = await Store.ResolveForCallAsync(" 1000 ");

        Assert.NotNull(resolved);
        Assert.Equal(2, resolved!.VersionNumber);
        Assert.Equal(TestFlows.ValidSecondVersion, resolved.DefinitionJson);
    }

    [SqlFact]
    public async Task EntryPointOfAWorkflowWithoutVersionsFallsBackToTheDefault()
    {
        var unpublished = await Store.CreateWorkflowAsync("Draft only");
        var fallback = await Store.CreateWorkflowAsync("Fallback flow");

        await Store.SaveDraftAsync(fallback, TestFlows.Valid);
        await Store.PublishAsync(fallback);

        await Store.SetEntryPointAsync("1000", unpublished);
        await Store.SetDefaultWorkflowAsync(fallback);

        Assert.Equal(fallback, (await Store.ResolveForCallAsync("1000"))!.WorkflowId);
    }

    [SqlFact]
    public async Task EntryPointsCanBeMovedAndRemoved()
    {
        var first = await Store.CreateWorkflowAsync("First flow");
        var second = await Store.CreateWorkflowAsync("Second flow");

        await Store.SetEntryPointAsync("1000", first);
        await Store.SetEntryPointAsync("1000", second);   // move, not a second row

        Assert.True(await Store.RemoveEntryPointAsync("1000"));
        Assert.False(await Store.RemoveEntryPointAsync("1000"));

        await Assert.ThrowsAsync<InvalidOperationException>(() => Store.SetEntryPointAsync("1001", 9999));
    }

    [SqlFact]
    public async Task EntryPointsCanBeListedWithEnabledFlag()
    {
        var workflowId = await Store.CreateWorkflowAsync("Entry flow");
        await Store.SaveDraftAsync(workflowId, TestFlows.Valid);
        await Store.PublishAsync(workflowId);

        await Store.SetEntryPointAsync(" 1000 ", workflowId);

        var list = await Store.ListEntryPointsAsync();
        Assert.Single(list);
        Assert.Equal("1000", list[0].CalledNumber);
        Assert.Equal(workflowId, list[0].WorkflowId);
        Assert.Equal("Entry flow", list[0].WorkflowName);
        Assert.True(list[0].Enabled);
    }

    [SqlFact]
    public async Task EntryPointsCanBeEnabledAndDisabled()
    {
        var workflowId = await Store.CreateWorkflowAsync("Entry flow");
        await Store.SaveDraftAsync(workflowId, TestFlows.Valid);
        await Store.PublishAsync(workflowId);

        await Store.SetEntryPointAsync("1000", workflowId);
        Assert.True(await Store.SetEntryPointEnabledAsync("1000", false));

        var disabled = await Store.ListEntryPointsAsync();
        Assert.False(disabled[0].Enabled);

        Assert.True(await Store.SetEntryPointEnabledAsync("1000", true));
        var enabled = await Store.ListEntryPointsAsync();
        Assert.True(enabled[0].Enabled);

        Assert.False(await Store.SetEntryPointEnabledAsync("9999", true));
    }

    [SqlFact]
    public async Task DisabledEntryPointsAreIgnoredByResolveForCall()
    {
        var entry = await Store.CreateWorkflowAsync("Entry flow");
        var fallback = await Store.CreateWorkflowAsync("Fallback flow");

        await Store.SaveDraftAsync(entry, TestFlows.Valid);
        await Store.PublishAsync(entry);
        await Store.SaveDraftAsync(fallback, TestFlows.ValidSecondVersion);
        await Store.PublishAsync(fallback);

        await Store.SetEntryPointAsync("1000", entry);
        await Store.SetEntryPointEnabledAsync("1000", false);
        await Store.SetDefaultWorkflowAsync(fallback);

        Assert.Equal(fallback, (await Store.ResolveForCallAsync("1000"))!.WorkflowId);
    }
}
