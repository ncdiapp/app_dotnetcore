using App.BL.GenericAgent;
using AppAI.Web.Controllers.Base;
using APP.Framework.Communication;
using Microsoft.AspNetCore.Mvc;

namespace AppAI.Web.Controllers;

[Route("webapi/[controller]/[action]")]
public class CommandAiController : SecureBaseController
{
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
