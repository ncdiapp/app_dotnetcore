using APP.Components.Dto.WorkflowScheduler;
using AppAI.Web.Services;
using Microsoft.AspNetCore.Mvc;
using System.Security.Cryptography;
using System.Text;

namespace AppAI.Web.Controllers;

[ApiController]
[Route("internal/workflow-scheduler")]
public sealed class InternalWorkflowSchedulerController : ControllerBase
{
    private readonly IConfiguration _configuration;
    private readonly WorkflowSchedulerLeaseService _leaseService;

    public InternalWorkflowSchedulerController(
        IConfiguration configuration,
        WorkflowSchedulerLeaseService leaseService)
    {
        _configuration = configuration;
        _leaseService = leaseService;
    }

    [HttpPost("leases/claim")]
    public async Task<ActionResult<IReadOnlyList<WorkflowScheduleLeaseDto>>> ClaimLeases(
        [FromBody] WorkflowScheduleLeaseRequestDto request,
        CancellationToken cancellationToken)
    {
        if (!IsAuthorizedRunner())
            return Unauthorized();

        try
        {
            return Ok(await _leaseService.ClaimDueAsync(request, cancellationToken).ConfigureAwait(false));
        }
        catch (ArgumentException ex)
        {
            return BadRequest(new { Error = ex.Message });
        }
    }

    private bool IsAuthorizedRunner()
    {
        var expected = _configuration["WorkflowScheduler:InternalRunnerKey"];
        var actual = Request.Headers["X-App-Workflow-Runner-Key"].FirstOrDefault();
        return !string.IsNullOrWhiteSpace(expected)
            && !string.IsNullOrWhiteSpace(actual)
            && CryptographicOperations.FixedTimeEquals(
                Encoding.UTF8.GetBytes(expected), Encoding.UTF8.GetBytes(actual));
    }
}
