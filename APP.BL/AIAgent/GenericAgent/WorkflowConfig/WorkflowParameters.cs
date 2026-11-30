using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using APP.Components.Dto;
using APP.Components.EntityDto;
using Newtonsoft.Json.Linq;

namespace App.BL.AIAgent.GenericAgent.WorkflowConfig
{
    /// <summary>
    /// Lightweight, mutable model of ONE Workflow parameter (a Transaction Field of the root unit; design §21.3).
    /// The pure applier changes this model for preview and for apply; only <see cref="WorkflowParameterModel.WriteBack"/> /
    /// <see cref="WorkflowParameterModel.BuildNewField"/> touch platform DTOs.
    /// Only the three settings the Parameter panel lets a user edit without side effects are modelled: Name (DisplayName),
    /// DefaultValue and "Mapping To Batch Log Description". The database field name / formula token is NEVER changed.
    /// </summary>
    public sealed class WorkflowParam
    {
        /// <summary>Real field id; 0 while the parameter only exists in the plan (add_param).</summary>
        public int Id { get; set; }
        /// <summary>Plan key of an add_param (null for existing parameters).</summary>
        public string Key { get; set; }
        public string DisplayName { get; set; }
        public string DataBaseFieldName { get; set; }
        public string DefaultValue { get; set; }
        public bool IsLogDescription { get; set; }
        public bool IsTemp { get; set; }
        public bool IsPrimaryKey { get; set; }
        /// <summary>Same rule as the editor's Remove Field: temp fields and fields named UserDefined*.</summary>
        public bool IsRemovable { get; set; }
        public bool IsNew { get; set; }
        /// <summary>True when a setting differs from the loaded value (existing) — only these are written back.</summary>
        public bool Changed { get; set; }

        public WorkflowParam Clone() => (WorkflowParam)MemberwiseClone();
    }

    public static class WorkflowParameterModel
    {
        public const int MaxTextChars = 500; // AppTransactionField.DisplayName / DefaultValue column limit

        /// <summary>The root unit of a Workflow (its fields are the Workflow's parameters); null when there is none.</summary>
        public static AppTransactionUnitExDto RootUnit(AppTransactionExDto dto) =>
            dto?.AppTransactionUnitList?.FirstOrDefault();

        public static List<WorkflowParam> From(AppTransactionExDto dto)
        {
            var fields = RootUnit(dto)?.AppTransactionFieldList;
            if (fields == null) return new List<WorkflowParam>();
            return fields.Where(f => f != null && f.Id != null).Select(f => new WorkflowParam
            {
                Id = Convert.ToInt32(f.Id),
                DisplayName = f.DisplayName,
                DataBaseFieldName = f.DataBaseFieldName,
                DefaultValue = f.DefaultValue,
                IsLogDescription = f.IsLogicalDisplay == true,
                IsTemp = f.IsTempVariable == true,
                IsPrimaryKey = f.IsPrimaryKey == true,
                IsRemovable = f.IsTempVariable == true || (f.DataBaseFieldName ?? "").StartsWith("UserDefined", StringComparison.Ordinal)
            }).ToList();
        }

        public static List<WorkflowParam> Clone(IEnumerable<WorkflowParam> model) =>
            (model ?? Enumerable.Empty<WorkflowParam>()).Select(p => p.Clone()).ToList();

        /// <summary>Copies the changed settings of EXISTING parameters onto the real field DTOs (the caller then saves the Workflow once).</summary>
        public static int WriteBack(AppTransactionExDto dto, IEnumerable<WorkflowParam> model)
        {
            var fields = RootUnit(dto)?.AppTransactionFieldList;
            if (fields == null) return 0;
            int written = 0;
            foreach (var p in model.Where(m => m.Changed && m.Id > 0))
            {
                var f = fields.FirstOrDefault(x => x?.Id != null && Convert.ToInt32(x.Id) == p.Id);
                if (f == null) continue;
                f.DisplayName = p.DisplayName;
                f.DefaultValue = string.IsNullOrEmpty(p.DefaultValue) ? null : p.DefaultValue;
                f.IsLogicalDisplay = p.IsLogDescription;
                f.IsModified = true;
                written++;
            }
            return written;
        }

        /// <summary>
        /// A new temp-variable parameter, shaped exactly like the editor's "Add Temp Field" (string / TextBox, no physical column).
        /// DataBaseFieldName stays empty: the platform field service assigns the unique name when the field is created.
        /// </summary>
        public static AppTransactionFieldExDto BuildNewField(int workflowTransactionId, AppTransactionUnitExDto unit, WorkflowParam p)
        {
            var max = (unit.AppTransactionFieldList?.Select(f => f.SortOrder ?? 0) ?? Enumerable.Empty<int>())
                .DefaultIfEmpty(0).Max();
            var field = App.BL.AppTransactionBL.CreateNewAppTransactionFieldExDto();
            field.TransactionId = workflowTransactionId;
            field.TransactionUnitId = Convert.ToInt32(unit.Id);
            field.DisplayName = p.DisplayName;
            field.DataBaseFieldName = "";
            field.DefaultValue = string.IsNullOrEmpty(p.DefaultValue) ? null : p.DefaultValue;
            field.ControlType = (int)EmAppControlType.TextBox;
            field.DataType = (int)EmAppDataType.String;
            field.DisplayWidth = "100";
            field.Nbdecimal = 0;
            field.IsVisible = true;
            field.IsReadonly = false;
            field.IsGroupBy = false;
            field.IsGridUseAvailableEntitySource = false;
            field.IsNeedLog = false;
            field.IsLogicalDisplay = p.IsLogDescription;
            field.IsChangeTrigerNotification = false;
            field.IsAllowEmpty = true;
            field.IsConvertToUpperCase = false;
            field.IsTempVariable = true;
            field.IsStoreToExtendTable = false;
            field.IsPrimaryKey = false;
            field.IsLinkToParentPrimaryKey = false;
            field.SortOrder = ((int)Math.Ceiling(max / 10.0) * 10) + 10;
            field.RowIdentityGuid = Guid.NewGuid();
            field.IsModified = true;
            return field;
        }
    }

    /// <summary>
    /// Finds where a parameter is used inside the Workflow's own commands, so remove_param can refuse (fail closed) instead of
    /// leaving dangling references: any "...Field.../...Filed..." property holding the field id, and any string (SQL, formula,
    /// message text) containing the field token [DbName] or the whole database field name.
    /// Other Workflows, Data Transfer / API mappings and Windows Scheduler settings are NOT scanned.
    /// </summary>
    public static class WorkflowParameterReferences
    {
        public static List<string> Find(IEnumerable<AppProjectWorkFlowActionExDto> commands, WorkflowParam p)
        {
            var found = new List<string>();
            if (p == null) return found;
            var db = (p.DataBaseFieldName ?? "").Trim();
            Regex word = db.Length >= 3 ? new Regex(@"(?<![A-Za-z0-9_])" + Regex.Escape(db) + @"(?![A-Za-z0-9_])", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant) : null;

            foreach (var c in commands ?? Enumerable.Empty<AppProjectWorkFlowActionExDto>())
            {
                if (c == null) continue;
                bool hit = false;
                if (Matches(c.NotificationMessage, db, word) || Matches(c.Description, db, word)) hit = true;
                if (!hit && c.ActionAttribute != null)
                {
                    try { hit = Walk(JToken.FromObject(c.ActionAttribute), p.Id, db, word); }
                    catch { hit = true; } // cannot inspect -> assume referenced (fail closed)
                }
                if (hit) found.Add($"command {Convert.ToInt32(c.Id)} '{c.Name}'");
            }
            return found;
        }

        private static bool Matches(string text, string db, Regex word)
        {
            if (string.IsNullOrEmpty(text) || string.IsNullOrEmpty(db)) return false;
            if (text.IndexOf("[" + db + "]", StringComparison.OrdinalIgnoreCase) >= 0) return true;
            return word != null && word.IsMatch(text);
        }

        private static bool Walk(JToken token, int fieldId, string db, Regex word)
        {
            switch (token)
            {
                case JObject o:
                    foreach (var prop in o.Properties())
                    {
                        if (fieldId > 0 && (prop.Name.IndexOf("Field", StringComparison.OrdinalIgnoreCase) >= 0 || prop.Name.IndexOf("Filed", StringComparison.OrdinalIgnoreCase) >= 0)
                            && ContainsId(prop.Value, fieldId)) return true;
                        if (Walk(prop.Value, fieldId, db, word)) return true;
                    }
                    return false;
                case JArray a:
                    return a.Any(x => Walk(x, fieldId, db, word));
                case JValue v when v.Type == JTokenType.String:
                    return Matches((string)v.Value, db, word);
                default:
                    return false;
            }
        }

        private static bool ContainsId(JToken t, int id)
        {
            if (t is JValue v) return (v.Type == JTokenType.Integer && Convert.ToInt64(v.Value) == id)
                                   || (v.Type == JTokenType.String && int.TryParse((string)v.Value, out var n) && n == id);
            if (t is JArray a) return a.Any(x => ContainsId(x, id));
            return false;
        }
    }
}