using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using DynamicExpresso;

namespace App.BL
{
    internal readonly struct FormulaArg
    {
        internal FormulaArg(string name, Type type, object value) { Name = name; Type = type; Value = value; }
        internal string Name { get; }
        internal Type Type { get; }
        internal object Value { get; }
    }

    // Evaluates a formula with typed parameters instead of pasting values into the text.
    // Field tokens (transactionfieldid_N) are already valid identifiers; system tokens such as [Today]
    // are rewritten to identifiers (sys_today) first. The compiled lambda is cached per expression + parameter types.
    internal static class TypedFormulaEvaluator
    {
        internal const string SystemPrefix = "sys_";
        internal static readonly string[] SystemTokenNames = { "CurrentUserID", "CurrentPartnerID", "CurrentUserIPAddress", "Today", "Now" };

        private const int MaxCachedLambdas = 2000;

        private static readonly Regex FieldToken = new Regex(
            @"\b" + Regex.Escape(AppTransactionFormulaBL.FormaulPrefix) + @"(\d+)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly Regex SystemToken = new Regex(
            @"\[(" + string.Join("|", SystemTokenNames) + @")\]", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        private static readonly ConcurrentDictionary<string, Lambda> Cache = new ConcurrentDictionary<string, Lambda>();

        // Lower-cases field tokens and turns [Today] style tokens into identifiers.
        // Returns the ids of the fields the expression uses and the system tokens it uses (lower case).
        internal static string Normalize(string expression, out List<int> fieldIds, out List<string> systemTokens)
        {
            var ids = new List<int>();
            var systems = new List<string>();

            string text = FieldToken.Replace(expression ?? string.Empty, m =>
            {
                int id = int.Parse(m.Groups[1].Value);
                if (!ids.Contains(id)) ids.Add(id);
                return AppTransactionFormulaBL.FormaulPrefix + id;
            });

            text = SystemToken.Replace(text, m =>
            {
                string name = m.Groups[1].Value.ToLowerInvariant();
                if (!systems.Contains(name)) systems.Add(name);
                return SystemPrefix + name;
            });

            fieldIds = ids;
            systemTokens = systems;
            return text;
        }

        // Throws on a parse error or a runtime error; the caller decides whether to fall back.
        internal static object Evaluate(string normalizedExpression, IReadOnlyList<FormulaArg> args)
        {
            var distinct = args.GroupBy(a => a.Name).Select(g => g.First()).ToList();
            Lambda lambda = GetLambda(normalizedExpression, distinct);

            object result = lambda.Invoke(distinct.Select(a => a.Value).ToArray());

            if (result is double d && (double.IsNaN(d) || double.IsInfinity(d)))
            {
                NLog.LogManager.GetCurrentClassLogger().Warn("Formula result is not a finite number; using 0: {0}", normalizedExpression);
                return 0d;
            }
            // A blank date goes in as DateTime.MinValue; a formula that copies it must leave the target blank, not write year 0001.
            if (result is DateTime date && date == DateTime.MinValue) return null;
            return result;
        }

        // Parse only (no cache, no invoke); throws the parse error. Used by the save-time check.
        internal static void CheckParses(string normalizedExpression, IReadOnlyList<FormulaArg> args)
        {
            var distinct = args.GroupBy(a => a.Name).Select(g => g.First());
            AppTransactionFormulaBL.TargetInterpreter.Parse(normalizedExpression, distinct.Select(a => new Parameter(a.Name, a.Type)).ToArray());
        }

        private static Lambda GetLambda(string expression, List<FormulaArg> args)
        {
            string key = expression + "|" + string.Join(",", args.Select(a => a.Name + ":" + a.Type.FullName));

            if (Cache.TryGetValue(key, out Lambda cached)) return cached;

            Lambda lambda = AppTransactionFormulaBL.TargetInterpreter.Parse(expression, args.Select(a => new Parameter(a.Name, a.Type)).ToArray());

            if (Cache.Count >= MaxCachedLambdas) Cache.Clear();
            Cache[key] = lambda;
            return lambda;
        }

        internal static int CachedCount => Cache.Count;
        internal static void ClearCache() => Cache.Clear();
    }
}
