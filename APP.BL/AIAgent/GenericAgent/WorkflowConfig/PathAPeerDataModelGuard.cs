using System;
using App.BL;

namespace App.BL.AIAgent.GenericAgent.WorkflowConfig
{
    /// <summary>
    /// Path A peer Form must be a business destination Data Model (e.g. Material Product).
    /// EntityInfo_dbo_* List/Edit scaffolds from create_transaction_from_table are browse wrappers only.
    /// </summary>
    public static class PathAPeerDataModelGuard
    {
        public static bool IsEntityInfoScaffoldName(string transactionName)
        {
            if (string.IsNullOrWhiteSpace(transactionName)) return false;
            var n = transactionName.Trim();
            return n.StartsWith("EntityInfo_", StringComparison.OrdinalIgnoreCase)
                   || n.IndexOf("EntityInfo_dbo_", StringComparison.OrdinalIgnoreCase) >= 0;
        }

        public static bool TryGetName(int transactionId, out string name)
        {
            name = null;
            if (transactionId <= 0) return false;
            try
            {
                var tx = AppTransactionBL.GetHierarchyTranscationFromDatabase(transactionId, null);
                name = tx?.TransactionName;
                return !string.IsNullOrWhiteSpace(name);
            }
            catch
            {
                return false;
            }
        }

        public static bool IsEntityInfoScaffoldTransaction(int transactionId, out string name)
        {
            name = null;
            if (!TryGetName(transactionId, out name)) return false;
            return IsEntityInfoScaffoldName(name);
        }

        public static string RefusePeerMessage(int transactionId, string name, string action)
        {
            var label = string.IsNullOrWhiteSpace(name) ? ("Transaction " + transactionId) : ("'" + name.Trim() + "'");
            return
                "PEER_DM_ENTITYINFO_STUB: " + action + " on " + label +
                " is forbidden for Path A. EntityInfo_* List/Edit from create_transaction_from_table (+ create_list_edit_form) " +
                "are table scaffolds for browse/nav only — not the Loop child Form. " +
                "Use propose_schema (FULL API response) / create_hierarchy_from_tables / an existing business Data Model " +
                "(e.g. Material Product), put Call API 59 + Data Transfer + Save there, then attach_external that Composition.";
        }
    }
}
