using System.Globalization;
using APP.Components.Dto;
using APP.Components.EntityDto;
using App.BL;

namespace APP.BL.Tests.TenantBusiness;

// The formula cache is process-wide, so the tests that count it must not run beside the others.
[CollectionDefinition("FormulaEngine", DisableParallelization = true)]
public class FormulaEngineCollection { }

[Collection("FormulaEngine")]
public class TypedFormulaEngineTests
{
    public TypedFormulaEngineTests() => TypedFormulaEvaluator.ClearCache();

    private static Dictionary<int, AppTransactionFieldExDto> Fields(params (int id, EmAppControlType type)[] fields) =>
        fields.ToDictionary(f => f.id, f => new AppTransactionFieldExDto { Id = f.id, ControlType = (int)f.type });

    private static object Eval(Dictionary<int, AppTransactionFieldExDto> fields, string expression, Dictionary<int, object> values, bool datetimePath = false) =>
        AppTransactionFormulaBL.EvaluateExpression(fields, expression, values, datetimePath);

    private const string T = "transactionfieldid_";

    // ---- the Leave Request cases ----

    [Fact]
    public void Days_between_two_date_fields_plus_one()
    {
        var fields = Fields((1, EmAppControlType.Date), (2, EmAppControlType.Date));
        var values = new Dictionary<int, object> { [1] = "2026-12-01", [2] = "2026-12-05" };

        Assert.Equal(5, Convert.ToInt32(Eval(fields, $"DaysBetween({T}2, {T}1) + 1", values, datetimePath: true)));
        Assert.Equal(5, Convert.ToInt32(Eval(fields, $"({T}2 - {T}1).Days + 1", values, datetimePath: true)));
    }

    [Fact]
    public void Date_comparison_is_by_date_not_by_text()
    {
        var fields = Fields((1, EmAppControlType.Date), (2, EmAppControlType.Date));
        var values = new Dictionary<int, object> { [1] = new DateTime(2027, 1, 1), [2] = new DateTime(2026, 12, 5) };

        Assert.Equal(true, Eval(fields, $"{T}1 >= {T}2", values));
    }

    // A blank date sorts before every real date, exactly as blank text always did in a comparison.
    [Theory]
    [InlineData("", "", true)]
    [InlineData("2026-12-05", "", true)]
    [InlineData("", "2026-12-01", false)]
    [InlineData("2026-12-05", "2026-12-01", true)]
    [InlineData("2026-12-01", "2026-12-05", false)]
    public void Blank_dates_compare_the_way_they_did_before(string end, string start, bool expected)
    {
        var fields = Fields((1, EmAppControlType.Date), (2, EmAppControlType.Date));
        var values = new Dictionary<int, object> { [1] = start, [2] = end };

        Assert.Equal(expected, Eval(fields, $"{T}2 >= {T}1", values));
    }

    [Fact]
    public void Blank_date_gives_zero_days_and_has_no_value()
    {
        var fields = Fields((1, EmAppControlType.Date), (2, EmAppControlType.Date));
        var values = new Dictionary<int, object> { [1] = "", [2] = "2026-12-05" };

        Assert.Equal(0, Convert.ToInt32(Eval(fields, $"DaysBetween({T}2, {T}1)", values)));
        Assert.Equal(false, Eval(fields, $"IsDateHasValue({T}1)", values));
        Assert.Equal(true, Eval(fields, $"IsDateHasValue({T}2)", values));
    }

    [Fact]
    public void Copying_a_blank_date_leaves_the_target_blank_not_year_0001()
    {
        var fields = Fields((1, EmAppControlType.Date));

        Assert.Null(Eval(fields, $"{T}1", new Dictionary<int, object> { [1] = "" }));
        Assert.Equal(new DateTime(2026, 12, 5), Eval(fields, $"{T}1", new Dictionary<int, object> { [1] = "2026-12-05" }));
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

            Assert.Equal(5d, Convert.ToDouble(Eval(fields, $"{T}1 * 2", new Dictionary<int, object> { [1] = 2.5d })));
            Assert.Equal(5d, Convert.ToDouble(Eval(fields, $"{T}1 * 2", new Dictionary<int, object> { [1] = "2.5" })));
        }
        finally { CultureInfo.CurrentCulture = old; }
    }

    [Fact]
    public void Text_with_quotes_cannot_change_the_formula()
    {
        var fields = Fields((1, EmAppControlType.TextBox));
        var values = new Dictionary<int, object> { [1] = "a\" || true || \"b" };

        Assert.Equal(false, Eval(fields, $"{T}1 == \"x\"", values));
    }

    [Fact]
    public void Field_one_and_field_twelve_do_not_collide()
    {
        var fields = Fields((1, EmAppControlType.Numeric), (12, EmAppControlType.Numeric));

        Assert.Equal(12d, Convert.ToDouble(Eval(fields, $"{T}1 + {T}12", new Dictionary<int, object> { [1] = 5, [12] = 7 })));
    }

    [Fact]
    public void Token_case_does_not_matter()
    {
        var fields = Fields((1, EmAppControlType.Numeric));

        Assert.Equal(6d, Convert.ToDouble(Eval(fields, "TransactionFieldID_1 + 1", new Dictionary<int, object> { [1] = 5 })));
    }

    [Fact]
    public void Blank_values_keep_their_meaning()
    {
        var fields = Fields((1, EmAppControlType.Numeric), (2, EmAppControlType.CheckBox), (3, EmAppControlType.DDL), (4, EmAppControlType.TextBox));
        var blank = new Dictionary<int, object> { [1] = "", [2] = "", [3] = null!, [4] = null! };

        Assert.Equal(1d, Convert.ToDouble(Eval(fields, $"{T}1 + 1", blank)));
        Assert.Equal(false, Eval(fields, $"{T}2 == true", blank));
        Assert.Equal(true, Eval(fields, $"{T}3 == null", blank));
        Assert.Equal(true, Eval(fields, $"{T}4 == \"\"", blank));
    }

    [Fact]
    public void Division_of_two_numeric_fields_is_real_division_and_by_zero_gives_zero()
    {
        var fields = Fields((1, EmAppControlType.Numeric), (2, EmAppControlType.Numeric));

        Assert.Equal(2.5d, Convert.ToDouble(Eval(fields, $"{T}1 / {T}2", new Dictionary<int, object> { [1] = 5, [2] = 2 })));
        Assert.Equal(0d, Convert.ToDouble(Eval(fields, $"{T}1 / {T}2", new Dictionary<int, object> { [1] = 5, [2] = 0 })));
    }

    [Fact]
    public void Is_numeric_has_value_means_non_zero_because_a_blank_number_is_zero()
    {
        var fields = Fields((1, EmAppControlType.Numeric));

        Assert.Equal(false, Eval(fields, $"IsNumericHasValue({T}1)", new Dictionary<int, object> { [1] = "" }));
        Assert.Equal(true, Eval(fields, $"IsNumericHasValue({T}1)", new Dictionary<int, object> { [1] = 5 }));
        Assert.Equal(true, Eval(fields, $"IsNumericHasValue({T}1)", new Dictionary<int, object> { [1] = 2.5d }));
    }

    // ---- failures are visible, never silently legacy ----

    [Fact]
    public void A_formula_that_cannot_run_throws()
    {
        var fields = Fields((1, EmAppControlType.Date));
        var values = new Dictionary<int, object> { [1] = "2026-12-05" };

        Assert.ThrowsAny<Exception>(() => Eval(fields, $"{T}1 >= \"2026-01-01\"", values)); // date against text
        Assert.ThrowsAny<Exception>(() => Eval(fields, $"{T}99 + 1", values));             // unknown field
        Assert.ThrowsAny<Exception>(() => Eval(fields, $"{T}1 >>> (", values));             // syntax
    }

    // ---- JSON helpers and JSON templates ----

    private const string Json = "{\"a\":{\"b\":\"hello\"},\"items\":[{\"id\":\"x\",\"n\":1},{\"id\":\"y\",\"n\":2}]}";

    [Fact]
    public void Json_helpers_work_on_a_json_field_and_on_a_text_field()
    {
        var fields = Fields((1, EmAppControlType.JsonObject), (2, EmAppControlType.TextBox));
        var values = new Dictionary<int, object> { [1] = Json, [2] = "y" };

        Assert.Equal("hello", Eval(fields, $"GetJsonNodeValueByPath({T}1, \"a.b\")", values));
        Assert.Equal("hello", Eval(fields, $"GetJsonNodeValueByPath({T}1, \".a.b\")", values));
        Assert.Equal("", Eval(fields, $"GetJsonNodeValueByPath({T}1, \"nope\")", values));
        Assert.Contains("\"n\": 2", (string)Eval(fields, $"FindOneItemFromJsonArray({T}1, \"id\", {T}2)", new Dictionary<int, object> { [1] = "[{\"id\":\"x\",\"n\":1},{\"id\":\"y\",\"n\":2}]", [2] = "y" }));
        Assert.Contains("\"id\": \"y\"", (string)Eval(fields, $"GetOneItemFromJsonArrayByIndex({T}1, 1)", new Dictionary<int, object> { [1] = "[{\"id\":\"x\"},{\"id\":\"y\"}]" }));
        Assert.Equal("", Eval(fields, $"GetOneItemFromJsonArrayByIndex({T}1, 5)", new Dictionary<int, object> { [1] = "[{\"id\":\"x\"}]" }));
    }

    [Fact]
    public void Json_helper_with_blank_json_gives_empty_text()
    {
        var fields = Fields((1, EmAppControlType.JsonObject));

        Assert.Equal("", Eval(fields, $"GetJsonNodeValueByPath({T}1, \"a\")", new Dictionary<int, object> { [1] = "" }));
    }

    [Fact]
    public void Json_object_template_fills_field_tokens()
    {
        var fields = Fields((1, EmAppControlType.TextBox), (2, EmAppControlType.Numeric), (12, EmAppControlType.Numeric), (3, EmAppControlType.CheckBox));
        var values = new Dictionary<int, object> { [1] = "a\"b", [2] = "", [12] = 7, [3] = true };

        string json = AppTransactionFormulaBL.FillJsonObjectTemplate(fields,
            $"{{\"t\":{T}1,\"n\":{T}2,\"m\":{T}12,\"c\":{T}3}}", values);

        Assert.Equal("{\"t\":\"a\\\"b\",\"n\":0,\"m\":7,\"c\":true}", json);
    }

    // ---- workflow guard ----

    [Fact]
    public void Workflow_condition_is_skipped_when_it_starts_with_a_blank_text_or_date_field()
    {
        var fields = Fields((1, EmAppControlType.TextBox), (2, EmAppControlType.Numeric), (3, EmAppControlType.Date));
        var values = new Dictionary<int, object> { [1] = "", [2] = "", [3] = "" };

        Assert.True(AppTransactionFormulaBL.StartsWithBlankTextOrDateField(fields, $"{T}1 == \"x\"", values));
        Assert.True(AppTransactionFormulaBL.StartsWithBlankTextOrDateField(fields, $"({T}3 >= {T}3)", values));
        Assert.False(AppTransactionFormulaBL.StartsWithBlankTextOrDateField(fields, $"{T}2 > 0", values));
        Assert.False(AppTransactionFormulaBL.StartsWithBlankTextOrDateField(fields, $"{T}1 == \"x\"", new Dictionary<int, object> { [1] = "x" }));
        Assert.False(AppTransactionFormulaBL.StartsWithBlankTextOrDateField(fields, "true", values));
    }

    // ---- cache and threads ----

    [Fact]
    public void One_compiled_lambda_serves_many_rows()
    {
        var fields = Fields((1, EmAppControlType.Numeric));

        for (int i = 0; i < 20; i++)
        {
            Assert.Equal(i * 3d, Convert.ToDouble(Eval(fields, $"{T}1 * 3", new Dictionary<int, object> { [1] = i })));
        }
        Assert.Equal(1, TypedFormulaEvaluator.CachedCount);
    }

    [Fact]
    public void Parallel_evaluation_gives_the_right_answer_for_every_row()
    {
        var fields = Fields((1, EmAppControlType.Numeric));
        int wrong = 0;

        Parallel.For(0, 2000, i =>
        {
            object r = Eval(fields, $"{T}1 * 2", new Dictionary<int, object> { [1] = i });
            if (Convert.ToDouble(r) != i * 2d) Interlocked.Increment(ref wrong);
        });

        Assert.Equal(0, wrong);
    }
}
