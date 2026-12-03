using App.BL;

namespace APP.BL.Tests.TenantBusiness;

public class FormulaDateTests
{
    // Date fields reach the expression as quoted strings, as RightSideAssignmentEXpressWithRealValue produces.
    [Theory]
    [InlineData("DaysBetween(\"12/05/2026\", \"12/01/2026\") + 1", 5)]
    [InlineData("DaysBetween(\"12/01/2026\", \"12/05/2026\")", -4)]
    [InlineData("DaysBetween(\"\", \"12/01/2026\")", 0)]
    [InlineData("DaysBetween(\"12/05/2026\", \"\") + 1", 1)]
    public void DaysBetween_returns_whole_day_difference(string expression, int expected)
    {
        var result = AppTransactionFormulaBL.ParseAndEvaluteExpress(expression);
        Assert.Equal(expected, Convert.ToInt32(result));
    }

    [Theory]
    [InlineData("DaysBetween(\"12/05/2026\", \"12/01/2026\") >= 0", true)]
    [InlineData("DaysBetween(\"12/01/2026\", \"12/05/2026\") >= 0", false)]
    [InlineData("DaysBetween(\"\", \"12/05/2026\") >= 0", true)]
    public void DaysBetween_works_in_validation_rules(string expression, bool expected)
    {
        var result = AppTransactionFormulaBL.ParseAndEvaluteExpress(expression);
        Assert.Equal(expected, (bool)result);
    }
}
