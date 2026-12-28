using App.BL.AIAgent.GenericAgent;

namespace APP.BL.Tests.AIAgent;

public class AgentToolTurnBoundaryTests
{
    [Theory]
    [InlineData("{\"ok\":false,\"error\":\"Tool 'create_hierarchy_from_tables' is available in this turn. A runtime error is not a missing capability; correct/report the error here.\"}")]
    [InlineData("{\"ok\":false,\"proposed\":true,\"next\":\"REQUIRED: Hand-off card\"}")]
    [InlineData("{\"IsSuccess\":false,\"specialistHandoffProposed\":true}")]
    [InlineData("{\"ok\":true,\"proposed\":false}")]
    [InlineData("REFUSED: cannot hand off before creating the shell")]
    [InlineData("")]
    public void Refused_or_missing_handoff_does_not_terminate_the_tool_loop(string result)
    {
        Assert.False(AgentToolTurnBoundary.ShouldStop("propose_specialist_handoff", result));
    }

    [Theory]
    [InlineData("propose_specialist_handoff", "{\"ok\":true,\"proposed\":true}")]
    [InlineData("ProposeSpecialistHandoff", "{ \"ok\": true, \"proposed\": true, \"returnToCaller\":true }")]
    [InlineData("ask_user", "{\"ok\":true,\"proposed\":true,\"targetSkillKey\":\"app-builder\"}")]
    [InlineData("workflow_apply_configuration_plan", "{ \"specialistHandoffProposed\": true }")]
    [InlineData("propose_specialist_handoff", "{\"ok\":true,\"alreadyReturned\":true}")]
    public void Successful_card_and_return_remain_turn_boundaries(string tool, string result)
    {
        Assert.True(AgentToolTurnBoundary.ShouldStop(tool, result));
    }

    [Fact]
    public void Unrelated_proposals_and_nested_text_do_not_become_handoff_boundaries()
    {
        Assert.False(AgentToolTurnBoundary.ShouldStop("upsert_dataset", "{\"ok\":true,\"proposed\":true}"));
        Assert.False(AgentToolTurnBoundary.ShouldStop("workflow_get_tasks_hierarchy", "{\"ok\":true,\"data\":{\"specialistHandoffProposed\":true}}"));
    }
}
