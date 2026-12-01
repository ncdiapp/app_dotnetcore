using System;
using System.Collections.Generic;
using System.Linq;
using APP.Components.Dto;
using APP.Components.EntityDto;
using APP.Framework;
using APP.Framework.Collections;
using APP.Framework.Communication;
using APP.Framework.Validation;

namespace App.BL
{
    /// <summary>
    /// Shared construction of a NEW Workflow Automation definition (transaction + default parameter unit + root command).
    /// Extracted from <c>AppTransactionController.PrepareNewWorkflowAutomation</c> and the Workflow editor's first save so the
    /// editor and the App Workflow Agent create identical definitions through ONE implementation.
    /// </summary>
    public static class WorkflowDefinitionFactory
    {
        public const string RootUnitTableName = "AppWorkflowAutomation";
        public const string RootUnitSchemaOwner = "dbo";

        /// <summary>
        /// Unsaved Workflow transaction with the default parameter unit (table AppWorkflowAutomation) — what the editor
        /// receives for "New Workflow". Name defaults to "New Workflow"; no command yet.
        /// </summary>
        public static AppTransactionExDto PrepareNewWorkflowTransaction(int? dataSourceFrom = null)
        {
            var dto = new AppTransactionExDto
            {
                TransactionName = "New Workflow",
                AppTransactionUnitList = new ObservableSet<AppTransactionUnitExDto>(),
                TransactionOrganizedType = (int)EmTransactionOrganizedType.MasterDetail,
                IsEnableFolderSecurity = true,
                EmAppTransBusinessType = (int)EmAppTransBusinessType.FormData,
                BusinessScopeId = (int)EmAppTransactionScopeUsage.WorkflowAutomation
            };

            dto.DataSourceFrom = dataSourceFrom ?? ServerContext.Instance.CurrnetClientIdentity.DataSourceId;

            var rootUnit = BuildRootUnit(dto.DataSourceFrom);
            dto.AppTransactionUnitList.Add(rootUnit);
            return dto;
        }

        /// <summary>
        /// Puts the default parameter flags back on the existing Workflow.
        /// Temp and UserDefined fields are removed when no command text still names them.
        /// Does not create a second Workflow.
        /// </summary>
        public static OperationCallResult<AppTransactionExDto> ResetParameterUnit(int transactionId)
        {
            var result = new OperationCallResult<AppTransactionExDto>();
            result.ValidationResult = new ValidationResult();
            var current = AppTransactionBL.GetHierarchyTranscationFromDatabase(transactionId, null);
            if (current == null || current.BusinessScopeId != (int)EmAppTransactionScopeUsage.WorkflowAutomation)
            {
                result.ValidationResult.Items.Add(new ValidationItem(typeof(AppTransactionExDto), "ResetParameterUnit", ValidationItemType.Error, "Workflow was not found."));
                return result;
            }
            var unit = current.AppTransactionUnitList?.FirstOrDefault();
            if (unit?.AppTransactionFieldList == null)
            {
                result.ValidationResult.Items.Add(new ValidationItem(typeof(AppTransactionExDto), "ResetParameterUnit", ValidationItemType.Error, "This Workflow has no parameter unit."));
                return result;
            }

            var template = BuildRootUnit(current.DataSourceFrom);
            var templateByName = template.AppTransactionFieldList
                .Where(f => !string.IsNullOrWhiteSpace(f.DataBaseFieldName))
                .ToDictionary(f => f.DataBaseFieldName, f => f, StringComparer.OrdinalIgnoreCase);
            var commandText = string.Join("\n", (current.CommandActionList ?? new List<AppProjectWorkFlowActionExDto>())
                .Select(c => (c?.NotificationMessage ?? "") + " " + (c?.ActionAttribute?.ExecutionFormula ?? "")));

            var removed = new List<string>();
            var kept = new List<string>();
            foreach (var field in unit.AppTransactionFieldList.ToList())
            {
                var dbName = field?.DataBaseFieldName ?? "";
                bool removable = field.IsTempVariable == true || dbName.StartsWith("UserDefined", StringComparison.OrdinalIgnoreCase);
                if (!removable || field.Id == null) continue;
                if (commandText.IndexOf(dbName, StringComparison.OrdinalIgnoreCase) >= 0)
                {
                    kept.Add(dbName);
                    continue;
                }
                App.BL.AIAgent.GenericAgent.Plugins.FormConfigUnitFieldService.DeleteFieldAndRefs(Convert.ToInt32(field.Id));
                removed.Add(dbName);
            }

            current = AppTransactionBL.GetHierarchyTranscationFromDatabase(transactionId, null);
            unit = current?.AppTransactionUnitList?.FirstOrDefault();
            if (unit?.AppTransactionFieldList != null)
            {
                foreach (var field in unit.AppTransactionFieldList)
                {
                    if (field?.DataBaseFieldName == null) continue;
                    if (!templateByName.TryGetValue(field.DataBaseFieldName, out var src)) continue;
                    field.DisplayName = src.DisplayName;
                    field.IsReadonly = src.IsReadonly;
                    field.IsVisible = src.IsVisible;
                    field.IsLogicalDisplay = src.IsLogicalDisplay;
                    field.ControlType = src.ControlType;
                    field.MappingEmSystemTokenField = src.MappingEmSystemTokenField;
                    field.EntityId = src.EntityId;
                    field.IsModified = true;
                }
                var save = AppTransactionCommandBL.SaveOneWorkflowAutomation(current);
                if (save == null || save.ValidationResult.HasErrors)
                {
                    result.ValidationResult.Merge(save?.ValidationResult);
                    return result;
                }
                result.Object = save.Object;
            }
            if (kept.Count > 0)
            {
                result.ValidationResult.Items.Add(new ValidationItem(typeof(AppTransactionExDto), "ResetParameterUnit", ValidationItemType.Warning, "Left in place because a command still names them: " + string.Join(", ", kept)));
            }
            if (removed.Count > 0)
            {
                result.ValidationResult.Items.Add(new ValidationItem(typeof(AppTransactionExDto), "ResetParameterUnit", ValidationItemType.Message, "Removed parameters: " + string.Join(", ", removed)));
            }
            return result;
        }

        /// <summary>
        /// Creates and saves a new Workflow with the default parameters and a root Composition command, exactly like the
        /// editor's first save (single <see cref="AppTransactionCommandBL.SaveOneWorkflowAutomation"/> call).
        /// </summary>
        public static OperationCallResult<AppTransactionExDto> CreateWorkflow(string name, int? saasApplicationId, int? dataSourceFrom = null)
        {
            var dto = PrepareNewWorkflowTransaction(dataSourceFrom);
            dto.TransactionName = (name ?? "").Trim();
            dto.BusinessScopeId = (int)EmAppTransactionScopeUsage.WorkflowAutomation;
            dto.SaasApplicationId = saasApplicationId;
            dto.CommandActionList = new List<AppProjectWorkFlowActionExDto> { NewRootCommand(dto.TransactionName) };
            return AppTransactionCommandBL.SaveOneWorkflowAutomation(dto);
        }

        /// <summary>Root Composition command of a Workflow (Id null = insert), shown on the top menu like the editor's default root.</summary>
        public static AppProjectWorkFlowActionExDto NewRootCommand(string workflowName)
        {
            return new AppProjectWorkFlowActionExDto
            {
                Name = string.IsNullOrWhiteSpace(workflowName) ? "RootCommand" : workflowName.Trim(),
                ActionFlowOrder = 1,
                ActionType = (int)EmAppTransactionCommandType.CompositionCommand,
                ActionGuid = Guid.NewGuid(),
                ActionAttribute = new AppActionAttributeDto
                {
                    LinkToUI = true,
                    IsShowOnTopMenu = true,
                    IsWorkflowRootCommand = true,
                    ChildActionList = new List<ChildTransactionCommandDto>()
                }
            };
        }

        private static AppTransactionUnitExDto BuildRootUnit(int? dataSourceFrom)
        {
            var dbTable = AppMetaDataBL.GetOneDatabaseTableSchema(RootUnitTableName, dataSourceFrom, RootUnitSchemaOwner);
            if (dbTable == null)
                throw new InvalidOperationException($"Table {RootUnitSchemaOwner}.{RootUnitTableName} was not found in the data source; cannot create a Workflow.");

            var rootUnit = AppTransactionBL.CreateTransactionUnitFromDatabaseTable(dbTable);
            rootUnit.IsSynchToDatabaseTable = false;
            rootUnit.IsReadOnly = false;
            rootUnit.AppTransactionFieldList = new ObservableSet<AppTransactionFieldExDto>();
            rootUnit.Children = new List<AppTransactionUnitExDto>();

            int fieldSort = 0;
            foreach (var column in dbTable.Columns)
            {
                if (AppTransactionBL.ShouldExcludeDatabaseColumnFromTransactionField(column)) continue;
                fieldSort += 10;
                var field = ConvertColumnToField(column);
                field.SortOrder = fieldSort;
                rootUnit.AppTransactionFieldList.Add(field);
            }

            rootUnit.IsReadOnly = false;
            rootUnit.IsMasterSiblingUnit = false;
            rootUnit.IsMatrixUnit = false;
            rootUnit.IsMatrixPivotUnit = false;
            rootUnit.IsSynchToDatabaseTable = false;
            rootUnit.IsPrimaryKeyIdentityInsert = true;
            rootUnit.IsExclusiveForOwner = false;
            rootUnit.IsDisableAddButton = false;
            rootUnit.IsDisableDeleteButton = false;

            foreach (var fieldDto in rootUnit.AppTransactionFieldList)
            {
                fieldDto.IsLogicalDisplay = false;
                fieldDto.IsTempVariable = false;

                switch (fieldDto.DataBaseFieldName)
                {
                    case "WorkflowTransactionId":
                        fieldDto.IsReadonly = true;
                        fieldDto.MappingEmSystemTokenField = (int)EmBLFiledMappingSystemTokenField.TransactionID;
                        fieldDto.ControlType = (int)EmAppControlType.DDL;
                        fieldDto.EntityId = AppEntityInfoBL.RetrieveOneAppEntityInfoEntityWithCode("AppTransaction").EntityInfoId;
                        fieldDto.DisplayName = "Workflow Setting Name";
                        break;
                    case "WorkflowAutomationId": fieldDto.IsReadonly = true; break;
                    case "Name": fieldDto.IsLogicalDisplay = true; break;
                    case "Notes": fieldDto.IsReadonly = true; break;
                    case "WorkflowProgressStatus": fieldDto.DisplayName = "Progress Status"; fieldDto.IsReadonly = true; break;
                    case "OtherSetting": fieldDto.IsVisible = false; fieldDto.IsReadonly = true; break;
                    case "StartTime":
                    case "EndTime":
                        fieldDto.ControlType = (int)EmAppControlType.DateTimeDetail;
                        fieldDto.IsReadonly = true;
                        break;
                }
            }
            return rootUnit;
        }

        /// <summary>Same column → field mapping the editor's table importer uses (no parent unit / foreign key handling needed for the root unit).</summary>
        private static AppTransactionFieldExDto ConvertColumnToField(DatabaseSchemaMrg.DataSchema.DatabaseColumn column)
        {
            var field = new AppTransactionFieldExDto
            {
                DataBaseFieldName = column.Name,
                DisplayName = AppTransactionBL.ConvertDbNameToDisplayName(column.Name),
                DataRetrieveType = (int)EmAppCascadingSourceType.RelationalTable,
                DisplayWidth = "100",
                Nbdecimal = 0,
                IsPrimaryKey = column.IsPrimaryKey,
                IsVisible = true,
                IsReadonly = false,
                IsGroupBy = false,
                IsGridUseAvailableEntitySource = false,
                IsNeedLog = false,
                IsAllowEmpty = true,
                IsConvertToUpperCase = false,
                IsLinkToParentPrimaryKey = false,
                RowIdentityGuid = Guid.NewGuid()
            };

            if (column.Tag != null)
            {
                try { field.DataType = (int)Enum.Parse(typeof(EmAppDataType), column.Tag.ToString()); }
                catch { /* unknown tag keeps the default data type, same as the editor */ }
            }

            field.ControlType = (int)ControlTypeValueConverter.ConvertDataTypeToDefaultControlType(field.DataType);

            if (column.Length.HasValue && column.Length.Value > 0)
            {
                field.MaxCharLegnth = column.Length;
                field.NeedValidator = true;
            }
            if ((column.IsPrimaryKey || !column.Nullable) && !column.IsAutoNumber)
            {
                field.IsAllowEmpty = false;
                field.NeedValidator = true;
            }
            if (column.IsUniqueKey && !column.IsAutoNumber)
            {
                field.IsUnique = true;
                field.NeedValidator = true;
            }
            if (column.Scale.HasValue) field.Nbdecimal = column.Scale.Value;
            return field;
        }
    }
}
