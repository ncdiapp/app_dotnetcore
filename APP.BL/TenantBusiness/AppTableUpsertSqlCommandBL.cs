using System;
using System.Collections.Generic;
using APP.Components.EntityDto;
using APP.Components.Dto;

namespace App.BL.TenantBusiness;

internal static class AppTableUpsertSqlCommandBL
{
    internal static TableUpsertSqlResult Execute(AppMasterDetailDto form, AppTransactionExDto transaction,
        CommandTableUpsertSqlSettingDto settings,
        Func<string, string, int?, TableUpsertSqlResult>? generate = null)
    {
        string error = settings?.Validate() ?? (settings == null ? "Table Upsert SQL settings are required." : null);
        if (error != null) throw new ArgumentException(error);
        if (form == null || transaction == null) throw new ArgumentException("A current master/sibling form is required.");
        AppTransactionFieldExDto Field(int id)
        {
            if (transaction.DictAllTransactionField == null || !transaction.DictAllTransactionField.TryGetValue(id, out var field))
                throw new ArgumentException($"Field {id} does not belong to this Transaction.");
            return field;
        }
        Dictionary<string, object> Values(AppTransactionFieldExDto field)
        {
            if (field.TransactionUnitId.ToString() == form.RootUnitId?.ToString() && form.DictOneToOneFields != null)
                return form.DictOneToOneFields;
            if (form.DictSiblingOneToOneFields != null && form.DictSiblingOneToOneFields.TryGetValue(field.TransactionUnitId.ToString(), out var sibling))
                return sibling;
            throw new ArgumentException("Input/output must belong to the current master or a sibling unit; detail grids require an explicit row context.");
        }
        string Input(CommandSqlInputBindingDto binding) => binding.Source switch
        {
            "constant" => binding.Value,
            "iterationKey" => !string.IsNullOrWhiteSpace(form.BatchCommandIterationRecordKey) ? form.BatchCommandIterationRecordKey
                : throw new ArgumentException("Iteration KEY is unavailable outside a running iteration."),
            "field" => ReadField(binding.FieldId!.Value),
            _ => throw new ArgumentException("Unknown input binding source.")
        };
        string ReadField(int id)
        {
            var field = Field(id);
            var values = Values(field);
            if (!values.TryGetValue(field.DataBaseFieldName, out var value) || value == null || value is DBNull)
                throw new ArgumentException($"Input field {id} ({field.DataBaseFieldName}) is null or unavailable.");
            return value.ToString()!;
        }
        var output = Field(settings.ResultFieldId!.Value);
        var invalidOutput = new List<string>();
        if (output.IsPrimaryKey || output.IsLinkToParentPrimaryKey) invalidOutput.Add("the field is a key");
        if (output.IsReadonly == true) invalidOutput.Add("IsReadonly=true");
        if (output.ControlType != (int)EmAppControlType.Memo && output.ControlType != (int)EmAppControlType.TextBox)
            invalidOutput.Add($"ControlType={output.ControlType} is not TextBox/Memo");
        if (output.DataType.HasValue && output.DataType != (int)EmAppDataType.String && output.DataType != (int)EmAppDataType.LongString)
            invalidOutput.Add($"DataType={output.DataType} is not String/LongString");
        // RelationalTable (1) is the normal default for editable local table fields.
        if (output.DataRetrieveType.GetValueOrDefault() != 0
            && output.DataRetrieveType != (int)EmAppCascadingSourceType.RelationalTable)
            invalidOutput.Add($"DataRetrieveType={output.DataRetrieveType} is an external/query source");
        if (invalidOutput.Count > 0)
            throw new ArgumentException($"SQL output field {output.Id} ({output.DataBaseFieldName}) must be an editable local text field: "
                + string.Join("; ", invalidOutput) + ".");
        var outputValues = Values(output);
        var generated = (generate ?? AppTableDataSqlBL.GenerateDetailed)(Input(settings.TableNameInput), Input(settings.JsonArrayInput), transaction.DataSourceFrom);
        if (output.MaxCharLegnth > 0 && generated.Sql.Length > output.MaxCharLegnth)
            throw new ArgumentException("SQL exceeds the output field length; the previous value was preserved. Use a long text field.");
        outputValues[output.DataBaseFieldName] = generated.Sql;
        form.IsDirty = true;
        // The command dispatcher refreshes the merged field dictionary with its full Transaction model.
        return generated;
    }
}
