using System;
using APP.Components.Dto;
using Newtonsoft.Json.Linq;

namespace App.BL
{
    // Functions a formula can call besides the ones in EvaluatorHelpers. They receive typed values, so a JSON field
    // is an ordinary string argument (the old engine rewrote the formula text to get the same effect).
    internal static class FormulaFunctions
    {
        // Typed numbers cannot tell a blank from 0 (a blank number is 0), so "has a value" means non-zero.
        internal static bool IsNumericHasValue(object value)
        {
            if (value == null) return false;
            if (value is double d) return d != 0;
            if (value is IConvertible && !(value is string) && !(value is bool)) return Convert.ToDouble(value) != 0;
            return double.TryParse(value.ToString(), out double parsed) && parsed != 0;
        }

        internal static string GetJsonNodeValueByPath(string json, string nodePath)
        {
            if (string.IsNullOrWhiteSpace(json) || string.IsNullOrWhiteSpace(nodePath)) return "";

            try
            {
                var jObj = JObject.Parse(json.Trim().Trim('"'));
                string path = nodePath.Trim().Trim('"');
                if (path.StartsWith(".")) path = path.Substring(1);

                return ControlTypeValueConverter.ConvertValueToStringWithDefaultEmptyString(jObj.SelectToken(path));
            }
            catch (Exception ex)
            {
                NLog.LogManager.GetCurrentClassLogger().Error(ex, "GetJsonNodeValueByPath failed: path={0}", nodePath);
                return "";
            }
        }

        // The last array item whose property at propPath equals the given text wins, as before.
        internal static string FindOneItemFromJsonArray(string json, string propPath, string needToFindPropValue)
        {
            if (string.IsNullOrWhiteSpace(json) || string.IsNullOrWhiteSpace(propPath)) return "";

            try
            {
                string wanted = (needToFindPropValue ?? "").Trim().Trim('"');
                string path = propPath.Trim().Trim('"');
                string found = "";

                if (JToken.Parse(json.Trim().Trim('"')) is JArray array)
                {
                    foreach (JToken item in array)
                    {
                        string key = ControlTypeValueConverter.ConvertValueToStringWithDefaultEmptyString(item.SelectToken(path));
                        if (key == wanted) found = item.ToString();
                    }
                }
                return found;
            }
            catch (Exception ex)
            {
                NLog.LogManager.GetCurrentClassLogger().Error(ex, "FindOneItemFromJsonArray failed: path={0}", propPath);
                return "";
            }
        }

        internal static string GetOneItemFromJsonArrayByIndex(string json, object index)
        {
            int? position = ControlTypeValueConverter.ConvertValueToInt(index);
            if (string.IsNullOrWhiteSpace(json) || !position.HasValue || position.Value < 0) return "";

            try
            {
                if (JToken.Parse(json.Trim().Trim('"')) is JArray array && array.Count >= position.Value + 1)
                {
                    return array[position.Value].ToString();
                }
                return "";
            }
            catch (Exception ex)
            {
                NLog.LogManager.GetCurrentClassLogger().Error(ex, "GetOneItemFromJsonArrayByIndex failed: index={0}", index);
                return "";
            }
        }
    }
}
