using System.Security.Cryptography;
using System.Text;
using APP.Components.Dto.WorkflowScheduler;
using AppAI.Web.Services;
using Microsoft.AspNetCore.Mvc;

namespace AppAI.Web.Controllers;

[ApiController]
[Route("internal/workflow-runtime")]
public sealed class InternalWorkflowRuntimeController : ControllerBase
{
    private readonly IConfiguration _configuration;
    private readonly WorkflowRuntimeRunStartService _runStartService;

    public InternalWorkflowRuntimeController(
        IConfiguration configuration,
        WorkflowRuntimeRunStartService runStartService)
    {
        _configuration = configuration;
        _runStartService = runStartService;
    }

    [HttpPost("runs/start")]
    public async Task<ActionResult<WorkflowRunAcceptedDto>> StartRun(
        [FromBody] WorkflowRunStartRequestDto request,
        CancellationToken cancellationToken)
    {
        if (!IsAuthorizedRunner())
            return Unauthorized();

        try
        {
            return Ok(await _runStartService.StartAsync(request, cancellationToken).ConfigureAwait(false));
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
