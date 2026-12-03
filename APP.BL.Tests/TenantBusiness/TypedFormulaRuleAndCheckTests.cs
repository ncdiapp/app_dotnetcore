using APP.Components.Dto;
using APP.Components.EntityDto;
using App.BL;

namespace APP.BL.Tests.TenantBusiness;

// Decision 3 (a Boolean Error rule nobody can evaluate blocks the save, Typed mode only) and the typed save-time check.
[Collection("FormulaEngineMode")]
public class TypedFormulaRuleAndCheckTests : IDisposable
{
    private readonly FormulaEngineModeKind _saved = FormulaEngineMode.Current;
    public void Dispose() => FormulaEngineMode.Current = _saved;

    private static Dictionary<int, AppTransactionFieldExDto> Fields(params (int id, EmAppControlType type)[] fields) =>
        fields.ToDictionary(f => f.id, f => new AppTransactionFieldExDto { Id = f.id, ControlType = (int)f.type });

    private static AppTransactionUnitFormulaExDto Rule(string expression) => new()
    {
        OperationType = (int)EmAppFormularType.BooleanExpressionError,
        FormulaExpression = expression,
        WarningMessage = "End date must not be before start date",
        FormulaName = "End after start"
    };

    private static string Evaluate(FormulaEngineModeKind mode, string expression, bool isErrorRule, Dictionary<int, object> values)
    {
        FormulaEngineMode.Current = mode;
        var fields = Fields((1, EmAppControlType.Numeric));
        return AppTransactionFormulaBL.DoOneFormulaCalculation_ProcessBooleanExpressionMessage(fields, Rule(expression), values, isErrorRule);
    }

    private static readonly Dictionary<int, object> One = new() { [1] = 1 };

    // ---- decision 3 ----

    [Fact]
    public void Error_rule_nobody_can_evaluate_blocks_the_save_in_typed_mode()
    {
        string message = Evaluate(FormulaEngineModeKind.Typed, "transactionfieldid_1 >>> (", true, One);

        Assert.Contains("could not be evaluated", message);
        Assert.Contains("End after start", message);
    }

    [Theory]
    [InlineData(FormulaEngineModeKind.Legacy)]
    [InlineData(FormulaEngineModeKind.Shadow)]
    public void Error_rule_nobody_can_evaluate_still_passes_in_legacy_and_shadow(FormulaEngineModeKind mode)
    {
        Assert.Equal(string.Empty, Evaluate(mode, "transactionfieldid_1 >>> (", true, One));
    }

    [Fact]
    public void Warning_rule_nobody_can_evaluate_never_blocks()
    {
        Assert.Equal(string.Empty, Evaluate(FormulaEngineModeKind.Typed, "transactionfieldid_1 >>> (", false, One));
    }

    [Fact]
    public void A_rule_that_evaluates_to_false_still_gives_its_own_message_and_a_true_rule_gives_none()
    {
        Assert.Equal("End date must not be before start date", Evaluate(FormulaEngineModeKind.Typed, "transactionfieldid_1 > 5", true, One));
        Assert.Equal(string.Empty, Evaluate(FormulaEngineModeKind.Typed, "transactionfieldid_1 > 0", true, One));
    }

    // ---- typed save-time check ----

    private static readonly Dictionary<int, AppTransactionFieldExDto> LeaveFields =
        Fields((1, EmAppControlType.Date), (2, EmAppControlType.Date), (3, EmAppControlType.Numeric));

    private static string Check(FormulaEngineModeKind mode, EmAppFormularType type, string expression)
    {
        FormulaEngineMode.Current = mode;
        return AppTransactionFormulaBL.CheckFormulaCanEvaluate(LeaveFields, (int)type, null, expression);
    }

    private const string ValidTypedDateMath = "transactionfieldid_3 = (transactionfieldid_2 - transactionfieldid_1).Value.Days + 1";

    [Fact]
    public void Typed_check_accepts_date_math_that_only_the_typed_engine_can_run()
    {
        Assert.NotNull(Check(FormulaEngineModeKind.Legacy, EmAppFormularType.Assignment, ValidTypedDateMath));
        Assert.Null(Check(FormulaEngineModeKind.Typed, EmAppFormularType.Assignment, ValidTypedDateMath));
    }

    [Fact]
    public void Typed_check_still_flags_date_minus_date_assigned_to_a_number()
    {
        Assert.NotNull(Check(FormulaEngineModeKind.Typed, EmAppFormularType.Assignment,
            "transactionfieldid_3 = transactionfieldid_2 - transactionfieldid_1 + 1"));
    }

    [Fact]
    public void Typed_check_accepts_a_date_rule_and_system_tokens()
    {
        Assert.Null(Check(FormulaEngineModeKind.Typed, EmAppFormularType.BooleanExpressionError, "transactionfieldid_2 >= transactionfieldid_1"));
        Assert.Null(Check(FormulaEngineModeKind.Typed, EmAppFormularType.BooleanExpressionError, "transactionfieldid_2 >= [Today]"));
        Assert.Null(Check(FormulaEngineModeKind.Typed, EmAppFormularType.BooleanExpressionError, "transactionfieldid_3 != [CurrentUserID]"));
    }

    [Fact]
    public void Typed_check_flags_a_rule_that_neither_engine_can_parse()
    {
        Assert.NotNull(Check(FormulaEngineModeKind.Typed, EmAppFormularType.BooleanExpressionError, "transactionfieldid_3 >>> ("));
    }

    [Fact]
    public void Legacy_and_shadow_checks_behave_as_before()
    {
        Assert.NotNull(Check(FormulaEngineModeKind.Shadow, EmAppFormularType.Assignment, ValidTypedDateMath));
        Assert.Null(Check(FormulaEngineModeKind.Shadow, EmAppFormularType.BooleanExpressionError, "transactionfieldid_3 > 0"));
    }
}
