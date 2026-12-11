using App.BL.AIAgent.GenericAgent;
using Newtonsoft.Json.Linq;
using Xunit;

namespace APP.BL.Tests.AIAgent;

public class AgentPlanSchedulerIntentTests
{
    [Theory]
    [InlineData("change the frequency to every one hour. then create a new schedule job to run every 30 minutes.")]
    [InlineData("Create a schedule for this Workflow every day at 9am")]
    [InlineData("Run Now for the existing schedule job")]
    [InlineData("turn auto-run on for job 12")]
    [InlineData("setup job hourly")]
    public void Scheduler_request_is_detected_from_current_message(string msg)
        => Assert.True(AgentPlanBL.LooksLikeSchedulerRequest(msg));

    [Theory]
    [InlineData("import this JSON sample into a Workflow")]
    [InlineData("add an Import task and bind the setting")]
    [InlineData("hello")]
    public void Non_scheduler_messages_are_not_scheduler_requests(string msg)
        => Assert.False(AgentPlanBL.LooksLikeSchedulerRequest(msg));

    [Fact]
    public void Scheduler_message_does_not_reopen_live_import_even_with_import_history()
    {
        var history = new List<JObject>
        {
            new JObject
            {
                ["role"] = "user",
                ["content"] = "Import this JSON sample and configure a live Workflow import."
            },
            new JObject
            {
                ["role"] = "assistant",
                ["content"] = "Approve the Live import via Workflow plan to continue."
            }
        };

        var msg = "change the frequency to every one hour. then create a new schedule job to run every 30 minutes.";
        Assert.True(AgentPlanBL.LooksLikeSchedulerRequest(msg));
        Assert.False(AgentPlanBL.LooksWorkflowOwnedLiveImport(msg, history));
    }
}
