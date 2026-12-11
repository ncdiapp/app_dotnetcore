using System;
using System.Threading;
using System.Threading.Tasks;
using APP.Components.Dto.WorkflowScheduler;

namespace App.BL.WorkflowScheduler;

/// <summary>
/// Lets APP.BL agent tools invoke Web-hosted Run Now without referencing AppAI.Web.
/// Wired once at Web host startup.
/// </summary>
public static class WorkflowScheduleAgentBridge
{
    public static Func<long, CancellationToken, Task<WorkflowRunAcceptedDto>>? RunNowAsync { get; set; }

    public static Task<WorkflowRunAcceptedDto> RunNowOrThrowAsync(long jobId, CancellationToken cancellationToken = default)
    {
        var fn = RunNowAsync;
        if (fn == null)
            throw new InvalidOperationException(
                "Workflow scheduler Run Now is not available in this host (bridge not wired). Use the Schedule UI or restart AppAI.Web.");
        return fn(jobId, cancellationToken);
    }
}
