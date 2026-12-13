using System;
using System.Collections.Generic;
using System.Data.SqlClient;
using System.IO;
using System.Linq;

namespace App.BL
{
    public enum SchemaState { Current, Pending, NewerThanApp }

    public class SchemaCheckResult
    {
        public SchemaState State;
        public List<string> Pending = new List<string>();
        public List<string> Unknown = new List<string>();   // applied in the database, not shipped with this program
        public int Applied;

        public string Describe() => State switch
        {
            SchemaState.NewerThanApp => $"The database was upgraded by a newer AppAI version than this program ({string.Join(", ", Unknown.Take(5))}{(Unknown.Count > 5 ? ", ..." : "")} are unknown here). Start the newer version, or restore a backup taken before that upgrade.",
            SchemaState.Pending => $"The database needs {Pending.Count} schema update(s) this program expects ({string.Join(", ", Pending.Take(5))}{(Pending.Count > 5 ? ", ..." : "")}). Run 'appai.ps1 upgrade' (or 'install') to apply them.",
            _ => "The database schema matches this program.",
        };
    }

    /// <summary>
    /// Compares the migration history recorded in the database with the scripts shipped in this program, for the
    /// single-database (self-host) layout. A program older than its database would run against tables it does not know,
    /// and a database older than its program is missing tables it needs; both are refused at startup.
    /// </summary>
    public static class SchemaCompatibilityBL
    {
        public static SchemaCheckResult Check(string masterConnectionString, AppDatabaseMode mode)
        {
            var shippedTenant = ScriptVersions(AppTenantMigrationRunnerBL.GetMigrationsFolder());
            var shippedMaster = ScriptVersions(AppTenantMigrationRunnerBL.GetMasterMigrationsFolder());
            var expected = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (mode == AppDatabaseMode.SingleDatabase) expected.UnionWith(shippedTenant);
            expected.UnionWith(shippedMaster.Where(v => MasterDbBootstrapBL.IsMasterScriptIncluded(mode, v)));
            var shipped = new HashSet<string>(shippedTenant.Concat(shippedMaster), StringComparer.OrdinalIgnoreCase);

            var applied = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            using (var cn = new SqlConnection(masterConnectionString))
            {
                cn.Open();
                using (var cmd = new SqlCommand(
                    "IF OBJECT_ID('dbo._SchemaMigrations','U') IS NULL SELECT CAST(NULL AS NVARCHAR(100)) WHERE 1=0 ELSE SELECT Version FROM dbo._SchemaMigrations", cn))
                using (var rd = cmd.ExecuteReader())
                    while (rd.Read()) applied.Add(rd.GetString(0));
            }

            var result = new SchemaCheckResult { Applied = applied.Count };
            result.Unknown.AddRange(applied.Where(v => !shipped.Contains(v)).OrderBy(v => v));
            result.Pending.AddRange(expected.Where(v => !applied.Contains(v)).OrderBy(v => v));
            result.State = result.Unknown.Count > 0 ? SchemaState.NewerThanApp
                         : result.Pending.Count > 0 ? SchemaState.Pending
                         : SchemaState.Current;
            return result;
        }

        private static List<string> ScriptVersions(string folder) =>
            Directory.Exists(folder)
                ? Directory.GetFiles(folder, "*.sql").Select(Path.GetFileNameWithoutExtension).ToList()
                : new List<string>();
    }
}
