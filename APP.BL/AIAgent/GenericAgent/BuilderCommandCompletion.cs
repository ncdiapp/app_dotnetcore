using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using APP.Components.Dto;
using APP.Components.EntityDto;
using APP.Framework;
using APP.Framework.Plugin;
using Newtonsoft.Json.Linq;

namespace App.BL.AIAgent.GenericAgent
{
    internal static class BuilderCommandCompletion
    {
        internal sealed record Requirement(string TransactionName, string CommandName, string FieldName,
            int ActionType = 42, string TableNameField = null, string JsonArrayField = null,
            string CompositionName = null, bool RequiresSave = false);

        internal static Requirement Parse(IEnumerable<JObject> messages)
        {
            var text = messages?.LastOrDefault(m => m.Value<string>("role") == "user"
                && !string.IsNullOrWhiteSpace(m.Value<string>("content"))
                && !m.Value<string>("content").TrimStart().StartsWith("[platform_continue]", StringComparison.OrdinalIgnoreCase)
                && Regex.IsMatch(m.Value<string>("content"), @"\bmaster[\s-]+detail\s+transaction\b", RegexOptions.IgnoreCase))?.Value<string>("content") ?? "";
            // Handoffs include historical requests before the active Goal. Verify the current branch.
            var goal = Regex.Matches(text, @"(?m)^Goal:\s*\r?\n", RegexOptions.IgnoreCase).Cast<Match>().LastOrDefault();
            if (goal != null)
                text = Regex.Split(text.Substring(goal.Index + goal.Length), @"\r?\n(?:Decisions already made|Relevant tool outcomes|Known inputs and constraints):", RegexOptions.IgnoreCase)[0];
            // A Workflow plan may intentionally delegate only hierarchy creation to App Builder.
            // Do not make that branch own a later Workflow command-configuration step.
            var start = Regex.Match(text, @"\b(?:create|reuse|build|configure)\b[^\r\n]*?\bmaster[\s-]+detail\s+transaction\b", RegexOptions.IgnoreCase);
            if (!start.Success) return null;
            text = text.Substring(start.Index).Split(new[] { "Flow-tree:" }, StringSplitOptions.None)[0].Trim();
            if (!StandaloneTransactionRequest.Matches(text)) return null;
            var transaction = Regex.Match(text, @"master[\s-]+detail\s+transaction\s+(?:""(?<name>[^""]+)""|`(?<name>[^`]+)`|(?<name>\w+))", RegexOptions.IgnoreCase);
            var command = Regex.Match(text, "create\\s+(?:or\\s+update\\s+)?(?:(?:the|a)\\s+)?command\\s+\"([^\"]+)\"", RegexOptions.IgnoreCase);
            if (!transaction.Success || !command.Success) return null;
            var composition = Regex.Match(text, @"\bcreate\s+(?:the\s+|a\s+)?composition(?:\s+command)?\s*,?\s*[""`](?<name>[^""`]+)[""`]", RegexOptions.IgnoreCase);
            var compositionName = composition.Success ? composition.Groups["name"].Value : null;
            var requiresSave = composition.Success && Regex.IsMatch(text.Substring(composition.Index + composition.Length), @"\bsave\b", RegexOptions.IgnoreCase);
            if (Regex.IsMatch(text, @"\b(?:calls?|call)\b[^.\r\n]*\bAPI\b", RegexOptions.IgnoreCase)
                && Regex.IsMatch(text, @"\b(?:full|complete|whole)\s+JSON\b", RegexOptions.IgnoreCase)
                && Regex.IsMatch(text, @"\bentityId\b[^.\r\n]*\bpath\s+parameter\b", RegexOptions.IgnoreCase))
            {
                var output = Regex.Match(text, @"\b(?:stores?|saves?|writes?)\b[^.\r\n]*?\b(?:on|in|into|to)\s+[`""*]*(\w+)[`""*]*\s+field\b", RegexOptions.IgnoreCase);
                return output.Success ? new(transaction.Groups["name"].Value, command.Groups[1].Value,
                    output.Groups[1].Value, 59, CompositionName: compositionName, RequiresSave: requiresSave) : null;
            }
            if (Regex.IsMatch(text, @"Generate Table Upsert SQL From Json Array", RegexOptions.IgnoreCase))
            {
                var table = Regex.Match(text, @"Table name input:\s*field binding to\s+[`""*]*(\w+)", RegexOptions.IgnoreCase);
                var json = Regex.Match(text, @"JSON array input:\s*field binding to\s+[`""*]*(\w+)", RegexOptions.IgnoreCase);
                var output = Regex.Match(text, @"SQL output:\s*[`""*]*(\w+)", RegexOptions.IgnoreCase);
                return table.Success && json.Success && output.Success
                    ? new(transaction.Groups["name"].Value, command.Groups[1].Value, output.Groups[1].Value,
                        89, table.Groups[1].Value, json.Groups[1].Value, compositionName, requiresSave) : null;
            }
            var field = Regex.Match(text, @"record['’]s\s+(\w+)\s+field", RegexOptions.IgnoreCase);
            return transaction.Success && command.Success && field.Success
                ? new(transaction.Groups["name"].Value, command.Groups[1].Value, field.Groups[1].Value,
                    CompositionName: compositionName, RequiresSave: requiresSave) : null;
        }

        internal static string Validate(Requirement request, AppTransactionExDto transaction,
            AppTransactionDataTransferSettingExDto apiTransfer = null)
        {
            if (request == null) return null;
            if (transaction?.Id == null || !string.Equals(transaction.TransactionName, request.TransactionName, StringComparison.OrdinalIgnoreCase))
                return "The requested transaction has not been resolved. Reuse the exact name/root-table match.";
            var units = App.BL.AppBuilderAgent.Plugins.EntityMapWiring.FlattenUnits(
                transaction.AppTransactionUnitList ?? Enumerable.Empty<AppTransactionUnitExDto>());
            var fields = units.SelectMany(u => u.AppTransactionFieldList ?? Enumerable.Empty<AppTransactionFieldExDto>())
                .Where(f => string.Equals(f.DataBaseFieldName, request.FieldName, StringComparison.OrdinalIgnoreCase)).ToList();
            var commands = transaction.CommandActionList?.Where(c =>
                string.Equals(c.Name, request.CommandName, StringComparison.OrdinalIgnoreCase)).ToList();
            if (commands == null || commands.Count != 1)
                return "The requested command is not saved uniquely on this transaction. Use upsert_command, then read it back; do not return yet.";
            var command = commands[0];
            if (request.ActionType == 59)
            {
                var root = transaction.AppTransactionUnitList?.FirstOrDefault();
                var keys = root?.AppTransactionFieldList?.Where(f => f.IsPrimaryKey).ToList();
                var maps = apiTransfer?.AppTransactionSaveAsMappingList?.ToList();
                var pathParameters = apiTransfer?.TargetApiInputParameterList?.Where(p =>
                    p.StartsWith(AppMasterDetailApiFormDataLoadBL.ApiPathParamPrefix, StringComparison.OrdinalIgnoreCase)).ToList();
                if (command.Id == null || command.ActionType != 59
                    || command.CommandTransactionId != Convert.ToInt32(transaction.Id)
                    || command.DataTransferSettingId <= 0 || apiTransfer?.Id == null
                    || command.DataTransferSettingId != Convert.ToInt32(apiTransfer.Id)
                    || apiTransfer.TransactionId != Convert.ToInt32(transaction.Id) || apiTransfer.TransferTypeId != 4
                    || !int.TryParse(apiTransfer.InternalCode, out var apiId) || apiId <= 0
                    || apiTransfer.TargetApiOperationId != apiId
                    || keys?.Count != 1 || maps == null || pathParameters?.Count != 1
                    || !maps.Any(m => m.IsBlankTargetField != true && m.SourceFiledId == Convert.ToInt32(keys[0].Id)
                        && string.Equals(m.Name, pathParameters[0], StringComparison.OrdinalIgnoreCase)
                        && string.IsNullOrWhiteSpace(m.JsonPropertyPathName))
                    || !maps.Any(m => m.IsBlankTargetField == true && string.IsNullOrWhiteSpace(m.Name)
                        && m.JsonPropertyPathName?.Trim() == "$" && !m.SourceFiledId.HasValue
                        && fields.Any(f => f.Id != null && Convert.ToInt32(f.Id) == m.TargetFiledId)))
                    return "The saved Call API (59) command must bind a saved type-4 Data Transfer on this transaction, "
                        + "with the actual API operation, its path parameter mapped from the root record key, and the complete JSON response '$' "
                        + "mapped to the requested field with an empty response name. Use upsert_data_transfer with autoCompleteResponseMappings=false, "
                        + "bind its dataTransferSettingId through upsert_command, and read both back without executing the API.";
                return ValidateComposition(request, transaction, command);
            }
            if (request.ActionType == 89)
            {
                var settings = command.ActionAttribute?.TableUpsertSql;
                var allFields = units.SelectMany(u => u.AppTransactionFieldList ?? Enumerable.Empty<AppTransactionFieldExDto>()).ToList();
                bool MatchesField(CommandSqlInputBindingDto binding, string name) => binding?.Source == "field"
                    && allFields.Any(f => f.Id != null && Convert.ToInt32(f.Id) == binding.FieldId && string.Equals(f.DataBaseFieldName, name, StringComparison.OrdinalIgnoreCase));
                if (command.Id == null || command.ActionType != 89 || command.CommandTransactionId != Convert.ToInt32(transaction.Id)
                    || settings == null || settings.Validate() != null
                    || !MatchesField(settings.TableNameInput, request.TableNameField)
                    || !MatchesField(settings.JsonArrayInput, request.JsonArrayField)
                    || !fields.Any(f => f.Id != null && Convert.ToInt32(f.Id) == settings.ResultFieldId))
                    return "The saved command must belong to this transaction and use Generate Table Upsert SQL From Json Array (89) "
                        + "with the actual requested table-name, JSON-array and SQL-output field bindings. Correct it and read it back without executing SQL.";
                return ValidateComposition(request, transaction, command);
            }
            if (command.Id == null || command.ActionType != 42 || !fields.Any(f =>
                string.Equals(command.NotificationMessage?.Trim(), $"[TF_{f.Id}_{f.DataBaseFieldName}]", StringComparison.Ordinal)))
                return "The saved command must use Execute SQL (42) and the actual requested field sqlToken alone. Correct it and verify without executing SQL.";
            return ValidateComposition(request, transaction, command);
        }

        private static string ValidateComposition(Requirement request, AppTransactionExDto transaction, AppProjectWorkFlowActionExDto command)
        {
            if (string.IsNullOrWhiteSpace(request.CompositionName)) return null;
            var compositions = transaction.CommandActionList.Where(c =>
                string.Equals(c.Name, request.CompositionName, StringComparison.OrdinalIgnoreCase)).ToList();
            const string error = "The requested Composition must be saved uniquely on this transaction with actual local command references "
                + "in the requested order (requested command, then Save (49) when requested). Verify owner, type, child IDs and Sort; "
                + "children must run unconditionally and stop on error. Read back without executing the commands.";
            if (compositions.Count != 1) return error;
            var composition = compositions[0];
            var children = composition.ActionAttribute?.ChildActionList?.OrderBy(c => c?.Sort ?? 0).ToList();
            if (composition.Id == null || composition.ActionType != 200
                || composition.CommandTransactionId != Convert.ToInt32(transaction.Id)
                || composition.ActionAttribute?.IsBatchCommand == true
                || children == null || children.Count != (request.RequiresSave ? 2 : 1)
                || children.Any(c => c == null || !c.Sort.HasValue || !c.CommandId.HasValue
                    || c.ExternalTransactionId.HasValue || !string.IsNullOrEmpty(c.ExternalTransactionRId)
                    || string.IsNullOrWhiteSpace(c.CommandDisplay) || c.IsSkip || c.PredictValue.HasValue
                    || c.IsBatchCommand || c.IsGoToNextCommandWithError == true)
                || children.Select(c => c.Sort).Distinct().Count() != children.Count
                || children[0].CommandId != Convert.ToInt32(command.Id)) return error;
            if (request.RequiresSave)
            {
                var saves = transaction.CommandActionList.Where(c => c.Id != null
                    && Convert.ToInt32(c.Id) == children[1].CommandId).ToList();
                if (saves.Count != 1 || saves[0].ActionType != 49
                    || saves[0].CommandTransactionId != Convert.ToInt32(transaction.Id)) return error;
            }
            return null;
        }

        // Read saved metadata only. Never execute the configured SQL as a completion check.
        internal static (Requirement Request, AppTransactionExDto Transaction, string Error) Check(string skillKey, IEnumerable<JObject> messages, AgentToolContext context)
        {
            if (!BuilderCommandCapabilities.Applies(skillKey)) return (null, null, null);
            var request = Parse(messages);
            if (request == null) return (null, null, null);
            try
            {
                return WithTenantContext(context, () =>
                {
                    var matches = AppTransactionBL.RetrieveAllAppTransactionDto(false)
                        .Where(t => string.Equals(t.TransactionName, request.TransactionName, StringComparison.OrdinalIgnoreCase)).ToList();
                    AppTransactionExDto transaction = null;
                    if (matches.Count == 1)
                    {
                        var id = Convert.ToInt32(matches[0].Id);
                        AppCacheManagerBL.RefreshOnetHierarchyTranscation(id);
                        transaction = AppTransactionBL.GetHierarchyTranscationFromDatabase(id);
                    }
                    var apiCommand = request.ActionType == 59 ? transaction?.CommandActionList?.FirstOrDefault(c =>
                        string.Equals(c.Name, request.CommandName, StringComparison.OrdinalIgnoreCase)) : null;
                    var transfer = apiCommand?.DataTransferSettingId > 0
                        ? AppTransactionDataTransferSettingBL.RetrieveOneAppTransactionDataTransferSettingExDto(apiCommand.DataTransferSettingId.Value) : null;
                    return (request, transaction, Validate(request, transaction, transfer));
                });
            }
            catch (Exception ex) { return (request, null, "Cannot verify saved transaction/command metadata: " + ex.Message); }
        }

        internal static T WithTenantContext<T>(AgentToolContext context, Func<T> read)
        {
            if (context == null || string.IsNullOrWhiteSpace(context.ConnectionString) || string.IsNullOrWhiteSpace(context.DatabaseName)
                || context.UserId <= 0 || context.CompanyId <= 0)
                throw new InvalidOperationException("The captured agent tenant context is required for completion verification.");
            var previous = ServerContext.Instance.CurrnetClientIdentity;
            try
            {
                ServerContext.OverrideThreadIdentity(new AppClientIdentity
                {
                    UserId = context.UserId, CurrentWorkingCompanyId = context.CompanyId,
                    CurrentUserDbConnectionString = context.ConnectionString, CurrentUserDataBaseName = context.DatabaseName,
                    SessionId = context.UserSessionId, DataSourceId = context.DataSourceId,
                    CurrentLoginUserType = context.LoginUserType
                });
                return read();
            }
            finally { ServerContext.OverrideThreadIdentity(previous); }
        }
    }
}
