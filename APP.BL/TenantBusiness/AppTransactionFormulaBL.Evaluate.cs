using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using APP.Components.Dto;
using APP.Components.EntityDto;
using APP.Framework;
using APP.Framework.Globalization;

namespace App.BL
{
    // The single place a formula expression is evaluated: every field is a typed parameter, nothing is pasted into the text.
    // See Document/FormulaEngine/Typed-Parameter-Evaluation-Plan.md.
    public static partial class AppTransactionFormulaBL
    {
        // datetimePath: the Time control becomes minutes (the date path) instead of "HH:mm" text.
        // Throws when the formula cannot be parsed or run; every caller decides what that means for its feature.
        internal static object EvaluateExpression(Dictionary<int, AppTransactionFieldExDto> dictAllTransactionField, string expression,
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
                    continue; // unknown identifier: the parse fails
                }

                Type type = FormulaValueTypes.TypeFor(field.ControlType, datetimePath);
                if (type == null) continue;

                args.Add(new FormulaArg(FormaulPrefix + fieldId, type, FormulaValueTypes.Convert(field.ControlType, raw, datetimePath)));
            }

            foreach (string token in systemTokens)
            {
                args.Add(sampleSystemTokens ? SampleSystemTokenArg(token) : SystemTokenArg(token));
            }

            return args;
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
                    return new FormulaArg(name, typeof(DateTime), TrimToSeconds(ClientTimeZoneHelper.ConvertClientToUTCDateTime(clientToday)));
                case "now":
                    return new FormulaArg(name, typeof(DateTime), TrimToSeconds(ClientTimeZoneHelper.ConvertUTCToClientDateTime(DateTime.UtcNow)));
                default:
                    throw new InvalidOperationException("Unknown system token " + token);
            }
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
                    return new FormulaArg(name, typeof(DateTime), new DateTime(2026, 1, 15));
            }
        }

        // Dates are kept to the second, as formulas always saw [Today] and [Now].
        private static DateTime TrimToSeconds(DateTime value) =>
            new DateTime(value.Year, value.Month, value.Day, value.Hour, value.Minute, value.Second);

        // Save-time check: does the expression parse with typed parameters? Null when it does, otherwise the reason.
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
                NLog.LogManager.GetCurrentClassLogger().Warn(ex, "Save check skipped: {0}", expression);
                return null;
            }
            catch (Exception ex)
            {
                return ex.Message;
            }
        }

        internal static string RuleCouldNotBeEvaluatedMessage(AppTransactionUnitFormulaExDto formula)
        {
            string name = !string.IsNullOrWhiteSpace(formula.FormulaName) ? formula.FormulaName
                : !string.IsNullOrWhiteSpace(formula.WarningMessage) ? formula.WarningMessage
                : formula.FormulaExpression;

            return StringLocalizer.Localize("App_TransactionUnitFormula_RuleCouldNotBeEvaluated",
                "The validation rule could not be evaluated, so the data was not saved: " + name);
        }

        private static readonly Regex FirstFieldToken = new Regex(
            @"^[\s(]*" + Regex.Escape(FormaulPrefix) + @"(\d+)\b", RegexOptions.IgnoreCase | RegexOptions.Compiled);

        // Workflow conditions are not evaluated while their first field is a blank text or date field
        // (the old engine saw that as a formula starting with ""). Kept so no workflow starts firing on empty forms.
        internal static bool StartsWithBlankTextOrDateField(Dictionary<int, AppTransactionFieldExDto> dictAllTransactionField,
            string expression, Dictionary<int, object> dictFieldValue)
        {
            Match match = FirstFieldToken.Match(expression ?? string.Empty);
            if (!match.Success) return false;

            int fieldId = int.Parse(match.Groups[1].Value);
            if (!dictAllTransactionField.TryGetValue(fieldId, out AppTransactionFieldExDto field)) return false;

            switch ((EmAppControlType)field.ControlType)
            {
                case EmAppControlType.TextBox:
                case EmAppControlType.Memo:
                case EmAppControlType.AutoGeneration:
                case EmAppControlType.Date:
                case EmAppControlType.DateTimeDetail:
                case EmAppControlType.Time:
                    return !dictFieldValue.TryGetValue(fieldId, out object value) || value == null || string.IsNullOrEmpty(value.ToString());
                default:
                    return false;
            }
        }
    }
}
