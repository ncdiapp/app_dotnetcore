using System;

namespace App.BL
{
    // Legacy: paste values into the expression text (today's behavior).
    // Shadow: run both engines, return the legacy result, log any difference.
    // Typed: evaluate with typed parameters; a formula the typed engine cannot run falls back to legacy.
    public enum FormulaEngineModeKind { Legacy = 0, Shadow = 1, Typed = 2 }

    // Process-wide switch. The web host sets it from "FormulaEngine:Mode" at startup; Legacy is the default.
    public static class FormulaEngineMode
    {
        private static int _current = (int)FormulaEngineModeKind.Legacy;

        public static FormulaEngineModeKind Current
        {
            get => (FormulaEngineModeKind)System.Threading.Volatile.Read(ref _current);
            set => System.Threading.Volatile.Write(ref _current, (int)value);
        }

        // Unknown or blank text keeps Legacy so a typo can never switch engines by accident.
        public static void Configure(string value)
        {
            if (!string.IsNullOrWhiteSpace(value) && Enum.TryParse(value.Trim(), true, out FormulaEngineModeKind parsed))
            {
                Current = parsed;
                return;
            }

            if (!string.IsNullOrWhiteSpace(value))
            {
                NLog.LogManager.GetCurrentClassLogger().Warn("FormulaEngine:Mode '{0}' is not Legacy, Shadow or Typed; using Legacy.", value);
            }
            Current = FormulaEngineModeKind.Legacy;
        }
    }
}
