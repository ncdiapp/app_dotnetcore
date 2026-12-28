using App.BL.AIAgent.GenericAgent;
using APP.Framework.Plugin;
using Newtonsoft.Json.Linq;

namespace APP.BL.Tests.AIAgent;

public class SpecialistHandoffChoiceTests
{
    private const string Options = """
        [{"id":"hand_off_app_builder","display":"Hand off to App Builder to create transaction PlmImportQuery_EntityTable and its SQL command"},
         {"id":"specify_existing_transaction","display":"Specify an existing transaction and command instead"}]
        """;

    [Fact]
    public async Task Latest_chat_choice_routes_to_the_actionable_proposal_instead_of_a_text_answer()
    {
        const string goal = "Create PlmImportQuery_EntityTable, then return to Workflow 2254.";
        var context = new AgentToolContext { SkillKey = AgentPlanBL.WorkflowSkillKey, ChatSessionKey = "workflow-test" };
        var calls = 0;
        var result = await SpecialistHandoffChoiceBL.TryRouteAsync(goal, "single_choice", Options, null!, null!, context,
            (target, reason, seed, caller) =>
            {
                calls++;
                Assert.Equal("app-builder", target);
                Assert.Same(context, caller);
                Assert.Equal(goal, seed);
                return Task.FromResult("{\"ok\":true,\"proposed\":true}");
            });
        Assert.Equal(1, calls);
        Assert.True(JObject.Parse(result).Value<bool>("proposed"));
        Assert.Null(JObject.Parse(result)["selectedIds"]);
    }

    [Fact]
    public async Task Failed_real_handoff_is_reported_and_does_not_fall_back_to_a_fake_choice()
    {
        var result = await SpecialistHandoffChoiceBL.TryRouteAsync("Need a transaction", "single_choice", Options, null!, null!, null!,
            (_, _, _, _) => Task.FromResult("{\"ok\":false,\"error\":\"Workflow shell is missing\"}"));
        Assert.False(JObject.Parse(result).Value<bool>("ok"));
    }

    [Theory]
    [InlineData("single_choice", "[{\"id\":\"stay\",\"display\":\"Do not hand off to App Builder\"}]", null, null)]
    [InlineData("multi_choice", Options, null, null)]
    [InlineData("single_choice", Options, "[{\"name\":\"transactionId\"}]", null)]
    [InlineData("single_choice", Options, null, "confirm_specialist_handoff")]
    [InlineData("single_choice", "[{\"id\":\"hand_off_unknown\",\"display\":\"Hand off to unknown specialist\"}]", null, null)]
    [InlineData("single_choice", "[{\"id\":\"a\",\"display\":\"Hand off to App Builder\"},{\"id\":\"b\",\"display\":\"Hand off to API Provider\"}]", null, null)]
    public void Genuine_choices_and_existing_platform_handoff_gate_are_preserved(string mode, string options, string? fields, string? key)
    {
        Assert.Null(SpecialistHandoffChoiceBL.ResolveTarget(mode, options, fields!, key!));
    }
}
