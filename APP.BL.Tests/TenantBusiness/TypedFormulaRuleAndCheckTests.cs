using APP.Components.Dto;
using APP.Components.EntityDto;
using App.BL;

namespace APP.BL.Tests.TenantBusiness;

// Decision 3: a Boolean Error rule that cannot be evaluated blocks the save. Warning rules never do.
[Collection("FormulaEngine")]
public class TypedFormulaRuleAndCheckTests
{
    private static Dictionary<int, AppTransactionFieldExDto> Fields(params (int id, EmAppControlType type)[] fields) =>
        fields.ToDictionary(f => f.id, f => new AppTransactionFieldExDto { Id = f.id, ControlType = (int)f.type });

    private static AppTransactionUnitFormulaExDto Rule(string expression) => new()
    {
        OperationType = (int)EmAppFormularType.BooleanExpressionError,
        FormulaExpression = expression,
        WarningMessage = "End date must not be before start date",
        FormulaName = "End after start"
    };

    private static string Evaluate(string expression, bool isErrorRule, Dictionary<int, object> values) =>
        AppTransactionFormulaBL.DoOneFormulaCalculation_ProcessBooleanExpressionMessage(
            Fields((1, EmAppControlType.Numeric)), Rule(expression), values, isErrorRule);

    private static readonly Dictionary<int, object> One = new() { [1] = 1 };

    [Fact]
    public void Error_rule_nobody_can_evaluate_blocks_the_save()
    {
        string message = Evaluate("transactionfieldid_1 >>> (", true, One);

        Assert.Contains("could not be evaluated", message);
        Assert.Contains("End after start", message);
    }

    [Fact]
    public void Warning_rule_nobody_can_evaluate_never_blocks()
    {
        Assert.Equal(string.Empty, Evaluate("transactionfieldid_1 >>> (", false, One));
    }

    [Fact]
    public void A_rule_that_evaluates_to_false_gives_its_own_message_and_a_true_rule_gives_none()
    {
        Assert.Equal("End date must not be before start date", Evaluate("transactionfieldid_1 > 5", true, One));
        Assert.Equal(string.Empty, Evaluate("transactionfieldid_1 > 0", true, One));
    }

    [Fact]
    public void An_end_date_rule_does_not_fire_on_blank_dates_but_does_on_a_real_violation()
    {
        var fields = Fields((1, EmAppControlType.Date), (2, EmAppControlType.Date));
        string Run(string end, string start) => AppTransactionFormulaBL.DoOneFormulaCalculation_ProcessBooleanExpressionMessage(
            fields, Rule("transactionfieldid_2 >= transactionfieldid_1"), new Dictionary<int, object> { [1] = start, [2] = end }, true);

        Assert.Equal(string.Empty, Run("", ""));
        Assert.Equal(string.Empty, Run("2026-12-05", ""));
        Assert.Equal(string.Empty, Run("2026-12-05", "2026-12-01"));
        Assert.NotEqual(string.Empty, Run("2026-11-30", "2026-12-01"));
    }

    // ---- save-time check ----

    private static readonly Dictionary<int, AppTransactionFieldExDto> LeaveFields =
        Fields((1, EmAppControlType.Date), (2, EmAppControlType.Date), (3, EmAppControlType.Numeric));

    private static string Check(EmAppFormularType type, string expression) =>
        AppTransactionFormulaBL.CheckFormulaCanEvaluate(LeaveFields, (int)type, null, expression);

    [Fact]
    public void Check_accepts_typed_date_math_and_still_flags_date_minus_date_into_a_number()
    {
        Assert.Null(Check(EmAppFormularType.Assignment, "transactionfieldid_3 = (transactionfieldid_2 - transactionfieldid_1).Days + 1"));
        Assert.NotNull(Check(EmAppFormularType.Assignment, "transactionfieldid_3 = transactionfieldid_2 - transactionfieldid_1 + 1"));
    }

    [Fact]
    public void Check_accepts_a_date_rule_and_system_tokens()
    {
        Assert.Null(Check(EmAppFormularType.BooleanExpressionError, "transactionfieldid_2 >= transactionfieldid_1"));
        Assert.Null(Check(EmAppFormularType.BooleanExpressionError, "transactionfieldid_2 >= [Today]"));
        Assert.Null(Check(EmAppFormularType.BooleanExpressionError, "transactionfieldid_3 != [CurrentUserID]"));
    }

    [Fact]
    public void Check_flags_a_rule_that_cannot_be_parsed()
    {
        Assert.NotNull(Check(EmAppFormularType.BooleanExpressionError, "transactionfieldid_3 >>> ("));
    }

    [Fact]
    public void Check_accepts_json_helpers()
    {
        var fields = Fields((1, EmAppControlType.JsonObject), (2, EmAppControlType.TextBox));

        Assert.Null(AppTransactionFormulaBL.CheckFormulaCanEvaluate(fields, (int)EmAppFormularType.Assignment, null,
            "transactionfieldid_2 = GetJsonNodeValueByPath(transactionfieldid_1, \"a.b\")"));
    }
}
