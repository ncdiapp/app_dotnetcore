#pragma warning disable SKEXP0001
using System.Runtime.CompilerServices;
using App.BL.AIAgent.GenericAgent;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.SemanticKernel;
using Microsoft.SemanticKernel.ChatCompletion;
using Newtonsoft.Json.Linq;

namespace APP.BL.Tests.AIAgent;

public class WorkflowTurnIntentTests
{
    public const string AnalysisRequest = "we have imported PLM entity json data into table PlmImportQuery_EntityTable, and imported real entity table data into Plm_ tables.\ncan we use query to create appentityinfo for each plm entity? don't change any workflow or transaciton, only analyze the PlmImportQuery_EntityTable and the imported entity tables, and give me the answer.";
    public const string Correction = "only answer question, dno't create workflow.";

    private static List<JObject> MisroutedHistory() => new()
    {
        new() { ["role"] = "user", ["content"] = AnalysisRequest },
        new() { ["role"] = "assistant", ["content"] = "Review the Steps. Approve to create, configure, validate, save and add the new Workflow to the Workflow Automation menu." },
        new() { ["role"] = "user", ["content"] = "Stay / revise before starting", ["askUserAnswer"] = true },
        new() { ["role"] = "assistant", ["content"] = "Waiting for you to approve the plan before we start." }
    };

    private sealed class IntentModel : IChatCompletionService
    {
        public ChatHistory? Received { get; private set; }
        public PromptExecutionSettings? Settings { get; private set; }
        public Kernel? ReceivedKernel { get; private set; }
        public string Response { get; init; } = "{\"intent\":\"analyze\"}";
        public Exception? Failure { get; init; }
        public int FailuresBeforeSuccess { get; init; } = int.MaxValue;
        public int Calls { get; private set; }
        public IReadOnlyDictionary<string, object?> Attributes { get; } = new Dictionary<string, object?>();

        public Task<IReadOnlyList<ChatMessageContent>> GetChatMessageContentsAsync(ChatHistory chatHistory,
            PromptExecutionSettings? executionSettings = null, Kernel? kernel = null, CancellationToken cancellationToken = default)
        {
            Calls++;
            Received = chatHistory;
            Settings = executionSettings;
            ReceivedKernel = kernel;
            if (Failure != null && Calls <= FailuresBeforeSuccess) throw Failure;
            return Task.FromResult<IReadOnlyList<ChatMessageContent>>(new[] { new ChatMessageContent(AuthorRole.Assistant, Response) });
        }

        public async IAsyncEnumerable<StreamingChatMessageContent> GetStreamingChatMessageContentsAsync(ChatHistory chatHistory,
            PromptExecutionSettings? executionSettings = null, Kernel? kernel = null,
            [EnumeratorCancellation] CancellationToken cancellationToken = default)
        {
            await Task.CompletedTask;
            yield break;
        }
    }

    private static Kernel KernelFor(IntentModel model)
    {
        var builder = Kernel.CreateBuilder();
        builder.Services.AddSingleton<IChatCompletionService>(model);
        return builder.Build();
    }

    [Theory]
    [InlineData(AnalysisRequest)]
    [InlineData(Correction)]
    public async Task Actual_incident_turns_use_model_intent_even_when_legacy_keywords_demand_construction(string request)
    {
        var history = MisroutedHistory();
        // Reproduces the old false-positive for both the original question and the correction.
        Assert.True(AgentPlanPlannerBL.LooksNeedsWorkflowConstructionPlan(request, history));
        var model = new IntentModel();
        var intent = await WorkflowTurnIntent.ClassifyAsync(request, history, KernelFor(model), default);

        Assert.Equal(1, model.Calls);
        Assert.True(intent.ReadOnly);
        Assert.False(intent.UsesConstructionPlan);
        Assert.Equal(WorkflowIntentKind.Analyze, intent.Kind);
        Assert.Equal(2, model.Received!.Count);
        var payload = JObject.Parse(model.Received.Last().Content!);
        Assert.Equal(request, payload.Value<string>("currentRequest"));
        Assert.Equal("user", payload["recentChat"]![0]!.Value<string>("role"));
        Assert.Equal("assistant", payload["recentChat"]![1]!.Value<string>("role"));
        Assert.Equal("Stay / revise before starting", payload["recentChat"]![2]!.Value<string>("content"));
        Assert.True(payload["recentChat"]![2]!.Value<bool>("isInteractionAnswer"));
        Assert.DoesNotContain("planApprovalAnswer", model.Received.Last().Content);
        Assert.Contains("latest explicit user instruction overrides", model.Received[0].Content);
        Assert.DoesNotContain("First step MUST", model.Received[0].Content);
        Assert.Null(model.Settings);
        Assert.Null(model.ReceivedKernel);
    }

    [Theory]
    [InlineData("Create a Workflow with DataSet select * from PlmImportQuery_EntityTable and iterate by EntityId. Do not run it.", "create", WorkflowIntentKind.Create, false, true)]
    [InlineData("新建导入关系数据的工作流，保存但不要运行。", "create", WorkflowIntentKind.Create, false, true)]
    [InlineData("Change the iteration key on existing Workflow 2261.", "modify", WorkflowIntentKind.Modify, false, false)]
    [InlineData("Show the tasks on Workflow 2261.", "inspect", WorkflowIntentKind.Inspect, true, false)]
    [InlineData("Continue the approved build.", "continue", WorkflowIntentKind.Continue, false, true)]
    [InlineData("Continue analyzing those tables, don't change configuration.", "analyze", WorkflowIntentKind.Analyze, true, false)]
    [InlineData("Create a Master-Detail transaction on this table, no Workflow.", "other_action", WorkflowIntentKind.OtherAction, false, false)]
    [InlineData("Schedule the existing Workflow daily.", "schedule", WorkflowIntentKind.Schedule, false, false)]
    public async Task Model_result_selects_the_mode_without_keyword_overrides(string request, string answer,
        object expected, bool readOnly, bool construction)
    {
        var model = new IntentModel { Response = "{\"intent\":\"" + answer + "\"}" };
        var intent = await WorkflowTurnIntent.ClassifyAsync(request, MisroutedHistory(), KernelFor(model), default);
        Assert.Equal((WorkflowIntentKind)expected, intent.Kind);
        Assert.Equal(readOnly, intent.ReadOnly);
        Assert.Equal(construction, intent.UsesConstructionPlan);
        Assert.Equal(request, JObject.Parse(model.Received!.Last().Content!).Value<string>("currentRequest"));
    }

    [Theory]
    [InlineData("")]
    [InlineData("Build the workflow now")]
    [InlineData("{}")]
    [InlineData("{\"intent\":\"something_else\"}")]
    [InlineData("{\"intent\":{\"create\":true}}")]
    [InlineData("[]")]
    public async Task Invalid_model_response_disables_construction_instead_of_falling_back_to_keywords(string response)
    {
        var model = new IntentModel { Response = response };
        var intent = await WorkflowTurnIntent.ClassifyAsync(AnalysisRequest, MisroutedHistory(), KernelFor(model), default);
        Assert.Equal(WorkflowIntentKind.Unclear, intent.Kind);
        Assert.True(intent.ReadOnly);
        Assert.False(intent.UsesConstructionPlan);
    }

    [Fact]
    public async Task Model_failure_is_read_only_and_cancellation_propagates()
    {
        var failed = new IntentModel { Failure = new InvalidOperationException("model unavailable") };
        var intent = await WorkflowTurnIntent.ClassifyAsync(AnalysisRequest, null, KernelFor(failed), default);
        Assert.True(intent.ReadOnly);
        Assert.False(intent.UsesConstructionPlan);
        Assert.True(intent.ClassificationFailed);
        Assert.Equal(2, failed.Calls);
        var cancelled = new IntentModel { Failure = new OperationCanceledException() };
        await Assert.ThrowsAsync<OperationCanceledException>(() =>
            WorkflowTurnIntent.ClassifyAsync(AnalysisRequest, null, KernelFor(cancelled), default));
    }

    [Fact]
    public void Fenced_json_is_supported_and_current_request_is_not_truncated_by_long_history()
    {
        Assert.Equal(WorkflowIntentKind.Analyze, WorkflowTurnIntent.Parse("```json\n{\"intent\":\"analyze\"}\n```").Kind);
        var request = new string('x', 12000) + " only analyze; do not create Workflow";
        var history = Enumerable.Range(0, 30).Select(i => new JObject
            { ["role"] = i % 2 == 0 ? "user" : "assistant", ["content"] = new string('y', 20000) }).ToList();
        var payload = JObject.Parse(WorkflowTurnIntent.BuildClassificationPrompt(request, history).Last().Content!);
        Assert.Equal(request, payload.Value<string>("currentRequest"));
        Assert.Equal(10, ((JArray)payload["recentChat"]!).Count);
        Assert.All((JArray)payload["recentChat"]!, m => Assert.True(m.Value<string>("content")!.Length <= 4000));
    }

    [Fact]
    public async Task Workflow13_transient_503_retries_creation_classification_without_falling_back_to_inspection()
    {
        const string request = "Create and fully configure a workflow \"3.1 Create All Entity Tables\". "
            + "Iterate over each row in dbo.Plm_EntityList___PLM_GetAllEntityList, using EntityID as the loop key. "
            + "Call the existing child workflow named \"2.2 Create One Entity Table\". Save without running.";
        var model = new IntentModel
        {
            Failure = new HttpRequestException("Service Unavailable", null, System.Net.HttpStatusCode.ServiceUnavailable),
            FailuresBeforeSuccess = 1, Response = "{\"intent\":\"create\"}"
        };
        var intent = await WorkflowTurnIntent.ClassifyAsync(request, null, KernelFor(model), default);
        Assert.Equal(2, model.Calls);
        Assert.Equal(WorkflowIntentKind.Create, intent.Kind);
        Assert.True(intent.UsesConstructionPlan);
        Assert.False(intent.ClassificationFailed);
        Assert.False(intent.ReadOnly);
    }

    [Fact]
    public async Task Unavailable_or_invalid_classifier_is_distinct_from_a_legitimately_unclear_user_request()
    {
        var model = new IntentModel { Response = "not JSON" };
        var failed = await WorkflowTurnIntent.ClassifyAsync("Create a workflow", null, KernelFor(model), default);
        Assert.Equal(2, model.Calls);
        Assert.True(failed.ClassificationFailed);
        Assert.False(WorkflowTurnIntent.Parse("{\"intent\":\"unclear\"}").ClassificationFailed);
    }
}
