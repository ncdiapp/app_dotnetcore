using System;
using System.Globalization;
using APP.Components.Dto;

namespace App.BL
{
    // Maps a field's control type to the .NET type the typed engine passes to a formula,
    // and converts a stored value to it. Blank handling matches the legacy engine (see the plan, section 3).
    internal static class FormulaValueTypes
    {
        // Returns null when the control type is not passed to formulas (Label, JSON, colour, unknown).
        // datetimePath: the legacy date path turned Time into minutes; the regular path kept text.
        internal static Type TypeFor(int controlType, bool datetimePath)
        {
            switch ((EmAppControlType)controlType)
            {
                case EmAppControlType.Numeric:
                    return typeof(double);
                case EmAppControlType.Date:
                case EmAppControlType.DateTimeDetail:
                    return typeof(DateTime); // blank is DateTime.MinValue: it sorts before every real date, as blank text always did
                case EmAppControlType.Time:
                    return datetimePath ? typeof(double) : typeof(string);
                case EmAppControlType.TextBox:
                case EmAppControlType.Memo:
                case EmAppControlType.AutoGeneration:
                case EmAppControlType.JsonObject:
                    return typeof(string);
                case EmAppControlType.DDL:
                case EmAppControlType.RadioButtons:
                case EmAppControlType.Progress:
                case EmAppControlType.Image:
                    return typeof(int?);
                case EmAppControlType.CheckBox:
                    return typeof(bool?);
                default:
                    return null;
            }
        }

        // Throws FormatException when a non-blank value cannot be read as its type; the caller treats that
        // as "typed engine cannot run this formula".
        internal static object Convert(int controlType, object raw, bool datetimePath)
        {
            bool blank = raw == null || string.IsNullOrEmpty(raw.ToString());

            switch ((EmAppControlType)controlType)
            {
                case EmAppControlType.Numeric:
                    return blank ? 0d : ToDouble(raw);

                case EmAppControlType.Date:
                case EmAppControlType.DateTimeDetail:
                    return blank ? DateTime.MinValue : ToDate(raw);

                case EmAppControlType.Time:
                    return datetimePath ? (object)TimeToMinutes(raw, blank) : (blank ? "" : raw.ToString());

                case EmAppControlType.TextBox:
                case EmAppControlType.Memo:
                case EmAppControlType.AutoGeneration:
                case EmAppControlType.JsonObject:
                    return blank ? "" : raw.ToString();

                case EmAppControlType.DDL:
                case EmAppControlType.RadioButtons:
                case EmAppControlType.Progress:
                case EmAppControlType.Image:
                    return ToNullableInt(raw, blank, controlType == (int)EmAppControlType.Image);

                case EmAppControlType.CheckBox:
                    return blank ? (bool?)null : ToBool(raw);

                default:
                    throw new FormatException("Control type " + controlType + " is not passed to typed formulas.");
            }
        }

        private static double ToDouble(object raw)
        {
            if (raw is double d) return d;
            if (raw is IConvertible && !(raw is string) && !(raw is bool))
            {
                return System.Convert.ToDouble(raw, CultureInfo.InvariantCulture);
            }

            string text = raw.ToString().Trim();
            if (double.TryParse(text, NumberStyles.Float, CultureInfo.InvariantCulture, out double invariant)) return invariant;
            if (double.TryParse(text, NumberStyles.Float, CultureInfo.CurrentCulture, out double current)) return current;
            throw new FormatException("'" + text + "' is not a number.");
        }

        private static DateTime ToDate(object raw)
        {
            if (raw is DateTime dt) return dt;

            DateTime? parsed = ControlTypeValueConverter.ConvertValueToDate(raw);
            if (!parsed.HasValue) throw new FormatException("'" + raw + "' is not a date.");
            return parsed.Value;
        }

        private static int? ToNullableInt(object raw, bool blank, bool isImage)
        {
            if (blank) return null;
            if (isImage && raw.ToString() == "-1") return null;

            int? parsed = ControlTypeValueConverter.ConvertValueToInt(raw);
            if (!parsed.HasValue) throw new FormatException("'" + raw + "' is not a whole number.");
            return parsed;
        }

        private static bool ToBool(object raw)
        {
            if (raw is bool b) return b;

            bool? parsed = ControlTypeValueConverter.ConvertValueToBoolean(raw);
            if (!parsed.HasValue) throw new FormatException("'" + raw + "' is not true or false.");
            return parsed.Value;
        }

        private static double TimeToMinutes(object raw, bool blank)
        {
            if (blank) return 0d;

            string[] parts = raw.ToString().Split(':');
            if (parts.Length == 2 && int.TryParse(parts[0], out int hours) && int.TryParse(parts[1], out int minutes))
            {
                return hours * 60 + minutes;
            }
            throw new FormatException("'" + raw + "' is not a time (HH:mm).");
        }
    }
}
