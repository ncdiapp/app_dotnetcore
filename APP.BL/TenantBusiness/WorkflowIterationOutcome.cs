using System;
using APP.Framework.Validation;

namespace App.BL
{
    internal static class WorkflowIterationOutcome
    {
        internal static void Record(string keyName, string key, ValidationResult result, Action<string, string> write)
        {
            bool success = result != null && !result.HasErrors;
            write(success ? ValidationItemType.Message.ToString() : ValidationItemType.Error.ToString(),
                (string.IsNullOrWhiteSpace(keyName) ? "LoopKey" : keyName) + "=" + key
                + "; Result=" + (success ? "Succeeded" : "Failed")
                + (success ? "" : "; See command error details."));
        }
    }
}
