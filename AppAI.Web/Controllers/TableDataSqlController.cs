using System;
using App.BL.TenantBusiness;
using AppAI.Web.Controllers.Base;
using Microsoft.AspNetCore.Mvc;

namespace AppAI.Web.Controllers;

[Route("webapi/[controller]/[action]")]
public sealed class TableDataSqlController : SecureBaseController
{
    public sealed class GenerateRequest
    {
        public string TableName { get; set; } = "";
        public string JsonArray { get; set; } = "";
    }

    [HttpPost]
    public IActionResult GenerateTableUpsertQueryFromJsonArray([FromBody] GenerateRequest request)
    {
        try
        {
            return Ok(new { ok = true, sql = AppTableDataSqlBL.GenerateTableUpsertQueryFromJsonArray(request.TableName, request.JsonArray) });
        }
        catch (Exception ex) when (ex is ArgumentException or InvalidOperationException or System.Data.SqlClient.SqlException)
        {
            return BadRequest(new { ok = false, error = ex.Message });
        }
    }
}
