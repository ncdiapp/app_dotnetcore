using System.Collections.Generic;
using System.Linq;
using App.BL.AIAgent.GenericAgent.WorkflowConfig;
using APP.Components.Dto;
using APP.Components.EntityDto;
using Newtonsoft.Json;
using Xunit;

namespace APP.BL.Tests.WorkflowConfig;

public class WorkflowUsageFinderTests
{
    private static string Json(params (int? ext, int? cmd, string display)[] edges)
        => JsonConvert.SerializeObject(new AppActionAttributeDto
        {
            ChildActionList = edges.Select((e, i) => new ChildTransactionCommandDto
            {
                ExternalTransactionId = e.ext, CommandId = e.cmd, CommandDisplay = e.display, Sort = i + 1
            }).ToList()
        });

    [Fact]
    public void Finds_only_edges_that_point_at_the_target_workflow()
    {
        var json = Json((2380, 103, "Load"), (555, 7, "Other WF"), (null, 103, "local"));
        var refs = WorkflowUsageFinder.ParseReferences(9, 41, "Caller", json, 2380, null);
        var r = Assert.Single(refs);
        Assert.Equal((9, 41, 103, "Load"), (r.OwnerTransactionId, r.OwnerCommandId, r.TargetCommandId, r.CommandDisplay));
    }

    [Fact]
    public void Prefix_ids_do_not_match_12_vs_123()
    {
        var json = Json((123, 5, "x"));
        Assert.Empty(WorkflowUsageFinder.ParseReferences(9, 41, "Caller", json, 12, null));
    }

    [Fact]
    public void Command_filter_restricts_references()
    {
        var json = Json((2380, 103, "a"), (2380, 104, "b"));
        var refs = WorkflowUsageFinder.ParseReferences(9, 41, "Caller", json, 2380, new HashSet<int> { 104 });
        Assert.Equal(new[] { 104 }, refs.Select(r => r.TargetCommandId).ToArray());
        Assert.Equal(2, WorkflowUsageFinder.ParseReferences(9, 41, "Caller", json, 2380, new HashSet<int>()).Count);   // empty filter = any
    }

    [Fact]
    public void Bad_or_empty_json_yields_nothing()
    {
        Assert.Empty(WorkflowUsageFinder.ParseReferences(9, 41, "c", null, 2380, null));
        Assert.Empty(WorkflowUsageFinder.ParseReferences(9, 41, "c", "{not json", 2380, null));
        Assert.Empty(WorkflowUsageFinder.ParseReferences(9, 41, "c", "{}", 2380, null));
    }
}
