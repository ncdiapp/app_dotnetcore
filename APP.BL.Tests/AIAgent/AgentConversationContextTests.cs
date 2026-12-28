using App.BL.AIAgent.GenericAgent;
using Newtonsoft.Json.Linq;

namespace APP.BL.Tests.AIAgent;

public class AgentConversationContextTests
{
    private const string Request = "Import the object array into Plm_EntityList from API https://plm.example.invalid/webapi/GetAllEntityList\nIntergrationAccessToken=test-secret";
    private static JObject User(string text) => new() { ["role"] = "user", ["content"] = text };

    [Fact]
    public void Editor_continuation_recovers_supplied_endpoint_headers_and_table_when_client_history_is_empty()
    {
        var persisted = new List<JObject> { User(Request), new() { ["role"] = "assistant", ["content"] = "Workflow 2247 created" } };
        var history = AgentConversationContextBL.ResolveRunHistory(persisted, new(), "[platform_continue] resume");
        Assert.Equal(2, history.Count);
        Assert.Equal(Request, history[0].Value<string>("content"));
        Assert.NotSame(persisted[0], history[0]);
    }

    [Fact]
    public void Server_history_keeps_user_corrections_missing_from_a_stale_client_snapshot()
    {
        var client = new List<JObject> { User(Request) };
        var persisted = new List<JObject> { User(Request), User("Use destination Plm_Entities_Current instead") };
        var history = AgentConversationContextBL.ResolveRunHistory(persisted, client, "Continue");
        Assert.Equal(2, history.Count);
        Assert.Contains("Plm_Entities_Current", history[1].Value<string>("content"));
    }

    [Fact]
    public void Stateless_calls_keep_client_history_and_active_user_message_is_not_duplicated()
    {
        var history = AgentConversationContextBL.ResolveRunHistory(null!, new() { User(Request), User("Continue") }, "Continue");
        Assert.Single(history);
        Assert.Equal(Request, history[0].Value<string>("content"));
    }

    [Theory]
    [InlineData("apiUrl")]
    [InlineData("api_endpoint_url")]
    public void Known_endpoint_cannot_be_requested_again_even_in_a_form_with_other_missing_fields(string field)
    {
        var fields = new JArray(new JObject { ["name"] = "actionCode" }, new JObject { ["name"] = field }, new JObject { ["name"] = "httpMethod" });
        var refusal = AgentConversationContextBL.RefuseRepeatedApiInputs(new[] { User(Request) }, fields.ToString(), null!);
        Assert.Contains("API_INPUT_ALREADY_PROVIDED", refusal);
        Assert.Contains("ONLY that missing fact", refusal);
        Assert.DoesNotContain("test-secret", refusal);
    }

    [Fact]
    public void Known_endpoint_does_not_block_missing_method_or_real_confirmation_and_duplicate_choices()
    {
        var history = new[] { User(Request) };
        Assert.Null(AgentConversationContextBL.RefuseRepeatedApiInputs(history, "[{\"name\":\"httpMethod\"}]", null!));
        Assert.Null(AgentConversationContextBL.RefuseRepeatedApiInputs(history, null!, "[{\"id\":\"reuse_existing_api_17\"},{\"id\":\"create_new_api\"}]"));
        Assert.Null(AgentConversationContextBL.RefuseRepeatedApiInputs(history, null!, "[{\"id\":\"confirm\"},{\"id\":\"cancel\"}]"));
        Assert.Null(AgentConversationContextBL.RefuseRepeatedApiInputs(new[] { User("Import PLM data; I do not have the endpoint yet") }, "[{\"name\":\"apiUrl\"}]", null!));
        Assert.Null(AgentConversationContextBL.RefuseRepeatedApiInputs(new[] { new JObject { ["role"] = "assistant", ["content"] = Request } }, "[{\"name\":\"apiUrl\"}]", null!));
    }

    [Fact]
    public void Original_failed_endpoint_discovery_menu_is_refused_when_endpoint_is_known()
    {
        var refusal = AgentConversationContextBL.RefuseRepeatedApiInputs(new[] { User(Request) }, null!,
            "[{\"id\":\"create_new_api\"},{\"id\":\"select_existing_provider\"},{\"id\":\"other_describe\"}]");
        Assert.Contains("generic endpoint-discovery menu", refusal);
    }

    [Theory]
    [InlineData("Refer to https://example.invalid/help for our company information")]
    [InlineData("API documentation: https://example.invalid/docs; I still need to find the operation")]
    public void Unrelated_or_documentation_links_do_not_count_as_supplied_api_endpoints(string request)
    {
        Assert.Null(AgentConversationContextBL.RefuseRepeatedApiInputs(new[] { User(request) }, "[{\"name\":\"apiUrl\"}]", null!));
    }
}
