using System;
using System.Collections.Generic;
using System.Data;
using System.Data.Common;
using System.Linq;
using APP.Components.Dto;
using APP.Components.EntityDto;
using APP.Framework;
using Newtonsoft.Json;

namespace App.BL.AIAgent.GenericAgent.WorkflowConfig
{
    /// <summary>One external Transaction edge in ANOTHER Workflow that points at a command of the inspected Workflow.</summary>
    public sealed class WorkflowReference
    {
        public int OwnerTransactionId { get; set; }
        public string OwnerName { get; set; }
        /// <summary>The Composition command (in the owner Workflow) that holds the edge.</summary>
        public int OwnerCommandId { get; set; }
        public string OwnerCommandName { get; set; }
        /// <summary>Command of the inspected Workflow the edge runs.</summary>
        public int TargetCommandId { get; set; }
        public string CommandDisplay { get; set; }
    }

    /// <summary>
    /// "Where used": which OTHER Workflows run a command of this Workflow through an external Transaction edge
    /// (ChildActionList entry with ExternalTransactionId = this Workflow). Used before deleting a command, because
    /// deleting it silently breaks those callers. Only edge references are covered (not Scheduler tasks or menus).
    /// </summary>
    public static class WorkflowUsageFinder
    {
        public const int MaxRows = 500;

        /// <summary>Pure: extracts matching external edges from one command's stored ActionAttribute JSON.</summary>
        public static List<WorkflowReference> ParseReferences(int ownerTransactionId, int ownerCommandId, string ownerCommandName,
            string actionAttributeJson, int targetTransactionId, ISet<int> targetCommandIds)
        {
            var found = new List<WorkflowReference>();
            if (string.IsNullOrWhiteSpace(actionAttributeJson)) return found;
            AppActionAttributeDto attr;
            try { attr = JsonConvert.DeserializeObject<AppActionAttributeDto>(actionAttributeJson); }
            catch { return found; }
            var edges = attr?.ChildActionList;
            if (edges == null) return found;

            foreach (var e in edges)
            {
                if (e == null || e.ExternalTransactionId != targetTransactionId || !e.CommandId.HasValue) continue;
                if (targetCommandIds != null && targetCommandIds.Count > 0 && !targetCommandIds.Contains(e.CommandId.Value)) continue;
                found.Add(new WorkflowReference
                {
                    OwnerTransactionId = ownerTransactionId,
                    OwnerCommandId = ownerCommandId,
                    OwnerCommandName = ownerCommandName,
                    TargetCommandId = e.CommandId.Value,
                    CommandDisplay = e.CommandDisplay
                });
            }
            return found;
        }

        /// <summary>
        /// Scans the command table of the tenant database. <paramref name="commandIds"/> null/empty = any command of the Workflow.
        /// Returns null (and an error) when the scan could not run, so callers can fail closed instead of assuming "unused".
        /// </summary>
        public static List<WorkflowReference> Find(int dataSourceId, int targetTransactionId, IReadOnlyCollection<int> commandIds, out string error)
        {
            error = null;
            try
            {
                var id = dataSourceId > 0 ? dataSourceId : AppDataSourceRegisterBL.GetDefaultDataSourceRegId();
                if (!id.HasValue || id.Value <= 0) { error = "No data source available to check references."; return null; }
                var fixture = AppCacheManagerBL.GetOneDatabaseFixture(id.Value);
                if (fixture == null) { error = "Data source is not available to check references."; return null; }

                // LIKE only narrows the candidates (12 also matches 123); exact matching happens on the parsed JSON.
                var p = fixture.CreateParameter("@Pat");
                p.Value = "%\"ExternalTransactionId\":" + targetTransactionId + "%";
                var dt = fixture.RetriveDataTable(
                    "SELECT TOP (" + (MaxRows * 4) + ") WorkFlowActionID, CommandTransactionID, Name, FormulaExpression " +
                    "FROM dbo.AppProjectWorkFlowAction WHERE FormulaExpression LIKE @Pat AND ISNULL(CommandTransactionID, 0) <> " + targetTransactionId,
                    new List<DbParameter> { p });

                var ids = commandIds == null ? null : new HashSet<int>(commandIds);
                var refs = new List<WorkflowReference>();
                if (dt != null)
                    foreach (DataRow r in dt.Rows)
                    {
                        if (r["CommandTransactionID"] == DBNull.Value) continue;
                        refs.AddRange(ParseReferences(Convert.ToInt32(r["CommandTransactionID"]), Convert.ToInt32(r["WorkFlowActionID"]),
                            r["Name"] as string, r["FormulaExpression"] as string, targetTransactionId, ids));
                        if (refs.Count >= MaxRows) break;
                    }

                FillOwnerNames(fixture, refs);
                return refs.OrderBy(r => r.OwnerTransactionId).ThenBy(r => r.OwnerCommandId).ThenBy(r => r.TargetCommandId).ToList();
            }
            catch (Exception ex)
            {
                error = "Could not check references from other Workflows: " + ex.Message;
                return null;
            }
        }

        private static void FillOwnerNames(DatabaseSchemaMrg.DatabaseFixture fixture, List<WorkflowReference> refs)
        {
            var owners = refs.Select(r => r.OwnerTransactionId).Distinct().ToList();
            if (owners.Count == 0) return;
            var dt = fixture.RetriveDataTable(
                "SELECT TransactionID, TransactionName FROM dbo.AppTransaction WHERE TransactionID IN (" + string.Join(",", owners) + ")",
                new List<DbParameter>());
            if (dt == null) return;
            var names = new Dictionary<int, string>();
            foreach (DataRow r in dt.Rows) names[Convert.ToInt32(r["TransactionID"])] = r["TransactionName"] as string;
            foreach (var r in refs) if (names.TryGetValue(r.OwnerTransactionId, out var n)) r.OwnerName = n;
        }
    }
}
