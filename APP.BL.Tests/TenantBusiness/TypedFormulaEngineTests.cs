using System.Globalization;
using APP.Components.Dto;
using APP.Components.EntityDto;
using App.BL;

namespace APP.BL.Tests.TenantBusiness;

// FormulaEngine:Mode is process-wide, so these tests run one at a time and restore it.
[CollectionDefinition("FormulaEngineMode", DisableParallelization = true)]
public class FormulaEngineModeCollection { }

[Collection("FormulaEngineMode")]
public class TypedFormulaEngineTests : IDisposable
{
    private const int Sentinel = 42;
    private readonly FormulaEngineModeKind _saved = FormulaEngineMode.Current;

    public TypedFormulaEngineTests() => TypedFormulaEvaluator_Clear();
    public void Dispose() => FormulaEngineMode.Current = _saved;

    private static void TypedFormulaEvaluator_Clear() => TypedFormulaEvaluator.ClearCache();

    private static Dictionary<int, AppTransactionFieldExDto> Fields(params (int id, EmAppControlType type)[] fields) =>
        fields.ToDictionary(f => f.id, f => new AppTransactionFieldExDto { Id = f.id, ControlType = (int)f.type });

    private static object Run(FormulaEngineModeKind mode, Dictionary<int, AppTransactionFieldExDto> fields, string expression,
        Dictionary<int, object> values, bool datetimePath = false, Func<object>? legacy = null)
    {
        FormulaEngineMode.Current = mode;
        return AppTransactionFormulaBL.EvaluateByEngineMode(fields, expression, expression, values, datetimePath, legacy ?? (() => Sentinel));
    }

    private static object Typed(Dictionary<int, AppTransactionFieldExDto> fields, string expression, Dictionary<int, object> values, bool datetimePath = false) =>
        Run(FormulaEngineModeKind.Typed, fields, expression, values, datetimePath);

    // ---- the Leave Request cases ----

    [Fact]
    public void Days_between_two_date_fields_plus_one()
    {
        var fields = Fields((1, EmAppControlType.Date), (2, EmAppControlType.Date));
        var values = new Dictionary<int, object> { [1] = "2026-12-01", [2] = "2026-12-05" };

        Assert.Equal(5, Convert.ToInt32(Typed(fields, "DaysBetween(transactionfieldid_2, transactionfieldid_1) + 1", values, datetimePath: true)));
    }

    [Fact]
    public void Date_comparison_is_by_date_not_by_text()
    {
        var fields = Fields((1, EmAppControlType.Date), (2, EmAppControlType.Date));
        var values = new Dictionary<int, object> { [1] = new DateTime(2027, 1, 1), [2] = new DateTime(2026, 12, 5) };

        Assert.Equal(true, Typed(fields, "transactionfieldid_1 >= transactionfieldid_2", values));
    }

    [Fact]
    public void Blank_date_makes_a_comparison_false_and_days_zero()
    {
        var fields = Fields((1, EmAppControlType.Date), (2, EmAppControlType.Date));
        var values = new Dictionary<int, object> { [1] = "", [2] = "2026-12-05" };

        Assert.Equal(false, Typed(fields, "transactionfieldid_2 >= transactionfieldid_1", values));
        Assert.Equal(0, Convert.ToInt32(Typed(fields, "DaysBetween(transactionfieldid_2, transactionfieldid_1)", values)));
    }

    // ---- values stay typed ----

    [Theory]
    [InlineData("en-US")]
    [InlineData("de-DE")]
    [InlineData("fr-FR")]
    public void Decimal_values_work_under_any_server_culture(string culture)
    {
        var old = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo(culture);
            var fields = Fields((1, EmAppControlType.Numeric));

            Assert.Equal(5d, Convert.ToDouble(Typed(fields, "transactionfieldid_1 * 2", new Dictionary<int, object> { [1] = 2.5d })));
            Assert.Equal(5d, Convert.ToDouble(Typed(fields, "transactionfieldid_1 * 2", new Dictionary<int, object> { [1] = "2.5" })));
        }
        finally { CultureInfo.CurrentCulture = old; }
    }

    [Fact]
    public void Text_with_quotes_cannot_change_the_formula()
    {
        var fields = Fields((1, EmAppControlType.TextBox));
        var values = new Dictionary<int, object> { [1] = "a\" || true || \"b" };

        Assert.Equal(false, Typed(fields, "transactionfieldid_1 == \"x\"", values));
    }

    [Fact]
    public void Field_one_and_field_twelve_do_not_collide()
    {
        var fields = Fields((1, EmAppControlType.Numeric), (12, EmAppControlType.Numeric));
        var values = new Dictionary<int, object> { [1] = 5, [12] = 7 };

        Assert.Equal(12d, Convert.ToDouble(Typed(fields, "transactionfieldid_1 + transactionfieldid_12", values)));
    }

    [Fact]
    public void Token_case_does_not_matter()
    {
        var fields = Fields((1, EmAppControlType.Numeric));

        Assert.Equal(6d, Convert.ToDouble(Typed(fields, "TransactionFieldID_1 + 1", new Dictionary<int, object> { [1] = 5 })));
    }

    [Fact]
    public void Blank_values_keep_the_legacy_meaning()
    {
        var fields = Fields((1, EmAppControlType.Numeric), (2, EmAppControlType.CheckBox), (3, EmAppControlType.DDL), (4, EmAppControlType.TextBox));
        var blank = new Dictionary<int, object> { [1] = "", [2] = "", [3] = null!, [4] = null! };

        Assert.Equal(1d, Convert.ToDouble(Typed(fields, "transactionfieldid_1 + 1", blank)));
        Assert.Equal(false, Typed(fields, "transactionfieldid_2 == true", blank));
        Assert.Equal(true, Typed(fields, "transactionfieldid_3 == null", blank));
        Assert.Equal(true, Typed(fields, "transactionfieldid_4 == \"\"", blank));
    }

    [Fact]
    public void Division_of_two_numeric_fields_is_real_division()
    {
        var fields = Fields((1, EmAppControlType.Numeric), (2, EmAppControlType.Numeric));

        Assert.Equal(2.5d, Convert.ToDouble(Typed(fields, "transactionfieldid_1 / transactionfieldid_2", new Dictionary<int, object> { [1] = 5, [2] = 2 })));
    }

    [Fact]
    public void Division_by_zero_gives_zero_not_infinity()
    {
        var fields = Fields((1, EmAppControlType.Numeric), (2, EmAppControlType.Numeric));

        Assert.Equal(0d, Convert.ToDouble(Typed(fields, "transactionfieldid_1 / transactionfieldid_2", new Dictionary<int, object> { [1] = 5, [2] = 0 })));
    }

    // ---- routing ----

    [Fact]
    public void Legacy_mode_uses_only_the_legacy_engine()
    {
        var fields = Fields((1, EmAppControlType.Numeric));

        Assert.Equal(Sentinel, Run(FormulaEngineModeKind.Legacy, fields, "transactionfieldid_1 + 1", new Dictionary<int, object> { [1] = 1 }));
    }

    [Fact]
    public void Typed_mode_falls_back_to_legacy_when_the_typed_engine_cannot_run_the_formula()
    {
        var fields = Fields((1, EmAppControlType.Date));
        var values = new Dictionary<int, object> { [1] = "2026-12-05" };

        // a date field compared with a text literal does not parse as typed
        Assert.Equal(Sentinel, Run(FormulaEngineModeKind.Typed, fields, "transactionfieldid_1 >= \"2026-01-01\"", values));
        // an unknown field has no parameter
        Assert.Equal(Sentinel, Run(FormulaEngineModeKind.Typed, fields, "transactionfieldid_99 + 1", values));
    }

    [Fact]
    public void Json_helper_formulas_stay_on_the_legacy_engine()
    {
        var fields = Fields((1, EmAppControlType.TextBox));

        Assert.Equal(Sentinel, Run(FormulaEngineModeKind.Typed, fields, "GetJsonNodeValueByPath(transactionfieldid_1, \"a.b\")",
            new Dictionary<int, object> { [1] = "{}" }));
    }

    [Fact]
    public void Shadow_mode_returns_the_legacy_result_even_when_the_typed_result_differs()
    {
        var fields = Fields((1, EmAppControlType.Numeric));

        Assert.Equal(777, Run(FormulaEngineModeKind.Shadow, fields, "transactionfieldid_1 + 1", new Dictionary<int, object> { [1] = 1 }, legacy: () => 777));
    }

    [Fact]
    public void Shadow_mode_rethrows_a_legacy_error()
    {
        var fields = Fields((1, EmAppControlType.Numeric));

        Assert.Throws<InvalidOperationException>(() =>
            Run(FormulaEngineModeKind.Shadow, fields, "transactionfieldid_1 + 1", new Dictionary<int, object> { [1] = 1 },
                legacy: () => throw new InvalidOperationException("legacy failed")));
    }

    // ---- cache and threads ----

    [Fact]
    public void One_compiled_lambda_serves_many_rows()
    {
        var fields = Fields((1, EmAppControlType.Numeric));

        for (int i = 0; i < 20; i++)
        {
            Assert.Equal(i * 3d, Convert.ToDouble(Typed(fields, "transactionfieldid_1 * 3", new Dictionary<int, object> { [1] = i })));
        }
        Assert.Equal(1, TypedFormulaEvaluator.CachedCount);
    }

    [Fact]
    public void Parallel_evaluation_gives_the_right_answer_for_every_row()
    {
        var fields = Fields((1, EmAppControlType.Numeric));
        int wrong = 0;
        FormulaEngineMode.Current = FormulaEngineModeKind.Typed;

        Parallel.For(0, 2000, i =>
        {
            object r = AppTransactionFormulaBL.EvaluateByEngineMode(fields, "transactionfieldid_1 * 2", "transactionfieldid_1 * 2",
                new Dictionary<int, object> { [1] = i }, false, () => Sentinel);
            if (Convert.ToDouble(r) != i * 2d) Interlocked.Increment(ref wrong);
        });

        Assert.Equal(0, wrong);
    }

    // ---- mode setting and shadow classification ----

    [Theory]
    [InlineData("Typed", FormulaEngineModeKind.Typed)]
    [InlineData("shadow", FormulaEngineModeKind.Shadow)]
    [InlineData(" Legacy ", FormulaEngineModeKind.Legacy)]
    [InlineData("typo", FormulaEngineModeKind.Legacy)]
    [InlineData("", FormulaEngineModeKind.Legacy)]
    [InlineData(null, FormulaEngineModeKind.Legacy)]
    public void Mode_setting_is_forgiving_and_defaults_to_legacy(string? text, FormulaEngineModeKind expected)
    {
        FormulaEngineMode.Current = FormulaEngineModeKind.Typed;
        FormulaEngineMode.Configure(text!);

        Assert.Equal(expected, FormulaEngineMode.Current);
    }

    [Fact]
    public void Shadow_classification()
    {
        var boom = new Exception("x");

        Assert.Equal(FormulaShadowCompare.Same, FormulaShadowCompare.Classify(6, null, 6d, null));
        Assert.Equal(FormulaShadowCompare.Different, FormulaShadowCompare.Classify(2, null, 2.5d, null));
        Assert.Equal(FormulaShadowCompare.Improved, FormulaShadowCompare.Classify(null, boom, 5, null));
        Assert.Equal(FormulaShadowCompare.TypedFailed, FormulaShadowCompare.Classify(5, null, null, boom));
        Assert.Equal(FormulaShadowCompare.BothFailed, FormulaShadowCompare.Classify(null, boom, null, boom));
    }
}
