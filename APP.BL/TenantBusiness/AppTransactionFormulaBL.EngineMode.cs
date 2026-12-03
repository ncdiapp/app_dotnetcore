using System;
using System.Collections.Generic;
using System.Runtime.ExceptionServices;
using APP.Components.Dto;
using APP.Components.EntityDto;
using APP.Framework;
using APP.Framework.Globalization;

namespace App.BL
{
    // Routes one formula evaluation to the legacy text-pasting engine, the typed engine, or both (shadow).
    // See Document/FormulaEngine/Typed-Parameter-Evaluation-Plan.md.
    public static partial class AppTransactionFormulaBL
    {
        private static readonly string[] LegacyOnlyMarkers =
        {
            GetJsonNodeValueByPathFunction, FindOneItemFromJsonArrayFunction, GetOneItemFromJsonArrayByIndexFunction
        };

        // legacy: the existing "paste values, then ParseAndEvaluteExpress" call, unchanged.
        internal static object EvaluateByEngineMode(Dictionary<int, AppTransactionFieldExDto> dictAllTransactionField, string formulaText,
            string expression, Dictionary<int, object> dictFieldValue, bool datetimePath, Func<object> legacy)
        {
            FormulaEngineModeKind mode = FormulaEngineMode.Current;

            if (mode == FormulaEngineModeKind.Legacy || UsesLegacyOnlyFeature(expression))
            {
                return legacy();
            }

            if (mode == FormulaEngineModeKind.Typed)
            {
                try
                {
                    return EvaluateTyped(dictAllTransactionField, expression, dictFieldValue, datetimePath);
                }
                catch (Exception ex)
                {
                    NLog.LogManager.GetCurrentClassLogger().Warn(ex, "Typed formula engine could not run '{0}'; using legacy engine.", formulaText);
                    return legacy();
                }
            }

            return EvaluateShadow(dictAllTransactionField, formulaText, expression, dictFieldValue, datetimePath, legacy);
        }

        private static object EvaluateShadow(Dictionary<int, AppTransactionFieldExDto> dictAllTransactionField, string formulaText,
            string expression, Dictionary<int, object> dictFieldValue, bool datetimePath, Func<object> legacy)
        {
            object legacyResult = null, typedResult = null;
            Exception legacyError = null, typedError = null;

            try { legacyResult = legacy(); } catch (Exception ex) { legacyError = ex; }
            try { typedResult = EvaluateTyped(dictAllTransactionField, expression, dictFieldValue, datetimePath); } catch (Exception ex) { typedError = ex; }

            LogShadowDifference(formulaText, legacyResult, legacyError, typedResult, typedError);

            if (legacyError != null) ExceptionDispatchInfo.Capture(legacyError).Throw();
            return legacyResult;
        }

        private static object EvaluateTyped(Dictionary<int, AppTransactionFieldExDto> dictAllTransactionField, string expression,
            Dictionary<int, object> dictFieldValue, bool datetimePath)
        {
            List<FormulaArg> args = BuildTypedArgs(dictAllTransactionField, expression, dictFieldValue, datetimePath, false, out string normalized);
            return TypedFormulaEvaluator.Evaluate(normalized, args);
        }

        // sampleSystemTokens: the save-time check needs only the types, so it skips ServerContext.
        private static List<FormulaArg> BuildTypedArgs(Dictionary<int, AppTransactionFieldExDto> dictAllTransactionField, string expression,
            Dictionary<int, object> dictFieldValue, bool datetimePath, bool sampleSystemTokens, out string normalized)
        {
            normalized = TypedFormulaEvaluator.Normalize(expression, out List<int> fieldIds, out List<string> systemTokens);
            var args = new List<FormulaArg>();

            foreach (int fieldId in fieldIds)
            {
                if (!dictAllTransactionField.TryGetValue(fieldId, out AppTransactionFieldExDto field) || !dictFieldValue.TryGetValue(fieldId, out object raw))
                {
                    continue; // unknown identifier: the parse fails and the caller falls back
                }

                Type type = FormulaValueTypes.TypeFor(field.ControlType, datetimePath);
                if (type == null) continue;

                args.Add(new FormulaArg(AppTransactionFormulaBL.FormaulPrefix + fieldId, type, FormulaValueTypes.Convert(field.ControlType, raw, datetimePath)));
            }

            foreach (string token in systemTokens)
            {
                args.Add(sampleSystemTokens ? SampleSystemTokenArg(token) : SystemTokenArg(token));
            }

            return args;
        }

        private static FormulaArg SampleSystemTokenArg(string token)
        {
            string name = TypedFormulaEvaluator.SystemPrefix + token;

            switch (token)
            {
                case "currentuserid":
                case "currentpartnerid":
                    return new FormulaArg(name, typeof(int?), 1);
                case "currentuseripaddress":
                    return new FormulaArg(name, typeof(string), "127.0.0.1");
                default:
                    return new FormulaArg(name, typeof(DateTime?), new DateTime(2026, 1, 15));
            }
        }

        // Save-time check for the typed engine: does the expression parse with typed parameters? Null when it does.
        internal static string CheckTypedParses(Dictionary<int, AppTransactionFieldExDto> dictAllTransactionField, string expression,
            Dictionary<int, object> sampleValues, bool datetimePath)
        {
            try
            {
                List<FormulaArg> args = BuildTypedArgs(dictAllTransactionField, expression, sampleValues, datetimePath, true, out string normalized);
                TypedFormulaEvaluator.CheckParses(normalized, args);
                return null;
            }
            catch (FormatException ex)
            {
                // A sample value did not fit its type; that says nothing about the formula, so do not flag it.
                NLog.LogManager.GetCurrentClassLogger().Warn(ex, "Typed save check skipped: {0}", expression);
                return null;
            }
            catch (Exception ex)
            {
                return ex.Message;
            }
        }

        private static FormulaArg SystemTokenArg(string token)
        {
            string name = TypedFormulaEvaluator.SystemPrefix + token;

            switch (token)
            {
                case "currentuserid":
                    return new FormulaArg(name, typeof(int?), ControlTypeValueConverter.ConvertValueToInt(ServerContext.Instance.CurrentUid));
                case "currentpartnerid":
                    return new FormulaArg(name, typeof(int?), ServerContext.Instance.CurrnetClientIdentity.CurrentPartnerId);
                case "currentuseripaddress":
                    return new FormulaArg(name, typeof(string), GetClientIpAddress() ?? "");
                case "today":
                    DateTime clientToday = ClientTimeZoneHelper.ConvertUTCToClientDateTime(DateTime.UtcNow).Date;
                    return new FormulaArg(name, typeof(DateTime?), TrimToSeconds(ClientTimeZoneHelper.ConvertClientToUTCDateTime(clientToday)));
                case "now":
                    return new FormulaArg(name, typeof(DateTime?), TrimToSeconds(ClientTimeZoneHelper.ConvertUTCToClientDateTime(DateTime.UtcNow)));
                default:
                    throw new InvalidOperationException("Unknown system token " + token);
            }
        }

        // The legacy engine builds [Today] and [Now] with year to second only; keep the same values so shadow mode compares like with like.
        private static DateTime TrimToSeconds(DateTime value) =>
            new DateTime(value.Year, value.Month, value.Day, value.Hour, value.Minute, value.Second);

        internal static string RuleCouldNotBeEvaluatedMessage(AppTransactionUnitFormulaExDto formula)
        {
            string name = !string.IsNullOrWhiteSpace(formula.FormulaName) ? formula.FormulaName
                : !string.IsNullOrWhiteSpace(formula.WarningMessage) ? formula.WarningMessage
                : formula.FormulaExpression;

            return StringLocalizer.Localize("App_TransactionUnitFormula_RuleCouldNotBeEvaluated",
                "The validation rule could not be evaluated, so the data was not saved: " + name);
        }

        private static bool UsesLegacyOnlyFeature(string expression)
        {
            if (string.IsNullOrEmpty(expression)) return true;

            foreach (string marker in LegacyOnlyMarkers)
            {
                if (expression.Contains(marker)) return true;
            }
            return false;
        }

        private static void LogShadowDifference(string formulaText, object legacyResult, Exception legacyError, object typedResult, Exception typedError)
        {
            string kind = FormulaShadowCompare.Classify(legacyResult, legacyError, typedResult, typedError);
            if (kind == FormulaShadowCompare.Same) return;

            NLog.LogManager.GetCurrentClassLogger().Warn(
                "FormulaShadow {0}: formula={1} legacy={2} typed={3}",
                kind, formulaText,
                legacyError != null ? "THROWS " + legacyError.Message : FormulaShadowCompare.Show(legacyResult),
                typedError != null ? "THROWS " + typedError.Message : FormulaShadowCompare.Show(typedResult));
        }
    }

    internal static class FormulaShadowCompare
    {
        internal const string Same = "same";
        internal const string Improved = "improved";      // legacy threw, typed answered
        internal const string TypedFailed = "typed-failed"; // typed threw, legacy answered (typed mode would fall back)
        internal const string BothFailed = "both-failed";
        internal const string Different = "different";    // needs a human decision

        internal static string Classify(object legacyResult, Exception legacyError, object typedResult, Exception typedError)
        {
            if (legacyError != null && typedError != null) return BothFailed;
            if (legacyError != null) return Improved;
            if (typedError != null) return TypedFailed;
            return Equivalent(legacyResult, typedResult) ? Same : Different;
        }

        internal static string Show(object value) => value == null ? "null" : value + " (" + value.GetType().Name + ")";

        private static bool Equivalent(object a, object b)
        {
            if (a == null || b == null) return a == null && b == null;
            if (IsNumber(a) && IsNumber(b)) return Math.Abs(Convert.ToDouble(a) - Convert.ToDouble(b)) < 1e-9;
            return a.Equals(b);
        }

        private static bool IsNumber(object v) => v is int || v is long || v is double || v is decimal || v is float || v is short;
    }
}
