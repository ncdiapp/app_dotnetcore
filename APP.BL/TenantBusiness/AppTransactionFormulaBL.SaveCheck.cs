using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using APP.Components.Dto;
using APP.Components.EntityDto;

namespace App.BL
{
    // Save-time check: parses a formula once with sample values of the right types so a formula that can never
    // evaluate (wrong operator for the field types, unknown function, unknown field) is reported when it is saved,
    // not silently ignored at runtime.
    public static partial class AppTransactionFormulaBL
    {
        /// <summary>
        /// Returns null when the formula can be evaluated or cannot be checked; otherwise the reason it cannot.
        /// Never throws. DateDiff, Encrypt and Decrypt formulas and non-expression formula types are not checked.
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

            try
            {
                Dictionary<int, object> sampleValues = BuildSampleFieldValues(dictAllTransactionField);

                if (isBoolean)
                {
                    return CheckTypedParses(dictAllTransactionField, expression, sampleValues, false);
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
                return null; // a JSON template, not an expression
            }

            bool datetimePath = formula.IsContainDateConst
                || leftSideField.ControlType == (int)EmAppControlType.Date
                || leftSideField.ControlType == (int)EmAppControlType.DateTimeDetail
                || leftSideField.ControlType == (int)EmAppControlType.Time;

            return CheckTypedParses(dictAllTransactionField, formula.RightSideExpression, sampleValues, datetimePath);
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
                case (int)EmAppControlType.JsonObject:
                    return "{}";
                default:
                    return "a";
            }
        }
    }
}
