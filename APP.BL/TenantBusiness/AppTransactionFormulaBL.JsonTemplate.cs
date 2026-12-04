using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;
using APP.Components.Dto;
using APP.Components.EntityDto;
using APP.Framework;

namespace App.BL
{
    // An assignment whose target is a JSON field is not a calculation: the formula text is a JSON template and the
    // result is that text with each field token replaced by the field's value. This is templating, not expression
    // evaluation, so it does not go through the typed evaluator.
    public static partial class AppTransactionFormulaBL
    {
        internal static string FillJsonObjectTemplate(Dictionary<int, AppTransactionFieldExDto> dictAllTransactionField, string template,
            Dictionary<int, object> dictFieldValue)
        {
            string text = template ?? string.Empty;

            foreach (var pair in dictFieldValue)
            {
                if (!dictAllTransactionField.TryGetValue(pair.Key, out AppTransactionFieldExDto field)) continue;
                if (field.ControlType == (int)EmAppControlType.Label || field.ControlType == (int)EmAppControlType.RGBColorDisplay) continue;

                string token = FormaulPrefix + field.Id;
                if (!Regex.IsMatch(text, @"\b" + Regex.Escape(token) + @"\b", RegexOptions.IgnoreCase)) continue;

                text = Regex.Replace(text, @"\b" + Regex.Escape(token) + @"\b", _ => TemplateText(pair.Value, field.ControlType), RegexOptions.IgnoreCase);
            }

            text = ReplaceSystemToken(text, "CurrentUserID", () => ControlTypeValueConverter.ConvertValueToInt(ServerContext.Instance.CurrentUid)?.ToString() ?? "");
            text = ReplaceSystemToken(text, "CurrentPartnerID", () => ServerContext.Instance.CurrnetClientIdentity.CurrentPartnerId?.ToString() ?? "");
            text = ReplaceSystemToken(text, "CurrentUserIPAddress", () => "\"" + GetClientIpAddress() + "\"");
            return text;
        }

        private static string ReplaceSystemToken(string text, string name, Func<string> value)
        {
            string token = "[" + name + "]";
            return text.IndexOf(token, StringComparison.OrdinalIgnoreCase) == -1
                ? text
                : Regex.Replace(text, Regex.Escape(token), _ => value(), RegexOptions.IgnoreCase);
        }

        private static string TemplateText(object value, int controlType)
        {
            bool blank = value == null || string.IsNullOrEmpty(value.ToString());
            string text = value == null ? string.Empty : value.ToString();

            switch ((EmAppControlType)controlType)
            {
                case EmAppControlType.TextBox:
                case EmAppControlType.Memo:
                case EmAppControlType.AutoGeneration:
                case EmAppControlType.Date:
                case EmAppControlType.DateTimeDetail:
                case EmAppControlType.Time:
                    return blank ? "\"\"" : "\"" + text.Replace("\"", "\\\"") + "\"";
                case EmAppControlType.Numeric:
                    return blank ? "0" : text;
                case EmAppControlType.DDL:
                case EmAppControlType.RadioButtons:
                case EmAppControlType.Progress:
                    return blank ? "null" : text;
                case EmAppControlType.Image:
                    return blank || text == "-1" ? "null" : text;
                case EmAppControlType.CheckBox:
                    return blank ? "\"\"" : text.ToLowerInvariant();
                default:
                    return text;
            }
        }
    }
}
