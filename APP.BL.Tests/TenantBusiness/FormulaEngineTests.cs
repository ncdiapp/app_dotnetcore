using APP.Components.Dto;
using APP.Components.EntityDto;
using App.BL;

namespace APP.BL.Tests.TenantBusiness;

public class FormulaEngineTests
{
    private static Dictionary<int, AppTransactionFieldExDto> Fields(params (int id, EmAppControlType type)[] fields) =>
        fields.ToDictionary(f => f.id, f => new AppTransactionFieldExDto { Id = f.id, ControlType = (int)f.type });

    // ---- conditional assignment ----

    [Theory]
    [InlineData(true, true, true)]
    [InlineData(true, false, false)]
    [InlineData(false, false, true)]
    [InlineData(false, true, false)]
    public void Condition_toggle_matches_the_checkbox(bool toggle, bool checkbox, bool expected)
    {
        var formula = new AppTransactionUnitFormulaExDto { ConditionFieldId = 9, SwitchTrueFalseType = toggle };
        var row = new Dictionary<int, object> { [9] = checkbox };

        Assert.Equal(expected, AppTransactionFormulaBL.IsConditionalAssignmentSatisfied(formula, row));
    }

    [Fact]
    public void Blank_checkbox_counts_as_unchecked_and_missing_toggle_never_runs()
    {
        var blank = new Dictionary<int, object> { [9] = "" };

        var whenUnchecked = new AppTransactionUnitFormulaExDto { ConditionFieldId = 9, SwitchTrueFalseType = false };
        var noToggle = new AppTransactionUnitFormulaExDto { ConditionFieldId = 9 };

        Assert.True(AppTransactionFormulaBL.IsConditionalAssignmentSatisfied(whenUnchecked, blank));
        Assert.False(AppTransactionFormulaBL.IsConditionalAssignmentSatisfied(noToggle, blank));
    }

    // ---- save-time check ----

    private static readonly Dictionary<int, AppTransactionFieldExDto> LeaveFields =
        Fields((1, EmAppControlType.Date), (2, EmAppControlType.Date), (3, EmAppControlType.Numeric));

    [Fact]
    public void Save_check_flags_date_minus_date_assigned_to_a_number()
    {
        string error = AppTransactionFormulaBL.CheckFormulaCanEvaluate(LeaveFields, (int)EmAppFormularType.Assignment, null,
            "transactionfieldid_3 = transactionfieldid_2 - transactionfieldid_1 + 1");

        Assert.NotNull(error);
    }

    [Fact]
    public void Save_check_accepts_DaysBetween()
    {
        string error = AppTransactionFormulaBL.CheckFormulaCanEvaluate(LeaveFields, (int)EmAppFormularType.Assignment, null,
            "transactionfieldid_3 = DaysBetween(transactionfieldid_2, transactionfieldid_1) + 1");

        Assert.Null(error);
    }

    [Fact]
    public void Save_check_accepts_the_DaysBetween_rule()
    {
        Assert.Null(AppTransactionFormulaBL.CheckFormulaCanEvaluate(LeaveFields, (int)EmAppFormularType.BooleanExpressionError, null,
            "DaysBetween(transactionfieldid_2, transactionfieldid_1) >= 0"));
    }

    [Fact]
    public void Save_check_accepts_valid_date_math_and_flags_a_field_that_does_not_exist()
    {
        Assert.Null(AppTransactionFormulaBL.CheckFormulaCanEvaluate(LeaveFields, (int)EmAppFormularType.Assignment, null,
            "transactionfieldid_3 = (transactionfieldid_2 - transactionfieldid_1).Days + 1"));
        Assert.NotNull(AppTransactionFormulaBL.CheckFormulaCanEvaluate(LeaveFields, (int)EmAppFormularType.Assignment, null,
            "transactionfieldid_3 = transactionfieldid_99 + 1"));
    }

    [Fact]
    public void Save_check_leaves_unrelated_formulas_alone()
    {
        var fields = Fields((1, EmAppControlType.Numeric), (2, EmAppControlType.Numeric), (3, EmAppControlType.Numeric));

        Assert.Null(AppTransactionFormulaBL.CheckFormulaCanEvaluate(fields, (int)EmAppFormularType.Assignment, null,
            "transactionfieldid_3 = transactionfieldid_1 * transactionfieldid_2"));
        Assert.Null(AppTransactionFormulaBL.CheckFormulaCanEvaluate(fields, (int)EmAppFormularType.Assignment, (int)EmAppFormularFunctionType.DateDiff,
            "transactionfieldid_3 = transactionfieldid_1 - transactionfieldid_2"));
        Assert.Null(AppTransactionFormulaBL.CheckFormulaCanEvaluate(fields, (int)EmAppFormularType.SqlScarlarAssignment, null,
            "anything at all"));
    }
}
