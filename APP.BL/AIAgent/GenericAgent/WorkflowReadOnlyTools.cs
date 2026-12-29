using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.SemanticKernel;
using Microsoft.SqlServer.TransactSql.ScriptDom;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace App.BL.AIAgent.GenericAgent
{
    /// <summary>Explicitly reviewed local reads. Tool names/descriptions alone cannot grant write access.</summary>
    internal static class WorkflowReadOnlyTools
    {
        private static readonly Dictionary<string, HashSet<string>> Methods = new(StringComparer.OrdinalIgnoreCase)
        {
            ["App.BL.AppBuilderAgent.Plugins.DataQueryPlugin"] = Set("ExecuteSql", "CheckTableExists"),
            ["App.BL.AppBuilderAgent.Plugins.SchemaBuilderPlugin"] = Set("GetTableSchema"),
            ["App.BL.AppBuilderAgent.Plugins.PlatformExplorerPlugin"] = Set("ExplorePlatform", "SearchPlatform",
                "ListApplications", "GetDatabaseTables", "GetExistingTransactions", "GetTransactionDetails"),
            ["App.BL.AppBuilderAgent.Plugins.EntityDataSourcePlugin"] = Set("ListEntityDataSources"),
            ["App.BL.AIAgent.GenericAgent.Plugins.SchemaContextPlugin"] = Set("GetDatabaseSchema"),
            ["App.BL.AIAgent.GenericAgent.Plugins.AgentFilePlugin"] = Set("List", "Read"),
            ["App.BL.AIAgent.GenericAgent.Plugins.FormConfigPlugin"] = Set("GetCurrentTransactionConfig", "GetUnitFields",
                "FindFields", "GetCommands", "GetCommandDetail", "GetDataTransfers", "GetDataTransferDetail",
                "GetDataLoads", "GetDataLoadDetail", "ListAvailableDatasets", "GetMessageTemplates", "GetMessageTemplateDetail"),
            ["App.BL.AIAgent.GenericAgent.Plugins.WorkflowConfigPlugin"] = Set("GetModuleAndTaskConfigGuide",
                "ListWorkflows", "GetTasksHierarchy", "Validate", "GetWhereUsedByOtherWorkflows", "GetOneTaskConfig",
                "ListRuns", "GetRun", "FindPromptSkills", "VerifyApiLlmSqlPipeline")
        };

        private static HashSet<string> Set(params string[] values) => new(values, StringComparer.OrdinalIgnoreCase);

        internal static bool IsAllowed(string toolType, string config)
        {
            if (!string.Equals(toolType, "BuiltIn", StringComparison.OrdinalIgnoreCase)) return false;
            try
            {
                var value = JObject.Parse(config ?? "{}");
                var type = (value["TypeName"] ?? value["typeName"])?.ToString();
                var method = (value["MethodName"] ?? value["methodName"])?.ToString();
                return type != null && method != null && Methods.TryGetValue(type, out var methods) && methods.Contains(method);
            }
            catch (JsonException) { return false; }
        }

        internal static string ValidateArguments(string config, IReadOnlyDictionary<string, string> args)
        {
            var value = JObject.Parse(config ?? "{}");
            var type = (value["TypeName"] ?? value["typeName"])?.ToString();
            var method = (value["MethodName"] ?? value["methodName"])?.ToString();
            if (string.Equals(type, "App.BL.AppBuilderAgent.Plugins.DataQueryPlugin", StringComparison.OrdinalIgnoreCase)
                && string.Equals(method, "ExecuteSql", StringComparison.OrdinalIgnoreCase))
            {
                var sql = args.FirstOrDefault(p => string.Equals(p.Key, "sql", StringComparison.OrdinalIgnoreCase)).Value;
                return IsReadOnlySelect(sql) ? null : "This turn permits only a single read-only SELECT; SELECT INTO, sequence updates and executable SQL are disabled.";
            }
            return null;
        }

        internal static bool IsReadOnlySelect(string sql)
        {
            if (string.IsNullOrWhiteSpace(sql)) return false;
            var fragment = new TSql160Parser(true).Parse(new StringReader(sql), out var errors);
            if (errors.Count > 0 || fragment is not TSqlScript script || script.Batches.Count != 1
                || script.Batches[0].Statements.Count != 1
                || script.Batches[0].Statements[0] is not SelectStatement select || select.Into != null) return false;
            var visitor = new SequenceWriteVisitor();
            select.Accept(visitor);
            return !visitor.HasWrite;
        }

        private sealed class SequenceWriteVisitor : TSqlFragmentVisitor
        {
            internal bool HasWrite { get; private set; }
            public override void ExplicitVisit(NextValueForExpression node) { HasWrite = true; }
        }

        internal static void RestrictKernel(Kernel kernel, ISet<KernelFunction> allowed)
        {
            var plugins = kernel.Plugins.Select(p => KernelPluginFactory.CreateFromFunctions(p.Name, p.Description,
                p.Where(allowed.Contains))).Where(p => p.Any()).ToList();
            kernel.Plugins.Clear();
            foreach (var plugin in plugins) kernel.Plugins.Add(plugin);
        }
    }
}
