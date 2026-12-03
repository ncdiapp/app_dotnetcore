using System.Collections.Generic;

namespace AppAI.Web.Models;

/// <summary>
/// Live API → staging tables import for ApiTableImportSetting, with optional runtime parameters.
/// </summary>
public class ExecuteApiTableImportRequest
{
    public int? ImportSettingId { get; set; }

    public Dictionary<string, string> QueryParams { get; set; }

    public Dictionary<string, string> PathParams { get; set; }

    public Dictionary<string, string> Headers { get; set; }
}
