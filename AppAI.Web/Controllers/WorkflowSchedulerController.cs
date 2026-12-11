using App.BL;
using APP.Components.Dto.WorkflowScheduler;
using APP.Components.Dto;
using AppAI.Web.Controllers.Base;
using AppAI.Web.Services;
using APP.Framework;
using Microsoft.AspNetCore.Mvc;

namespace AppAI.Web.Controllers;

[Route("webapi/[controller]/[action]")]
public sealed class WorkflowSchedulerController : SecureBaseController
{
    private readonly WorkflowSchedulerJobService _jobService;

    public WorkflowSchedulerController(WorkflowSchedulerJobService jobService)
    {
        _jobService = jobService;
    }

    [HttpPost]
    public async Task<ActionResult<WorkflowScheduleJobDto>> SetupJob(
        [FromBody] WorkflowScheduleJobDto request,
        CancellationToken cancellationToken)
    {
        try
        {
            if (ServerContext.Instance.CurrnetClientIdentity is not AppClientIdentity identity)
                return Unauthorized(new { Error = "An authenticated tenant session is required." });

            return Ok(await _jobService.SetupJobAsync(request, identity, cancellationToken).ConfigureAwait(false));
        }
        catch (ArgumentException ex)
        {
            return BadRequest(new { Error = ex.Message });
        }
        catch (InvalidOperationException ex)
        {
            return UnprocessableEntity(new { Error = ex.Message });
        }
    }

    [HttpPost]
    public ActionResult<WorkflowSchedulePreviewDto> Preview(
        [FromBody] WorkflowScheduleDefinition request)
    {
        return Ok(App.BL.WorkflowScheduler.WorkflowScheduleCalculator.Preview(
            request, DateTimeOffset.UtcNow, 5));
    }

    [HttpGet]
    public async Task<ActionResult<IReadOnlyList<WorkflowScheduleJobDto>>> ListJobs(
        [FromQuery] int workflowTransactionId,
        CancellationToken cancellationToken)
    {
        try
        {
            if (ServerContext.Instance.CurrnetClientIdentity is not AppClientIdentity identity)
                return Unauthorized(new { Error = "An authenticated tenant session is required." });

            return Ok(await _jobService.ListJobsAsync(workflowTransactionId, identity, cancellationToken)
                .ConfigureAwait(false));
        }
        catch (ArgumentException ex)
        {
            return BadRequest(new { Error = ex.Message });
        }
        catch (InvalidOperationException ex)
        {
            return UnprocessableEntity(new { Error = ex.Message });
        }
    }

    [HttpGet]
    public async Task<ActionResult<WorkflowScheduleJobDto>> GetJob(
        [FromQuery] long jobId,
        CancellationToken cancellationToken)
    {
        try
        {
            if (ServerContext.Instance.CurrnetClientIdentity is not AppClientIdentity identity)
                return Unauthorized(new { Error = "An authenticated tenant session is required." });

            return Ok(await _jobService.GetJobAsync(jobId, identity, cancellationToken).ConfigureAwait(false));
        }
        catch (ArgumentException ex)
        {
            return BadRequest(new { Error = ex.Message });
        }
        catch (InvalidOperationException ex)
        {
            return UnprocessableEntity(new { Error = ex.Message });
        }
    }

    [HttpPost]
    public async Task<ActionResult<WorkflowScheduleJobDto>> SetJobStatus(
        [FromBody] WorkflowScheduleSetJobStatusRequestDto request,
        CancellationToken cancellationToken)
    {
        try
        {
            if (ServerContext.Instance.CurrnetClientIdentity is not AppClientIdentity identity)
                return Unauthorized(new { Error = "An authenticated tenant session is required." });

            return Ok(await _jobService.SetJobStatusAsync(request, identity, cancellationToken).ConfigureAwait(false));
        }
        catch (ArgumentException ex)
        {
            return BadRequest(new { Error = ex.Message });
        }
        catch (InvalidOperationException ex)
        {
            return UnprocessableEntity(new { Error = ex.Message });
        }
    }

    [HttpGet]
    public async Task<ActionResult<IReadOnlyList<WorkflowScheduleRunDto>>> ListRuns(
        [FromQuery] long jobId,
        [FromQuery] int take = 20,
        CancellationToken cancellationToken = default)
    {
        try
        {
            if (ServerContext.Instance.CurrnetClientIdentity is not AppClientIdentity identity)
                return Unauthorized(new { Error = "An authenticated tenant session is required." });

            return Ok(await _jobService.ListRunsAsync(jobId, take, identity, cancellationToken).ConfigureAwait(false));
        }
        catch (ArgumentException ex)
        {
            return BadRequest(new { Error = ex.Message });
        }
        catch (InvalidOperationException ex)
        {
            return UnprocessableEntity(new { Error = ex.Message });
        }
    }

    [HttpPost]
    public async Task<ActionResult<WorkflowRunAcceptedDto>> RunNow(
        [FromBody] WorkflowScheduleJobIdRequestDto request,
        CancellationToken cancellationToken)
    {
        try
        {
            if (ServerContext.Instance.CurrnetClientIdentity is not AppClientIdentity identity)
                return Unauthorized(new { Error = "An authenticated tenant session is required." });

            return Ok(await _jobService.RunNowAsync(request.JobId, identity, cancellationToken).ConfigureAwait(false));
        }
        catch (ArgumentException ex)
        {
            return BadRequest(new { Error = ex.Message });
        }
        catch (InvalidOperationException ex)
        {
            return UnprocessableEntity(new { Error = ex.Message });
        }
        catch (Exception ex)
        {
            return UnprocessableEntity(new { Error = ex.Message });
        }
    }

    [HttpPost]
    public async Task<ActionResult> DeleteJob(
        [FromBody] WorkflowScheduleJobIdRequestDto request,
        CancellationToken cancellationToken)
    {
        try
        {
            if (ServerContext.Instance.CurrnetClientIdentity is not AppClientIdentity identity)
                return Unauthorized(new { Error = "An authenticated tenant session is required." });

            await _jobService.DeleteJobAsync(request.JobId, identity, cancellationToken).ConfigureAwait(false);
            return Ok(new { IsSuccessful = true, JobId = request.JobId });
        }
        catch (ArgumentException ex)
        {
            return BadRequest(new { Error = ex.Message });
        }
        catch (InvalidOperationException ex)
        {
            return UnprocessableEntity(new { Error = ex.Message });
        }
    }

    /// <summary>
    /// Creates a harmless root-only workflow and schedules one run through the
    /// CompanyWinScheduleUser execution identity. This is intended for smoke tests.
    /// </summary>
    [HttpPost]
    public async Task<ActionResult<WinScheduleUserSmokeTestResponseDto>> CreateWinScheduleUserSmokeTest(
        [FromBody] WinScheduleUserSmokeTestRequestDto? request,
        CancellationToken cancellationToken)
    {
        request ??= new WinScheduleUserSmokeTestRequestDto();
        var delaySeconds = Math.Clamp(request.DelaySeconds, 15, 3600);
        if (ServerContext.Instance.CurrnetClientIdentity is not AppClientIdentity identity
            || identity.CurrentWorkingCompanyId == null
            || identity.DataSourceId <= 0)
            return Unauthorized(new { Error = "An authenticated company session is required." });

        var companyId = Convert.ToInt32(identity.CurrentWorkingCompanyId);
        if (companyId <= 0)
            return BadRequest(new { Error = "The current session has no active company." });

        var workflowName = $"WinScheduleUser Smoke Test {DateTime.UtcNow:yyyyMMddHHmmss}";
        var createdWorkflow = WorkflowDefinitionFactory.CreateWorkflow(
            workflowName,
            saasApplicationId: null,
            dataSourceFrom: identity.DataSourceId);

        if (createdWorkflow == null || !createdWorkflow.IsSuccessful || createdWorkflow.Object == null)
        {
            var error = createdWorkflow?.ValidationResult?.LocalizedErrors;
            return UnprocessableEntity(new
            {
                Error = string.IsNullOrWhiteSpace(error) ? "The smoke-test workflow could not be created." : error
            });
        }

        var workflowTransactionId = Convert.ToInt32(createdWorkflow.Object.Id);
        var scheduledForUtc = DateTimeOffset.UtcNow.AddSeconds(delaySeconds);
        var scheduledForLocal = DateTime.SpecifyKind(scheduledForUtc.UtcDateTime, DateTimeKind.Unspecified);
        var job = await _jobService.SetupJobAsync(new WorkflowScheduleJobDto
        {
            TenantId = companyId,
            CompanyId = companyId,
            WorkflowTransactionId = workflowTransactionId,
            JobName = workflowName,
            Schedule = new WorkflowScheduleDefinition
            {
                ScheduleType = WorkflowScheduleType.Once,
                StartAtLocal = scheduledForLocal,
                TimeZoneId = TimeZoneInfo.Utc.Id,
                RepeatEvery = 1,
                OverlapPolicy = WorkflowOverlapPolicy.QueueOne,
                MisfirePolicy = WorkflowMisfirePolicy.RunOnce
            },
            RetryPolicy = WorkflowRetryPolicy.ManualOnly,
            ParameterSnapshotJson = "{}",
            RequestedExecutionIdentity = $"CompanyWinScheduleUser:{companyId}"
        }, identity, cancellationToken).ConfigureAwait(false);

        return Ok(new WinScheduleUserSmokeTestResponseDto
        {
            WorkflowTransactionId = workflowTransactionId,
            JobId = job.JobId,
            ScheduledForUtc = scheduledForUtc,
            ExecutionIdentity = $"CompanyWinScheduleUser:{companyId}"
        });
    }
}
