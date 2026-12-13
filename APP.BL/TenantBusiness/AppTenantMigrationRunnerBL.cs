using System;
using System.Collections.Generic;
using System.Data.SqlClient;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
#if NETFRAMEWORK
using System.Web;
#endif
using App.BL;

namespace App.BL
{
    // Applies versioned SQL migration scripts from the Migrations/ folder to a target DB.
    // Scripts must be named VNN__Description.sql (e.g. V001__InitialSchema.sql) and are applied
    // in lexicographic order.  Applied versions are tracked in _SchemaMigrations so the runner
    // is idempotent — safe to call on every deployment.
    public static class AppTenantMigrationRunnerBL
    {
        private const string CreateTrackingTable = @"
            IF OBJECT_ID('dbo._SchemaMigrations', 'U') IS NULL
            CREATE TABLE dbo._SchemaMigrations (
                Id        INT IDENTITY(1,1) PRIMARY KEY,
                Version   NVARCHAR(100) NOT NULL UNIQUE,
                Script    NVARCHAR(500) NOT NULL,
                AppliedAt DATETIME2    NOT NULL DEFAULT GETUTCDATE()
            );";

        // Run pending migrations against a single tenant connection string.
        // Returns count of newly applied scripts.
        public static int RunPendingMigrations(string tenantConnStr)
            => RunPendingMigrations(tenantConnStr, GetMigrationsFolder(), null);

        // Same runner for any folder of scripts (e.g. MasterMigrations/). `include` optionally filters
        // scripts by version (file name without extension); null means all.
        public static int RunPendingMigrations(string connStr, string folder, Func<string, bool> include)
        {
            if (string.IsNullOrWhiteSpace(connStr))
                return 0;

            if (string.IsNullOrWhiteSpace(folder) || !Directory.Exists(folder))
                return 0;

            var scripts = Directory.GetFiles(folder, "*.sql")
                                   .Where(p => include == null || include(Path.GetFileNameWithoutExtension(p)))
                                   .OrderBy(Path.GetFileName)
                                   .ToList();
            if (scripts.Count == 0)
                return 0;

            int applied = 0;

            using (var conn = new SqlConnection(connStr))
            {
                conn.Open();

                // Ensure tracking table exists
                ExecuteBatch(CreateTrackingTable, conn);

                foreach (var scriptPath in scripts)
                {
                    string version = Path.GetFileNameWithoutExtension(scriptPath);

                    // Skip already-applied versions
                    using (var check = new SqlCommand(
                        "SELECT COUNT(1) FROM dbo._SchemaMigrations WHERE Version = @v", conn))
                    {
                        check.Parameters.AddWithValue("@v", version);
                        if ((int)check.ExecuteScalar() > 0) continue;
                    }

                    try
                    {
                        string sql = File.ReadAllText(scriptPath);
                        foreach (var batch in SplitOnGo(sql))
                            ExecuteBatch(batch, conn);
                    }
                    catch (Exception ex)
                    {
                        throw new InvalidOperationException(
                            $"Migration '{version}' failed: {ex.Message}", ex);
                    }

                    // Record the applied version
                    using (var record = new SqlCommand(
                        "INSERT INTO dbo._SchemaMigrations (Version, Script) VALUES (@v, @s)", conn))
                    {
                        record.Parameters.AddWithValue("@v", version);
                        record.Parameters.AddWithValue("@s", Path.GetFileName(scriptPath));
                        record.ExecuteNonQuery();
                    }

                    applied++;
                }
            }

            return applied;
        }

        // Records versions as applied without running them (an existing install adopting the master baseline).
        public static void MarkVersionsApplied(string connStr, IEnumerable<string> versions)
        {
            using (var conn = new SqlConnection(connStr))
            {
                conn.Open();
                ExecuteBatch(CreateTrackingTable, conn);
                foreach (var version in versions)
                {
                    using (var cmd = new SqlCommand(
                        @"IF NOT EXISTS (SELECT 1 FROM dbo._SchemaMigrations WHERE Version = @v)
                          INSERT INTO dbo._SchemaMigrations (Version, Script) VALUES (@v, @s)", conn))
                    {
                        cmd.Parameters.AddWithValue("@v", version);
                        cmd.Parameters.AddWithValue("@s", version + ".sql");
                        cmd.ExecuteNonQuery();
                    }
                }
            }
        }

        public static string GetMasterMigrationsFolder()
            => Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "MasterMigrations");

        // Run pending migrations against every company-master tenant DB (IsCompanyMasterDb).
        // Satellite data sources (ERP / DataWS / PLM / …) are skipped — AppAI schema scripts
        // only belong on the tenant master database.
        // Returns a map of DataSourceName → "N" scripts applied, or "ERROR: …".
        public static Dictionary<string, string> RunMigrationsOnAllTenants()
        {
            var results = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var tenants = AppDataSourceRegisterBL.RetrieveAllAppDataSourceRegisterEntity();

            foreach (var tenant in tenants)
            {
                if (tenant.IsCompanyMasterDb != true)
                    continue;

                string key = tenant.DataSourceName ?? tenant.DataSourceId.ToString();
                if (string.IsNullOrEmpty(tenant.ConnectionString))
                {
                    results[key] = "0";
                    continue;
                }

                try
                {
                    string plain = AppConnectionStringEncryptionBL.Decrypt(tenant.ConnectionString);
                    results[key] = RunPendingMigrations(plain).ToString();
                }
                catch (Exception ex)
                {
                    NLog.LogManager.GetCurrentClassLogger().Error(ex, "Migration failed for tenant {0}", key);
                    results[key] = "ERROR: " + ex.Message;
                }
            }

            return results;
        }

        // Script versions on disk that this tenant DB has not applied yet (all of them if it has no tracking table).
        public static List<string> GetPendingVersions(string tenantConnStr)
        {
            var pending = new List<string>();
            string folder = GetMigrationsFolder();
            if (string.IsNullOrWhiteSpace(tenantConnStr) || !Directory.Exists(folder)) return pending;

            var onDisk = Directory.GetFiles(folder, "*.sql").Select(Path.GetFileNameWithoutExtension).OrderBy(v => v).ToList();
            var applied = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

            using (var conn = new SqlConnection(tenantConnStr))
            {
                conn.Open();
                using (var cmd = new SqlCommand(
                    "IF OBJECT_ID('dbo._SchemaMigrations','U') IS NULL SELECT CAST(NULL AS NVARCHAR(200)) WHERE 1=0 ELSE SELECT Version FROM dbo._SchemaMigrations", conn))
                using (var reader = cmd.ExecuteReader())
                    while (reader.Read()) applied.Add(reader.GetString(0));
            }

            pending.AddRange(onDisk.Where(v => !applied.Contains(v)));
            return pending;
        }

        // DataSourceName -> number of pending scripts (-1 = could not be checked; the reason is logged).
        // Only company-master tenant DBs are checked; satellite data sources are ignored.
        public static Dictionary<string, int> GetPendingCountsForAllTenants()
        {
            var results = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            foreach (var tenant in AppDataSourceRegisterBL.RetrieveAllAppDataSourceRegisterEntity())
            {
                if (tenant.IsCompanyMasterDb != true)
                    continue;

                string key = tenant.DataSourceName ?? tenant.DataSourceId.ToString();
                if (string.IsNullOrEmpty(tenant.ConnectionString)) { results[key] = 0; continue; }
                try
                {
                    results[key] = GetPendingVersions(AppConnectionStringEncryptionBL.Decrypt(tenant.ConnectionString)).Count;
                }
                catch (Exception ex)
                {
                    NLog.LogManager.GetCurrentClassLogger().Error(ex, "Could not check pending migrations for tenant {0}", key);
                    results[key] = -1;
                }
            }
            return results;
        }

        // Two scripts sharing a number (V036__a / V036__b) only work because versions are tracked by full file name.
        // Returns the numbers used more than once, with the files that use them.
        public static List<string> FindDuplicateVersionNumbers()
        {
            string folder = GetMigrationsFolder();
            if (!Directory.Exists(folder)) return new List<string>();
            return Directory.GetFiles(folder, "*.sql").Select(Path.GetFileNameWithoutExtension)
                .Select(n => new { Name = n, Number = System.Text.RegularExpressions.Regex.Match(n, @"^V(\d+)").Groups[1].Value })
                .Where(x => x.Number.Length > 0)
                .GroupBy(x => int.Parse(x.Number))
                .Where(g => g.Count() > 1)
                .OrderBy(g => g.Key)
                .Select(g => $"V{g.Key:000}: {string.Join(", ", g.Select(x => x.Name))}")
                .ToList();
        }

        public static string GetMigrationsFolder()
        {
#if NETFRAMEWORK
            // TODO-PHASE4: Replace with IHttpContextAccessor
            if (HttpContext.Current != null)
                return HttpContext.Current.Server.MapPath("~/Migrations");
#endif
            return Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "Migrations");
        }

        private static IEnumerable<string> SplitOnGo(string sql)
        {
            return Regex.Split(sql, @"^\s*GO\s*$",
                RegexOptions.Multiline | RegexOptions.IgnoreCase);
        }

        private static void ExecuteBatch(string batch, SqlConnection conn)
        {
            if (string.IsNullOrWhiteSpace(batch)) return;
            using (var cmd = new SqlCommand(batch, conn) { CommandTimeout = 300 })
                cmd.ExecuteNonQuery();
        }
    }
}
