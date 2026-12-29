using System;
using System.Linq;
using APP.Framework.Validation;

namespace App.BL
{
    internal static class WorkflowIterationOutcome
    {
        internal static void Record(string keyName, string key, ValidationResult result, Action<string, string> write)
        {
            bool success = result != null && !result.HasErrors;
            var details = result == null ? "Child execution returned no result."
                : string.Join(" | ", result.Items.Where(i => i.ItemType == ValidationItemType.Error)
                    .Select(i => i.Message).Where(m => !string.IsNullOrWhiteSpace(m)).Distinct());
            write(success ? ValidationItemType.Message.ToString() : ValidationItemType.Error.ToString(),
                (string.IsNullOrWhiteSpace(keyName) ? "LoopKey" : keyName) + "=" + key
                + "; Result=" + (success ? "Succeeded" : "Failed")
                + (success ? "" : "; Error=" + (string.IsNullOrWhiteSpace(details) ? "See command error details." : details)));
        }
    }
}
