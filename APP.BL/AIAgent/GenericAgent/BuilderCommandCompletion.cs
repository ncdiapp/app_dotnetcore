using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using APP.Components.EntityDto;
using Newtonsoft.Json.Linq;

namespace App.BL.AIAgent.GenericAgent
{
    internal static class BuilderCommandCompletion
    {
        internal sealed record Requirement(string TransactionName, string CommandName, string FieldName,
            int ActionType = 42, string TableNameField = null, string JsonArrayField = null);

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
            var command = Regex.Match(text, "create\\s+(?:or\\s+update\\s+)?(?:the\\s+)?command\\s+\"([^\"]+)\"", RegexOptions.IgnoreCase);
            if (!transaction.Success || !command.Success) return null;
            if (Regex.IsMatch(text, @"Generate Table Upsert SQL From Json Array", RegexOptions.IgnoreCase))
            {
                var table = Regex.Match(text, @"Table name input:\s*field binding to\s+[`""*]*(\w+)", RegexOptions.IgnoreCase);
                var json = Regex.Match(text, @"JSON array input:\s*field binding to\s+[`""*]*(\w+)", RegexOptions.IgnoreCase);
                var output = Regex.Match(text, @"SQL output:\s*[`""*]*(\w+)", RegexOptions.IgnoreCase);
                return table.Success && json.Success && output.Success
                    ? new(transaction.Groups["name"].Value, command.Groups[1].Value, output.Groups[1].Value,
                        89, table.Groups[1].Value, json.Groups[1].Value) : null;
            }
            var field = Regex.Match(text, @"record['’]s\s+(\w+)\s+field", RegexOptions.IgnoreCase);
            return transaction.Success && command.Success && field.Success
                ? new(transaction.Groups["name"].Value, command.Groups[1].Value, field.Groups[1].Value) : null;
        }

        internal static string Validate(Requirement request, AppTransactionExDto transaction)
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
                return null;
            }
            if (command.Id == null || command.ActionType != 42 || !fields.Any(f =>
                string.Equals(command.NotificationMessage?.Trim(), $"[TF_{f.Id}_{f.DataBaseFieldName}]", StringComparison.Ordinal)))
                return "The saved command must use Execute SQL (42) and the actual requested field sqlToken alone. Correct it and verify without executing SQL.";
            return null;
        }

        // Read saved metadata only. Never execute the configured SQL as a completion check.
        internal static (Requirement Request, AppTransactionExDto Transaction, string Error) Check(string skillKey, IEnumerable<JObject> messages)
        {
            if (!BuilderCommandCapabilities.Applies(skillKey)) return (null, null, null);
            var request = Parse(messages);
            if (request == null) return (null, null, null);
            try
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
                return (request, transaction, Validate(request, transaction));
            }
            catch (Exception ex) { return (request, null, "Cannot verify saved transaction/command metadata: " + ex.Message); }
        }
    }
}
