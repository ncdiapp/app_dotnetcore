namespace APP.Components.EntityDto;

/// <summary>Two explicit inputs and one current Level-1 output for deterministic SQL generation.</summary>
public sealed class CommandTableUpsertSqlSettingDto
{
    public CommandSqlInputBindingDto TableNameInput { get; set; }
    public CommandSqlInputBindingDto JsonArrayInput { get; set; }
    public int? ResultFieldId { get; set; }

    public string Validate()
    {
        var error = TableNameInput?.Validate() ?? (TableNameInput == null ? "Table name input is required." : null);
        if (error != null) return error;
        error = JsonArrayInput?.Validate() ?? (JsonArrayInput == null ? "JSON array input is required." : null);
        if (error != null) return error;
        if (ResultFieldId.GetValueOrDefault() <= 0) return "SQL output field is required.";
        if ((TableNameInput.Source == "field" && TableNameInput.FieldId == ResultFieldId)
            || (JsonArrayInput.Source == "field" && JsonArrayInput.FieldId == ResultFieldId))
            return "SQL output must differ from both input fields.";
        return null;
    }
}

public sealed class CommandSqlInputBindingDto
{
    public string Source { get; set; } = "field";
    public string Value { get; set; }
    public int? FieldId { get; set; }
    public string Validate() => Source switch
    {
        "constant" => string.IsNullOrWhiteSpace(Value) ? "A constant input value is required." : null,
        "field" => FieldId.GetValueOrDefault() <= 0 ? "An input field is required." : null,
        "iterationKey" => null,
        _ => "Input source must be constant, field or iterationKey."
    };
}
