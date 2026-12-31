using System;
using System.Collections.Generic;
using System.Linq;
using APP.Components.Dto;
using APP.Components.EntityDto;
using APP.LBL.DatabaseSpecific;
using APP.LBL.EntityClasses;
using APP.LBL.HelperClasses;
using SD.LLBLGen.Pro.ORMSupportClasses;

namespace App.BL
{
    /// <summary>Checks the platform-owned runtime Search independently of the Workflow's business iteration query.</summary>
    internal static class WorkflowMenuConfigurationBL
    {
        internal static int? FindRuntimeDataSetOwner(int dataSetId)
        {
            using (DataAccessAdapter adapter = AppTenantAdapterBL.GetTenantAdapter())
            {
                var filter = new RelationPredicateBucket(AppSearchFields.DataSetId == dataSetId);
                filter.Relations.Add(AppTransactionNavigationEntity.Relations.AppSearchEntityUsingQuickSearchId);
                filter.Relations.Add(AppTransactionNavigationEntity.Relations.AppTransactionEntityUsingTransactionId);
                filter.PredicateExpression.AddWithAnd(AppTransactionFields.BusinessScopeId == (int)EmAppTransactionScopeUsage.WorkflowAutomation);
                var navigation = new EntityCollection<AppTransactionNavigationEntity>();
                adapter.FetchEntityCollection(navigation, filter, 1);
                return navigation.FirstOrDefault()?.TransactionId;
            }
        }

        internal static string ValidateDataSetUpdate(AppDataSetExDto original, AppDataSetExDto proposed,
            Func<int, int?> findOwner)
        {
            if (original?.Id == null || proposed == null) return null;
            var sourceChanged = original.QueryText != proposed.QueryText || original.QueryType != proposed.QueryType
                || original.DataSourceFrom != proposed.DataSourceFrom || original.BaseDataSetId != proposed.BaseDataSetId
                || original.BaseTableName != proposed.BaseTableName || original.WebApiConfigId != proposed.WebApiConfigId;
            if (!sourceChanged) return null;
            var owner = findOwner(Convert.ToInt32(original.Id));
            return owner.HasValue
                ? $"DataSet {original.Id} is the platform-managed runtime Search DataSet for Workflow {owner}. "
                    + "Its data source/query cannot be replaced. For Iteration, CREATE a separate DataSet by omitting dataSetId; "
                    + "use a distinct name such as '<Workflow name> - Iteration'. Publish the menu through Add To Main Menu."
                : null;
        }

        internal static string ValidateSavedSearch(int workflowTransactionId, int searchId)
        {
            try
            {
                var workflow = AppTransactionBL.RetrieveOneAppTransactionEntity(workflowTransactionId);
                var searchEntity = AppSearchConfigBL.RetrieveOneAppSearchEntity(searchId);
                if (searchEntity == null) return $"Workflow runtime Search {searchId} was not found.";
                var search = APP.Components.EntityConverter.AppSearchConverter.ConvertEntityToDto(searchEntity);
                var view = search.SearchViewId > 0
                    ? AppSearchViewConfigBL.RetrieveOneAppSearchViewExDto(search.SearchViewId.Value) : null;
                var dataSet = search.DataSetId > 0 ? AppDataSetBL.RetrieveOneAppDataSetExDto(search.DataSetId.Value) : null;
                // Runtime scaffolding is always a SELECT query. Never execute a stored procedure/API
                // merely to inspect a broken menu configuration.
                if (dataSet?.QueryType != (int)EmAppDataServiceType.QueryText || string.IsNullOrWhiteSpace(dataSet.QueryText))
                    return "Workflow runtime Search requires a SQL QueryText DataSet.";
                var columns = dataSet?.Id == null ? null : AppDataSetBL.RetrieveQueryColumnList(Convert.ToInt32(dataSet.Id))
                    ?.Select(c => Convert.ToString(c.Id));
                return ValidateSearch(workflow?.DataSourceFrom, search, view, dataSet, columns);
            }
            catch (Exception ex) { return "Workflow runtime Search validation failed: " + ex.Message; }
        }

        internal static string ValidateSearch(int? expectedDataSource, AppSearchDto search, AppSearchViewExDto view,
            AppDataSetExDto dataSet, IEnumerable<string> columns)
        {
            if (search?.DataSetId == null || search.DataSetId <= 0 || view == null || dataSet?.Id == null)
                return "Workflow runtime Search requires an existing Search View and DataSet.";
            if (search.DataSetId != Convert.ToInt32(dataSet.Id) || view.DataSetId != search.DataSetId)
                return "Workflow runtime Search and Search View must reference the same runtime DataSet.";
            if (dataSet.DataSourceFrom != expectedDataSource)
                return "Workflow runtime Search must use the Workflow's data source.";
            var names = new HashSet<string>(columns ?? Enumerable.Empty<string>(), StringComparer.OrdinalIgnoreCase);
            if (!names.Contains("WorkflowAutomationId") || !names.Contains("WorkflowTransactionId"))
                return "Workflow runtime Search DataSet must return AppWorkflowAutomation records, not business Iteration rows.";
            var missing = (view.AppSearchViewFieldList ?? Enumerable.Empty<AppSearchViewFieldExDto>())
                .Where(f => f.IsCalulationField != true && !string.IsNullOrWhiteSpace(f.SysTableFiledPath))
                .Select(f => f.SysTableFiledPath).Where(name => !names.Contains(name)).Distinct().ToList();
            return missing.Count == 0 ? null : "Workflow runtime Search View fields missing from its DataSet: " + string.Join(", ", missing);
        }
    }
}
