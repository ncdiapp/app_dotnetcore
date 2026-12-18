using System;
using System.Collections.Generic;
using APP.Components.EntityDto;
using APP.Framework.Communication;
using APP.Framework.Plugin;
using APP.TechPack.Services;

namespace APP.TechPack;

/// <summary>
/// Platform entry point for all APP.TechPack operations.
///
/// Registered in AppExternalMethodRegister with TypeName = "APP.TechPack.PluginEntry".
/// Each DB row carries a different MethodName; the platform passes it via PluginContext
/// and Execute dispatches accordingly. No static methods, no ServerContext coupling.
///
/// DB registration:
///   AssemblyName = APP.TechPack
///   TypeName     = APP.TechPack.PluginEntry
///   MethodName   = ApplyGradeRuleSet | GetGradeRuleCoverage
///                  | ConvertGradingSizeDeltaToSizeValues | ConvertGradingSizeValuesToSizeDelta
///                  | GenerateOnePlmEntityCreateTableQuery | GenerateOnePlmEntityInsertDataQuery
///                  | GenerateAllPlmEntityCreateTableQuery | GenerateAllPlmEntityInsertDataQuery
/// </summary>
public sealed class PluginEntry : IAppPlugin
{
    public object? Execute(object? input, PluginContext context)
    {
        var formData = input as AppMasterDetailDto
            ?? throw new ArgumentException(
                $"APP.TechPack.PluginEntry expects AppMasterDetailDto input, got '{input?.GetType().Name ?? "null"}'.");

        return context.MethodName switch
        {
            nameof(ApplyGradeRuleSet) => ApplyGradeRuleSet(formData, context.ConnectionString),
            nameof(GetGradeRuleCoverage) => GetGradeRuleCoverage(formData, context.ConnectionString),
            nameof(ConvertGradingSizeDeltaToSizeValues) => ConvertGradingSizeDeltaToSizeValues(formData),
            nameof(ConvertGradingSizeValuesToSizeDelta) => ConvertGradingSizeValuesToSizeDelta(formData),
            nameof(GenerateOnePlmEntityCreateTableQuery) => GenerateOnePlmEntityCreateTableQuery(formData, context.ConnectionString),
            nameof(GenerateOnePlmEntityInsertDataQuery) => GenerateOnePlmEntityInsertDataQuery(formData, context.ConnectionString),
            nameof(GenerateAllPlmEntityCreateTableQuery) => GenerateAllPlmEntityCreateTableQuery(formData, context.ConnectionString),
            nameof(GenerateAllPlmEntityInsertDataQuery) => GenerateAllPlmEntityInsertDataQuery(formData, context.ConnectionString),
            _ => throw new InvalidOperationException(
                $"APP.TechPack.PluginEntry: unknown method '{context.MethodName}'. " +
                $"Valid values: {nameof(ApplyGradeRuleSet)}, {nameof(GetGradeRuleCoverage)}, " +
                $"{nameof(ConvertGradingSizeDeltaToSizeValues)}, {nameof(ConvertGradingSizeValuesToSizeDelta)}, " +
                $"{nameof(GenerateOnePlmEntityCreateTableQuery)}, {nameof(GenerateOnePlmEntityInsertDataQuery)}, " +
                $"{nameof(GenerateAllPlmEntityCreateTableQuery)}, {nameof(GenerateAllPlmEntityInsertDataQuery)}.")
        };
    }

    private static OperationCallResult<AppMasterDetailDto> GenerateOnePlmEntityCreateTableQuery(AppMasterDetailDto formData, string connectionString)
        => PlmEntitySqlCommandService.Generate(formData, createTable: true, connectionString);

    private static OperationCallResult<AppMasterDetailDto> GenerateOnePlmEntityInsertDataQuery(AppMasterDetailDto formData, string connectionString)
        => PlmEntitySqlCommandService.Generate(formData, createTable: false, connectionString);

    private static OperationCallResult<AppMasterDetailDto> GenerateAllPlmEntityCreateTableQuery(AppMasterDetailDto formData, string connectionString)
        => PlmEntitySqlCommandService.GenerateAll(formData, createTable: true, connectionString);

    private static OperationCallResult<AppMasterDetailDto> GenerateAllPlmEntityInsertDataQuery(AppMasterDetailDto formData, string connectionString)
        => PlmEntitySqlCommandService.GenerateAll(formData, createTable: false, connectionString);

    private static OperationCallResult<AppMasterDetailDto> ApplyGradeRuleSet(
        AppMasterDetailDto formData, string connectionString)
    {
        int ruleSetId = Convert.ToInt32(GetRootLevelFieldValueByName(formData, "RuleSetId"));
        int styleSpecId = Convert.ToInt32(GetRootLevelFieldValueByName(formData, "StyleSpecId"));

        GradeRuleService.ApplyRuleSetToSpec(connectionString, ruleSetId, styleSpecId);

        return new OperationCallResult<AppMasterDetailDto> { Object = formData };
    }

    private static OperationCallResult<AppMasterDetailDto> GetGradeRuleCoverage(
        AppMasterDetailDto formData, string connectionString)
    {
        int ruleSetId = Convert.ToInt32(GetRootLevelFieldValueByName(formData, "RuleSetId"));
        int styleSpecId = Convert.ToInt32(GetRootLevelFieldValueByName(formData, "StyleSpecId"));

        var coverage = GradeRuleService.GetCoverage(connectionString, ruleSetId, styleSpecId);

        formData.DictOneToOneFields ??= new Dictionary<string, object>();
        formData.DictOneToOneFields["MatchedCount"] = coverage.MatchedSpecLines;
        formData.DictOneToOneFields["TotalCount"] = coverage.TotalSpecLines;
        formData.DictOneToOneFields["UnmatchedCodes"] = string.Join(", ", coverage.UnmatchedBodyPartCodes);

        return new OperationCallResult<AppMasterDetailDto> { Object = formData };
    }

    /// <summary>
    /// Display mode: DELTA → SIZEVALUE.
    /// Mutates formData GradingDelta cells to absolute size values (does not write absolutes to DB).
    /// Sets DiffDisplayMode = SIZEVALUE.
    /// </summary>
    private static OperationCallResult<AppMasterDetailDto> ConvertGradingSizeDeltaToSizeValues(
        AppMasterDetailDto formData)
    {
        GradingDisplayConvertService.ConvertDeltasToSizeValues(formData);
        return new OperationCallResult<AppMasterDetailDto> { Object = formData };
    }

    /// <summary>
    /// Display mode: SIZEVALUE → DELTA.
    /// Mutates formData GradingDelta cells back to adjacent-step deltas (DB-ready).
    /// Sets DiffDisplayMode = DELTA.
    /// </summary>
    private static OperationCallResult<AppMasterDetailDto> ConvertGradingSizeValuesToSizeDelta(
        AppMasterDetailDto formData)
    {
        GradingDisplayConvertService.ConvertSizeValuesToDeltas(formData);
        return new OperationCallResult<AppMasterDetailDto> { Object = formData };
    }

    /// <summary>
    /// Looks up a root-level field by DB field name:
    /// 1) RootMasterUnit — DictOneToOneFields
    /// 2) Each sibling unit — DictSiblingOneToOneFields[siblingUnitId]
    /// Returns the first match found, or null.
    /// </summary>
    private static object? GetRootLevelFieldValueByName(AppMasterDetailDto formData, string fieldName)
    {
        if (formData.DictOneToOneFields != null
            && formData.DictOneToOneFields.TryGetValue(fieldName, out var rootValue)
            && rootValue != null)
        {
            return rootValue;
        }

        if (formData.DictSiblingOneToOneFields != null)
        {
            foreach (var siblingFields in formData.DictSiblingOneToOneFields.Values)
            {
                if (siblingFields != null
                    && siblingFields.TryGetValue(fieldName, out var siblingValue)
                    && siblingValue != null)
                {
                    return siblingValue;
                }
            }
        }

        return null;
    }
}
