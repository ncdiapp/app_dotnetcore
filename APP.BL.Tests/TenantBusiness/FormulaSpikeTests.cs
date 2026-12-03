using System.Globalization;
using DynamicExpresso;
using App.BL;
using Xunit.Abstractions;

namespace APP.BL.Tests.TenantBusiness;

// Phase 0 spike for Document/FormulaEngine/Typed-Parameter-Evaluation-Plan.md.
// Records how DynamicExpresso and the current engine behave; it asserts nothing except that it ran.
public class FormulaSpikeTests
{
    private readonly ITestOutputHelper _out;
    public FormulaSpikeTests(ITestOutputHelper output) => _out = output;

    private static string Show(object? v) => v == null ? "null" : $"{v} ({v.GetType().Name})";

    private string Legacy(string label, string expr)
    {
        string r;
        try { r = Show(AppTransactionFormulaBL.ParseAndEvaluteExpress(expr)); }
        catch (Exception ex) { r = "THROWS " + ex.GetType().Name + ": " + ex.Message; }
        _out.WriteLine($"LEGACY  {label,-34} {expr,-40} => {r}");
        return r;
    }

    private static Interpreter NewInterpreter() => new Interpreter()
        .SetFunction("DaysBetween", (Func<object, object, int>)ExpressionEval.EvaluatorHelpers.DaysBetween);

    private void Typed(string label, string expr, params (string name, Type type, object? value)[] ps)
    {
        string r;
        try
        {
            var parameters = ps.Select(p => new Parameter(p.name, p.type)).ToArray();
            var lambda = NewInterpreter().Parse(expr, parameters);
            r = Show(lambda.Invoke(ps.Select(p => p.value).ToArray()));
        }
        catch (Exception ex) { r = "THROWS " + ex.GetType().Name + ": " + ex.Message; }
        _out.WriteLine($"TYPED   {label,-34} {expr,-40} => {r}");
    }

    [Fact]
    public void Legacy_characterization()
    {
        Legacy("int division", "5 / 2");
        Legacy("double division", "5 / 2.0");
        Legacy("negative operand", "5 - -5");
        Legacy("double minus negative", "5--5");
        Legacy("scientific literal", "1E-05 + 1");
        Legacy("blank checkbox == true", "\"\" == true");
        Legacy("string >= string", "\"01/01/2027\" >= \"12/05/2026\"");
        Legacy("string.IsNullOrEmpty", "string.IsNullOrEmpty(\"\")");
        Legacy("ternary mixed types", "true ? 1 : \"a\"");
        Legacy("bool and number", "5 > 2 && 1 == 1");
    }

    [Fact]
    public void Typed_behaviour()
    {
        var d1 = new DateTime(2026, 12, 1);
        var d2 = new DateTime(2026, 12, 5);

        Typed("DateTime? subtraction", "end - start", ("end", typeof(DateTime?), d2), ("start", typeof(DateTime?), d1));
        Typed("DateTime? sub, one null", "end - start", ("end", typeof(DateTime?), d2), ("start", typeof(DateTime?), null));
        Typed("DateTime? >=", "end >= start", ("end", typeof(DateTime?), d2), ("start", typeof(DateTime?), d1));
        Typed("DateTime? >= with null", "end >= start", ("end", typeof(DateTime?), d2), ("start", typeof(DateTime?), null));
        Typed("DateTime? == null", "end == null", ("end", typeof(DateTime?), null));
        Typed("(end-start).Days + 1", "(end - start).Value.Days + 1", ("end", typeof(DateTime?), d2), ("start", typeof(DateTime?), d1));
        Typed("DaysBetween(DateTime?, ..)", "DaysBetween(end, start) + 1", ("end", typeof(DateTime?), d2), ("start", typeof(DateTime?), d1));
        Typed("DaysBetween with null", "DaysBetween(end, start)", ("end", typeof(DateTime?), d2), ("start", typeof(DateTime?), null));
        Typed("double division", "a / b", ("a", typeof(double), 5d), ("b", typeof(double), 2d));
        Typed("double / zero", "a / b", ("a", typeof(double), 5d), ("b", typeof(double), 0d));
        Typed("double * int literal", "a * 2", ("a", typeof(double), 2.5d));
        Typed("negative operand", "a - -5", ("a", typeof(double), 5d));
        Typed("int? == 3", "ddl == 3", ("ddl", typeof(int?), 3));
        Typed("int? == 3 (null)", "ddl == 3", ("ddl", typeof(int?), null));
        Typed("bool? == true", "cb == true", ("cb", typeof(bool?), true));
        Typed("bool? == true (null)", "cb == true", ("cb", typeof(bool?), null));
        Typed("string + double", "s + n", ("s", typeof(string), "x"), ("n", typeof(double), 2.5d));
        Typed("string.IsNullOrEmpty", "string.IsNullOrEmpty(s)", ("s", typeof(string), ""));
        Typed("ternary mixed types", "c ? 1 : \"a\"", ("c", typeof(bool), true));
        Typed("ternary same types", "c ? 1 : 2", ("c", typeof(bool), true));
        Typed("text with quotes", "s == \"a\\\"b\"", ("s", typeof(string), "a\"b"));
        Typed("&& with nullable bool", "cb == true && n > 0", ("cb", typeof(bool?), true), ("n", typeof(double), 1d));
        Typed("unknown identifier", "nope + 1", ("a", typeof(double), 1d));
    }

    [Fact]
    public void Concurrent_parse_and_invoke_on_one_interpreter()
    {
        var interpreter = NewInterpreter();
        int errors = 0;
        Parallel.For(0, 4000, i =>
        {
            try
            {
                var lambda = interpreter.Parse($"a * {i % 7} + 1", new Parameter("a", typeof(double)));
                object r = lambda.Invoke((double)i);
                if (Convert.ToDouble(r) != i * (i % 7) + 1) Interlocked.Increment(ref errors);
            }
            catch { Interlocked.Increment(ref errors); }
        });
        _out.WriteLine($"CONCURRENT errors out of 4000 = {errors}");
    }

    [Theory]
    [InlineData("de-DE")]
    [InlineData("fr-FR")]
    public void Culture_effect_on_pasted_numbers(string culture)
    {
        var old = CultureInfo.CurrentCulture;
        try
        {
            CultureInfo.CurrentCulture = new CultureInfo(culture);
            string pasted = (2.5d).ToString();   // what the legacy substitution pastes
            Legacy($"{culture} pasted 2.5", pasted + " * 2");
            Typed($"{culture} typed 2.5", "a * 2", ("a", typeof(double), 2.5d));
        }
        finally { CultureInfo.CurrentCulture = old; }
    }
}
