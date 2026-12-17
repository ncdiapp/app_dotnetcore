using App.BL.GenericAgent;
using AppAI.Web.Controllers.Base;
using APP.Framework.Communication;
using Microsoft.AspNetCore.Mvc;
using App.BL.AIAgent.GenericAgent;
using APP.Components.EntityDto;
using APP.Framework.Validation;
using System;

namespace AppAI.Web.Controllers;

[Route("webapi/[controller]/[action]")]
public class CommandAiController : SecureBaseController
{
    [HttpPost]
    public OperationCallResult<PromptLlmPromptResolution> PreviewPrompt([FromBody] CommandLlmPromptPreviewRequestDto request)
    {
        var result = new OperationCallResult<PromptLlmPromptResolution>();
        try { result.Object = PromptLlmExecutionBL.Preview(request); }
        catch (Exception ex)
        {
            result.ValidationResult.Items.Add(new ValidationItem(typeof(CommandLlmPromptSettingDto),
                "PromptAiLlm_PreviewError", ValidationItemType.Error, ex.Message));
        }
        return result;
    }

    [HttpGet]
    public OperationCallResult<object> GetLlmInfo() => new()
    {
        Object = new
        {
            Provider = AIConfigSettingBL.GetProvider(),
            Model = AIConfigSettingBL.GetModel(),
            IsConfigured = AIConfigSettingBL.IsConfigured()
        }
    };
}
