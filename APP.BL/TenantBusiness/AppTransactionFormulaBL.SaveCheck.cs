using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using APP.Components.Dto;
using APP.Components.EntityDto;

namespace App.BL
{
    // Save-time check: evaluates a formula once with sample values so a formula that can never
    // evaluate (wrong operator for the field types, unknown function) is reported when it is saved,
    // not silently ignored at runtime.
    public static partial class AppTransactionFormulaBL
    {
        /// <summary>
        /// Returns null when the formula can be evaluated or cannot be checked; otherwise the reason it cannot.
        /// Never throws. Formulas that use system tokens, JSON helpers, SQL or encryption are not checked.
        /// </summary>
        public static string CheckFormulaCanEvaluate(Dictionary<int, AppTransactionFieldExDto> dictAllTransactionField,
            int? operationType, int? functionType, string formulaExpression)
        {
            if (string.IsNullOrWhiteSpace(formulaExpression) || !operationType.HasValue || dictAllTransactionField == null)
            {
                return null;
            }

            bool isAssignment = operationType.Value == (int)EmAppFormularType.Assignment;
            bool isBoolean = operationType.Value == (int)EmAppFormularType.BooleanExpressionWarning
                || operationType.Value == (int)EmAppFormularType.BooleanExpressionError
                || operationType.Value == (int)EmAppFormularType.BooleanExpressionDeleteRow;
            if (!isAssignment && !isBoolean)
            {
                return null;
            }

            if (functionType.HasValue && (functionType.Value == (int)EmAppFormularFunctionType.DateDiff
                || functionType.Value == (int)EmAppFormularFunctionType.Encrypt
                || functionType.Value == (int)EmAppFormularFunctionType.Decrypt))
            {
                return null;
            }

            string expression = Regex.Replace(formulaExpression, "\n", " ");
            if (expression.Contains(GetJsonNodeValueByPathFunction) || expression.Contains(FindOneItemFromJsonArrayFunction)
                || expression.Contains(GetOneItemFromJsonArrayByIndexFunction))
            {
                return null;
            }

            try
            {
                Dictionary<int, object> sampleValues = BuildSampleFieldValues(dictAllTransactionField);

                if (isBoolean)
                {
                    return ParseErrorForCurrentEngine(dictAllTransactionField, sampleValues, expression, false,
                        RightSideAssignmentEXpressWithRealValue(dictAllTransactionField, expression, sampleValues));
                }

                foreach (string line in expression.Split(FormulaLineEnd.ToArray()))
                {
                    if (string.IsNullOrWhiteSpace(line)) continue;

                    string error = CheckOneAssignmentLine(dictAllTransactionField, sampleValues, functionType, line);
                    if (error != null) return error;
                }
            }
            catch (Exception ex)
            {
                // A bug in the checker must never block saving a formula.
                NLog.LogManager.GetCurrentClassLogger().Error(ex, "Formula save check failed: {0}", formulaExpression);
            }

            return null;
        }

        private static string CheckOneAssignmentLine(Dictionary<int, AppTransactionFieldExDto> dictAllTransactionField,
            Dictionary<int, object> sampleValues, int? functionType, string line)
        {
            var formula = new AppTransactionUnitFormulaExDto
            {
                OperationType = (int)EmAppFormularType.Assignment,
                FunctionType = functionType,
                FormulaExpression = line
            };

            if (!formula.IsAssignment || !dictAllTransactionField.TryGetValue(formula.AssignmentLeftSideFieldId, out AppTransactionFieldExDto leftSideField))
            {
                return null;
            }

            if (leftSideField.ControlType == (int)EmAppControlType.JsonObject)
            {
                return null;
            }

            bool useDatetimePath = formula.IsContainDateConst
                || leftSideField.ControlType == (int)EmAppControlType.Date
                || leftSideField.ControlType == (int)EmAppControlType.DateTimeDetail
                || leftSideField.ControlType == (int)EmAppControlType.Time;

            string rightSide = useDatetimePath
                ? RightSideDatetimeAssignmentEXpressWithRealValue(dictAllTransactionField, formula.RightSideExpression, sampleValues)
                : RightSideAssignmentEXpressWithRealValue(dictAllTransactionField, formula.RightSideExpression, sampleValues);

            return ParseErrorForCurrentEngine(dictAllTransactionField, sampleValues, formula.RightSideExpression, useDatetimePath, rightSide);
        }

        // Legacy and Shadow: the formula must parse as legacy text. Typed: the engine falls back to legacy at runtime,
        // so a formula is reported only when it parses in neither engine. Date math such as (end - start).Value.Days
        // is valid typed but never parsed as legacy text, so it is no longer flagged.
        private static string ParseErrorForCurrentEngine(Dictionary<int, AppTransactionFieldExDto> dictAllTransactionField,
            Dictionary<int, object> sampleValues, string expression, bool datetimePath, string legacyText)
        {
            string legacyError = TryParseExpression(legacyText);
            if (legacyError == null || FormulaEngineMode.Current != FormulaEngineModeKind.Typed)
            {
                return legacyError;
            }

            return CheckTypedParses(dictAllTransactionField, expression, sampleValues, datetimePath);
        }

        private static string TryParseExpression(string expression)
        {
            // A leftover [token] is a system token (CurrentUserID, Today...) filled in only at runtime.
            if (string.IsNullOrWhiteSpace(expression) || expression.Contains("["))
            {
                return null;
            }

            try
            {
                TargetInterpreter.Parse(expression);
                return null;
            }
            catch (Exception ex)
            {
                return ex.Message;
            }
        }

        private static Dictionary<int, object> BuildSampleFieldValues(Dictionary<int, AppTransactionFieldExDto> dictAllTransactionField)
        {
            var sample = new Dictionary<int, object>();
            foreach (var pair in dictAllTransactionField)
            {
                sample[pair.Key] = SampleValueFor(pair.Value.ControlType);
            }
            return sample;
        }

        private static object SampleValueFor(int controlType)
        {
            switch (controlType)
            {
                case (int)EmAppControlType.Numeric:
                    return 1;
                case (int)EmAppControlType.Date:
                case (int)EmAppControlType.DateTimeDetail:
                    return "2026-01-15";
                case (int)EmAppControlType.Time:
                    return "01:30";
                case (int)EmAppControlType.DDL:
                case (int)EmAppControlType.RadioButtons:
                case (int)EmAppControlType.Progress:
                case (int)EmAppControlType.Image:
                    return 1;
                case (int)EmAppControlType.CheckBox:
                    return true;
                default:
                    return "a";
            }
        }
    }
}
