using App.BL;

namespace APP.BL.Tests.TenantBusiness;

public class FormulaDateTests
{
    // The helper accepts dates as text or DateTime. A blank date reaches it as text "" or as DateTime.MinValue.
    [Theory]
    [InlineData("DaysBetween(\"12/05/2026\", \"12/01/2026\") + 1", 5)]
    [InlineData("DaysBetween(\"12/01/2026\", \"12/05/2026\")", -4)]
    [InlineData("DaysBetween(\"\", \"12/01/2026\")", 0)]
    [InlineData("DaysBetween(\"12/05/2026\", \"\") + 1", 1)]
    [InlineData("DaysBetween(new DateTime(1, 1, 1), new DateTime(2026, 12, 1))", 0)]
    [InlineData("DaysBetween(new DateTime(2026, 12, 5), new DateTime(1, 1, 1)) + 1", 1)]
    public void DaysBetween_returns_whole_day_difference(string expression, int expected)
    {
        var result = AppTransactionFormulaBL.TargetInterpreter.Eval(expression);
        Assert.Equal(expected, Convert.ToInt32(result));
    }

    [Theory]
    [InlineData("DaysBetween(\"12/05/2026\", \"12/01/2026\") >= 0", true)]
    [InlineData("DaysBetween(\"12/01/2026\", \"12/05/2026\") >= 0", false)]
    [InlineData("DaysBetween(\"\", \"12/05/2026\") >= 0", true)]
    [InlineData("IsDateHasValue(new DateTime(1, 1, 1))", false)]
    [InlineData("IsDateHasValue(new DateTime(2026, 12, 1))", true)]
    public void Date_helpers_work_in_validation_rules(string expression, bool expected)
    {
        var result = AppTransactionFormulaBL.TargetInterpreter.Eval(expression);
        Assert.Equal(expected, (bool)result);
    }
}
