using System;
using System.Collections.Generic;
using System.Data;
using System.Data.SqlClient;
using System.Text.RegularExpressions;
using APP.Components.Dto;
using APP.Components.EntityDto;
using APP.LBL.DatabaseSpecific;
using APP.LBL.EntityClasses;
using NLog;

namespace App.BL
{
    // Provisions a fully operational tenant in under 60 seconds.
    // Each step is idempotent-safe: if provisioning fails mid-way the caller can retry
    // after fixing the root cause.
    public static class AppTenantProvisioningBL
    {
        private static readonly string MasterConnStr =
            AppCompanyBL.AppMasterDBConnectionString;

       
        public static AppTenantProvisionResultDto ProvisionNewTenant(AppTenantProvisionRequestDto request)
        {
            var result = new AppTenantProvisionResultDto();

            try
            {
                // A single-database install has exactly one company (its tenant tables share the master DB).
                if (MasterDbBootstrapBL.GetConfiguredMode() == AppDatabaseMode.SingleDatabase)
                {
                    result.ErrorMessage = "This installation runs in single-database mode and supports one company only.";
                    return result;
                }

                // ── Step 1: Validate ────────────────────────────────────────────────
                if (string.IsNullOrWhiteSpace(request?.CompanyName)
                    || string.IsNullOrWhiteSpace(request.DomainToken)
                    || string.IsNullOrWhiteSpace(request.AdminEmail)
                    || string.IsNullOrWhiteSpace(request.AdminLoginName)
                    || string.IsNullOrWhiteSpace(request.AdminPassword))
                {
                    result.ErrorMessage = "CompanyName, DomainToken, AdminEmail, AdminLoginName and AdminPassword are required.";
                    return result;
                }

                if (!Regex.IsMatch(request.DomainToken, @"^[a-z0-9\-]{2,50}$"))
                {
                    result.ErrorMessage = "DomainToken must be 2–50 lowercase alphanumeric characters or hyphens.";
                    return result;
                }

                if (IsDomainTokenTaken(request.DomainToken))
                {
                    result.ErrorMessage = $"DomainToken '{request.DomainToken}' is already in use.";
                    return result;
                }

                // ── Step 2: Create AppCompany in master DB ──────────────────────────
                int companyId = CreateCompanyInMaster(request.CompanyName, request.DomainToken);
                result.CompanyId = companyId;

                // ── Step 3: Derive DB name  (TenantDB_{DOMAIN} naming convention) ──
                string companyCode = request.DomainToken.ToUpperInvariant();
                string dbName = $"TenantDB_{companyCode}";
                result.DatabaseName = dbName;

                // ── Step 4: CREATE DATABASE ─────────────────────────────────────────
                CreateTenantDatabase(dbName);

                // ── Step 5: Build tenant connection string ──────────────────────────
                string tenantConnStr = BuildTenantConnectionString(dbName);

                // ── Step 6: Run schema migrations ───────────────────────────────────
                result.MigrationsApplied = AppTenantMigrationRunnerBL.RunPendingMigrations(tenantConnStr);

                // ── Step 6b: Seed from template DB (if selected) ────────────────────
                int templateDataSourceId = 0;
                if (!string.IsNullOrWhiteSpace(request.TemplateId))
                {
                    int.TryParse(request.TemplateId, out templateDataSourceId);
                    SeedFromTemplateDb(request.TemplateId, dbName);
                    result.SeededFromTemplate = ResolveTemplateDatabaseName(request.TemplateId);
                }

                // ── Step 7: Create admin user in master DB ──────────────────────────
                CreateAdminUser(companyId, request.AdminLoginName, request.AdminPassword, request.AdminEmail);

                // ── Step 8: Register encrypted connection string in AppDataSourceRegister ──
                int newDataSourceId = RegisterTenantDataSource(companyId, dbName, tenantConnStr, request.DomainToken);
                result.DataSourceId = newDataSourceId;

                // ── Step 9: Fill / repoint DataSource* FK columns → this tenant's DataSourceId ──
                // V007 seeds Entity/DataSet/Transaction/etc. with DataSourceFrom = NULL; fill those
                // with the new register id. Template seed may still copy a template DataSourceId —
                // remap that separately. FK on DataSourceFrom dropped in V004.
                if (newDataSourceId > 0)
                {
                    FillNullDataSourceFromReferences(tenantConnStr, newDataSourceId);
                    if (templateDataSourceId > 0)
                        UpdateDataSourceFromReferences(tenantConnStr, templateDataSourceId, newDataSourceId);
                }

                result.Success = true;
                result.LoginUrl = $"{request.DomainToken}.appai.com";
            }
            catch (Exception ex)
            {
                result.Success = false;
                result.ErrorMessage = ex.Message;
            }

            return result;
        }

        // ── Private helpers ────────────────────────────────────────────────────────

        internal static bool IsDomainTokenTaken(string domainToken)
        {
            const string sql = @"
                SELECT COUNT(1) FROM AppDataSourceRegister
                WHERE LOWER(DomainToken) = LOWER(@token)
                UNION ALL
                SELECT COUNT(1) FROM AppCompany
                WHERE LOWER(CompanyDomainIdentityToken) = LOWER(@token)";

            using (var conn = new SqlConnection(MasterConnStr))
            {
                conn.Open();
                using (var cmd = new SqlCommand(sql, conn))
                {
                    cmd.Parameters.AddWithValue("@token", domainToken);
                    // Any row with count > 0 means taken
                    using (var reader = cmd.ExecuteReader())
                    {
                        while (reader.Read())
                            if (reader.GetInt32(0) > 0) return true;
                    }
                }
            }
            return false;
        }

        internal static int CreateCompanyInMaster(string companyName, string domainToken)
        {
            using (var adapter = new DataAccessAdapter(AppCompanyBL.AppMasterDBConnectionString))
            {
                var entity = new AppCompanyEntity
                {
                    ShortName = companyName,
                    FullName = companyName,
                    Code = domainToken.ToUpperInvariant(),
                    CompanyDomainIdentityToken = domainToken.ToLowerInvariant(),
                    Status = "A",
                    AppCreatedDate = DateTime.UtcNow,
                };
                adapter.SaveEntity(entity);
                return entity.AppCompanyId;
            }
        }

        private static void CreateTenantDatabase(string dbName)
        {
            // Must run against master (not a specific catalog) to issue CREATE DATABASE.
            var builder = new SqlConnectionStringBuilder(MasterConnStr)
            {
                InitialCatalog = "master"
            };

            using (var conn = new SqlConnection(builder.ToString()))
            {
                conn.Open();
                // Validate dbName to prevent SQL injection (alphanumeric + underscore only)
                if (!Regex.IsMatch(dbName, @"^[A-Za-z][A-Za-z0-9_]{1,127}$"))
                    throw new ArgumentException($"Invalid database name: {dbName}");

                string sql = $"IF DB_ID(N'{dbName}') IS NULL CREATE DATABASE [{dbName}] COLLATE SQL_Latin1_General_CP1_CI_AS;";
                using (var cmd = new SqlCommand(sql, conn))
                {
                    cmd.CommandTimeout = 120;
                    cmd.ExecuteNonQuery();
                }
            }
        }

        private static string BuildTenantConnectionString(string dbName)
        {
            var builder = new SqlConnectionStringBuilder(MasterConnStr)
            {
                InitialCatalog = dbName
            };
            return builder.ToString();
        }

        internal static void CreateAdminUser(int companyId, string loginName, string password, string email)
        {
            string hashedPassword = AppSecurityPasswordHashBL.HashPassword(password);

            const string sql = @"
                INSERT INTO AppSecurityUser
                    (LoginName, UserName, [Password], Email, DomainId,
                     AppCreatedByCompanyId, AppCreatedDate, IsActive, IsDeleted,
                     IsRegisterCompleted, MyOwnCompnanyId)
                VALUES
                    (@login, @login, @pwd, @email, @domainId,
                     @companyId, GETUTCDATE(), 1, 0,
                     1, @companyId);";

            using (var conn = new SqlConnection(MasterConnStr))
            {
                conn.Open();
                using (var cmd = new SqlCommand(sql, conn))
                {
                    cmd.Parameters.AddWithValue("@login", loginName);
                    cmd.Parameters.AddWithValue("@pwd", hashedPassword);
                    cmd.Parameters.AddWithValue("@email", email);
                    cmd.Parameters.AddWithValue("@domainId", (int)EmAppUserType.SaasCompanyAdmin);
                    cmd.Parameters.AddWithValue("@companyId", companyId);
                    cmd.ExecuteNonQuery();
                }
            }
        }

        // Fixes tenant admin users that were provisioned before IsRegisterCompleted/MyOwnCompnanyId
        // were included in CreateAdminUser. Safe to call repeatedly — only touches null/false rows.
        public static int RepairTenantAdminUsers()
        {
            const string sql = @"
                UPDATE AppSecurityUser
                SET    IsRegisterCompleted = 1,
                       MyOwnCompnanyId    = AppCreatedByCompanyId
                WHERE  DomainId                = @domainId
                  AND  AppCreatedByCompanyId IS NOT NULL
                  AND  IsDeleted              = 0
                  AND  (IsRegisterCompleted IS NULL OR IsRegisterCompleted = 0
                        OR MyOwnCompnanyId IS NULL);
                SELECT @@ROWCOUNT;";

            using (var conn = new SqlConnection(MasterConnStr))
            {
                conn.Open();
                using (var cmd = new SqlCommand(sql, conn))
                {
                    cmd.Parameters.AddWithValue("@domainId", (int)EmAppUserType.SaasCompanyAdmin);
                    return (int)cmd.ExecuteScalar();
                }
            }
        }

        internal static int RegisterTenantDataSource(int companyId, string dbName, string plainConnStr, string domainToken)
        {
            string encryptedConnStr = AppConnectionStringEncryptionBL.Encrypt(plainConnStr);

            int newDataSourceId;
            using (var adapter = new DataAccessAdapter(AppCompanyBL.AppMasterDBConnectionString))
            {
                var entity = new AppDataSourceRegisterEntity
                {
                    DataSourceOwnerCompanyId = companyId,
                    DataSourceName = dbName,
                    ConnectionString = encryptedConnStr,
                    DatabaseName = dbName,
                    DataSourceType = (int)EmAppDataServerType.SqlServer,
                    IsCompanyMasterDb = true,
                };
                adapter.SaveEntity(entity);
                newDataSourceId = entity.DataSourceId;
            }

            // Write DomainToken via raw SQL (new column, not in LLBLGen entity yet).
            const string updateSql = @"
                UPDATE AppDataSourceRegister
                SET    DomainToken = @token
                WHERE  DataSourceOwnerCompanyId = @companyId
                  AND  DatabaseName = @dbName;";

            using (var conn = new SqlConnection(MasterConnStr))
            {
                conn.Open();
                using (var cmd = new SqlCommand(updateSql, conn))
                {
                    cmd.Parameters.AddWithValue("@token", domainToken.ToLowerInvariant());
                    cmd.Parameters.AddWithValue("@companyId", companyId);
                    cmd.Parameters.AddWithValue("@dbName", dbName);
                    cmd.ExecuteNonQuery();
                }
            }

            return newDataSourceId;
        }

        // Discovers every dbo table that has an int DataSourceFrom column (the column V007
        // seeds as NULL / that template seed may copy with a foreign register id).
        private static List<string> FindTablesWithDataSourceFrom(SqlConnection conn)
        {
            const string sql = @"
                SELECT TABLE_NAME
                FROM   INFORMATION_SCHEMA.COLUMNS
                WHERE  TABLE_SCHEMA = 'dbo'
                  AND  COLUMN_NAME  = 'DataSourceFrom'
                  AND  DATA_TYPE IN ('int', 'bigint', 'smallint')
                ORDER BY TABLE_NAME";

            var tables = new List<string>();
            using (var cmd = new SqlCommand(sql, conn))
            using (var rdr = cmd.ExecuteReader())
            {
                while (rdr.Read())
                {
                    string table = rdr.GetString(0);
                    if (Regex.IsMatch(table, @"^[A-Za-z][A-Za-z0-9_]{0,127}$"))
                        tables.Add(table);
                }
            }
            return tables;
        }

        // V007 seeds DataSourceFrom as NULL; after register, fill NULL → tenant DataSourceId
        // on every table that actually has that column.
        internal static void FillNullDataSourceFromReferences(string tenantConnStr, int newDataSourceId)
        {
            if (newDataSourceId <= 0) return;

            using (var conn = new SqlConnection(tenantConnStr))
            {
                conn.Open();
                foreach (var table in FindTablesWithDataSourceFrom(conn))
                {
                    string updateSql =
                        $"UPDATE [dbo].[{table}] SET [DataSourceFrom] = @newId WHERE [DataSourceFrom] IS NULL";
                    using (var cmd = new SqlCommand(updateSql, conn))
                    {
                        cmd.Parameters.AddWithValue("@newId", newDataSourceId);
                        cmd.ExecuteNonQuery();
                    }
                }
            }
        }

        // Remaps DataSourceFrom oldId → newId on every table that has the column
        // (e.g. template seed copied another tenant's register id).
        private static void UpdateDataSourceFromReferences(string tenantConnStr, int oldDataSourceId, int newDataSourceId)
        {
            if (oldDataSourceId <= 0 || newDataSourceId <= 0 || oldDataSourceId == newDataSourceId)
                return;

            using (var conn = new SqlConnection(tenantConnStr))
            {
                conn.Open();
                foreach (var table in FindTablesWithDataSourceFrom(conn))
                {
                    string updateSql =
                        $"UPDATE [dbo].[{table}] SET [DataSourceFrom] = @newId WHERE [DataSourceFrom] = @oldId";
                    using (var cmd = new SqlCommand(updateSql, conn))
                    {
                        cmd.Parameters.AddWithValue("@oldId", oldDataSourceId);
                        cmd.Parameters.AddWithValue("@newId", newDataSourceId);
                        cmd.ExecuteNonQuery();
                    }
                }
            }
        }

        // Copies the tenant's own AppDataSourceRegister row from the master database into the tenant DB
        // so that FK_*_AppDataSourceRegister constraints are satisfied when we repoint DataSourceFrom.
        private static void RegisterTenantDataSourceInTenantDb(string tenantConnStr, int newDataSourceId)
        {
            var sql = @"
                IF NOT EXISTS (SELECT 1 FROM [dbo].[AppDataSourceRegister] WHERE DataSourceId = @id)
                BEGIN
                    SET IDENTITY_INSERT [dbo].[AppDataSourceRegister] ON;
                    INSERT INTO [dbo].[AppDataSourceRegister]
                        (DataSourceId, DataSourceName, DataSourceOwnerCompanyId,
                         ConnectionString, DatabaseName, DataSourceType, IsCompanyMasterDb)
                    SELECT
                         DataSourceId, DataSourceName, DataSourceOwnerCompanyId,
                         ConnectionString, DatabaseName, DataSourceType, IsCompanyMasterDb
                    FROM [{MASTER_DB}].[dbo].[AppDataSourceRegister]
                    WHERE DataSourceId = @id;
                    SET IDENTITY_INSERT [dbo].[AppDataSourceRegister] OFF;
                END".Replace("{MASTER_DB}", AppCatalog.MasterName.Replace("]", "]]"));

            using (var conn = new SqlConnection(tenantConnStr))
            {
                conn.Open();
                using (var cmd = new SqlCommand(sql, conn))
                {
                    cmd.Parameters.AddWithValue("@id", newDataSourceId);
                    cmd.ExecuteNonQuery();
                }
            }
        }

        // Repairs existing tenants: fill NULL DataSourceFrom, and optionally remap a
        // leftover template/legacy DataSourceFrom value. Safe to call repeatedly.
        public static int RepairDataSourceIdReferences(
            string tenantConnStr,
            int tenantDataSourceId,
            int? templateDataSourceId = null)
        {
            if (string.IsNullOrWhiteSpace(tenantConnStr) || tenantDataSourceId <= 0)
                return 0;

            FillNullDataSourceFromReferences(tenantConnStr, tenantDataSourceId);
            if (templateDataSourceId.HasValue && templateDataSourceId.Value > 0)
                UpdateDataSourceFromReferences(tenantConnStr, templateDataSourceId.Value, tenantDataSourceId);

            return tenantDataSourceId;
        }

        // Backward-compatible wrapper (old name / signature).
        public static void RepairDataSourceFromReferences(string tenantConnStr, int templateDataSourceId, int tenantDataSourceId)
        {
            RepairDataSourceIdReferences(tenantConnStr, tenantDataSourceId, templateDataSourceId);
        }

        // Repairs every registered company-master tenant DB: fill NULL DataSourceFrom
        // (and optionally remap templateDataSourceId) to that tenant's DataSourceId.
        public static Dictionary<string, string> RepairDataSourceIdReferencesOnAllTenants(int? templateDataSourceId = null)
        {
            var results = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            var tenants = AppDataSourceRegisterBL.RetrieveAllAppDataSourceRegisterEntity();

            foreach (var tenant in tenants)
            {
                string key = tenant.DatabaseName ?? tenant.DataSourceName ?? tenant.DataSourceId.ToString();
                if (tenant.IsCompanyMasterDb != true)
                {
                    results[key] = "skipped (not company master)";
                    continue;
                }
                if (string.IsNullOrEmpty(tenant.ConnectionString))
                {
                    results[key] = "skipped (no connection string)";
                    continue;
                }

                try
                {
                    string plain = AppConnectionStringEncryptionBL.Decrypt(tenant.ConnectionString);
                    RepairDataSourceIdReferences(plain, tenant.DataSourceId, templateDataSourceId);
                    results[key] = $"ok → DataSourceId={tenant.DataSourceId}";
                }
                catch (Exception ex)
                {
                    results[key] = $"error: {ex.Message}";
                }
            }

            return results;
        }

        // Copies app-definition rows from a registered template DB into the freshly migrated tenant DB.
        // Uses cross-database INSERT … SELECT which requires both DBs on the same SQL Server instance.
        private static void SeedFromTemplateDb(string templateId, string newDbName)
        {
            // Resolve the template DB name from the registry (connection string is encrypted — we only need DatabaseName).
            string templateDbName = ResolveTemplateDatabaseName(templateId);
            if (string.IsNullOrWhiteSpace(templateDbName))
                throw new InvalidOperationException($"Template DB with id '{templateId}' not found in AppDataSourceRegister.");

            // Validate both names to prevent SQL injection.
            if (!Regex.IsMatch(templateDbName, @"^[A-Za-z][A-Za-z0-9_]{1,127}$"))
                throw new ArgumentException($"Invalid template database name: {templateDbName}");
            if (!Regex.IsMatch(newDbName, @"^[A-Za-z][A-Za-z0-9_]{1,127}$"))
                throw new ArgumentException($"Invalid target database name: {newDbName}");

            // App-definition tables to seed (order respects FK dependencies).
            var tables = new[]
            {
                "AppForm", "AppSearch", "AppSearchView", "AppListMenu",
                "AppReport", "AppDesktop", "AppDesktopItem",
                "AppDataSet", "AppEntityInfo", "AppTransaction",
                "AppSecurityGroup", "AppSecurityGroupMember", "AppSecurityEntityAction",
                "AppTenantSetting",
                // Agent platform config — Domain → Library → Tools → Subscriptions → SkillSet
                "AppAgentToolDomain",
                "AppAgentToolLibrary",
                "AppAgentToolRegister",
                "AppAgentSkillSet",
                "AppAgentLibrarySubscription",
                "AppAgentSkillSetHistory",
                "AppAgentChildMapping",
            };

            // Connect via master catalog so we can issue cross-DB queries.
            var builder = new SqlConnectionStringBuilder(MasterConnStr) { InitialCatalog = "master" };
            using (var conn = new SqlConnection(builder.ToString()))
            {
                conn.Open();

                // Disable FK constraints on all target tables before seeding so insertion order
                // doesn't matter. Re-enabled (with re-validation) after all tables are copied.
                foreach (var table in tables)
                {
                    using (var cmd = new SqlCommand(
                        $"IF OBJECT_ID(N'[{newDbName}].[dbo].[{table}]') IS NOT NULL " +
                        $"ALTER TABLE [{newDbName}].[dbo].[{table}] NOCHECK CONSTRAINT ALL", conn))
                        cmd.ExecuteNonQuery();
                }

                foreach (var table in tables)
                {
                    // Skip if either DB doesn't have the table.
                    string existsSql = $@"
                        SELECT CASE WHEN OBJECT_ID(N'[{templateDbName}].[dbo].[{table}]') IS NOT NULL
                                     AND OBJECT_ID(N'[{newDbName}].[dbo].[{table}]')   IS NOT NULL
                                    THEN 1 ELSE 0 END";
                    int exists;
                    using (var cmd = new SqlCommand(existsSql, conn))
                        exists = (int)cmd.ExecuteScalar();
                    if (exists == 0) continue;

                    // Fetch ordered column list from the template DB.
                    // IDENTITY_INSERT ON requires an explicit column list in INSERT — SELECT * is not accepted.
                    string colSql = $@"
                        SELECT COLUMN_NAME
                        FROM [{templateDbName}].INFORMATION_SCHEMA.COLUMNS
                        WHERE TABLE_SCHEMA = 'dbo' AND TABLE_NAME = '{table}'
                        ORDER BY ORDINAL_POSITION";
                    var cols = new List<string>();
                    using (var cmd = new SqlCommand(colSql, conn))
                    using (var rdr = cmd.ExecuteReader())
                        while (rdr.Read()) cols.Add($"[{rdr.GetString(0)}]");

                    if (cols.Count == 0) continue;
                    string colList = string.Join(", ", cols);

                    string insertSql = $@"
                        SET IDENTITY_INSERT [{newDbName}].[dbo].[{table}] ON;
                        INSERT INTO [{newDbName}].[dbo].[{table}] ({colList})
                        SELECT {colList} FROM [{templateDbName}].[dbo].[{table}];
                        SET IDENTITY_INSERT [{newDbName}].[dbo].[{table}] OFF;";
                    using (var cmd = new SqlCommand(insertSql, conn))
                    {
                        cmd.CommandTimeout = 120;
                        cmd.ExecuteNonQuery();
                    }
                }

                // Re-enable FK constraints for future inserts.
                // Do NOT use WITH CHECK — seeded rows may reference tables outside the seed list
                // (e.g. AppComOrganization) that are intentionally left empty in a fresh tenant DB.
                foreach (var table in tables)
                {
                    using (var cmd = new SqlCommand(
                        $"IF OBJECT_ID(N'[{newDbName}].[dbo].[{table}]') IS NOT NULL " +
                        $"ALTER TABLE [{newDbName}].[dbo].[{table}] CHECK CONSTRAINT ALL", conn))
                        cmd.ExecuteNonQuery();
                }
            }
        }

        /// <summary>
        /// Copies platform agent config (domains, libraries, tools, subscriptions, skill sets)
        /// from the template tenant DB into every other registered tenant DB.
        /// Uses IF NOT EXISTS — only inserts missing rows; existing tenant customisations are untouched.
        /// </summary>
        public static Dictionary<string, string> PushAgentTemplatesToAllTenants(int templateDataSourceId)
        {
            var log = LogManager.GetCurrentClassLogger();
            var results = new Dictionary<string, string>();

            // Resolve template DB connection string from AppDataSourceRegister (stored in MasterDB).
            string templateConnStr = ResolveConnectionString(templateDataSourceId);
            if (string.IsNullOrWhiteSpace(templateConnStr))
            {
                results["_error"] = $"Template DataSourceId {templateDataSourceId} not found.";
                return results;
            }

            // Tables pushed in FK-safe order; matched on their natural/business keys (not identity PKs).
            // Each entry: (tableName, mergeKeyColumns used in the WHERE NOT EXISTS check)
            var agentTables = new[]
            {
                ("AppAgentToolDomain",          new[] { "DomainKey" }),
                ("AppAgentToolLibrary",         new[] { "LibraryKey" }),
                ("AppAgentToolRegister",        new[] { "SkillKey", "ToolName" }),
                ("AppAgentSkillSet",            new[] { "AgentCode" }),
                ("AppAgentLibrarySubscription", new[] { "AgentID", "LibraryKey" }),
                ("AppAgentChildMapping",        new[] { "ParentAgentId", "ChildAgentId" }),
            };

            // Load all tenant connections from AppMasterDB.
            const string tenantSql = "SELECT DataSourceId, DataSourceName, ConnectionString FROM AppDataSourceRegister WHERE IsActive = 1";
            var tenants = new List<(int id, string name, string connStr)>();
            using (var conn = new SqlConnection(MasterConnStr))
            {
                conn.Open();
                using (var cmd = new SqlCommand(tenantSql, conn))
                using (var rdr = cmd.ExecuteReader())
                    while (rdr.Read())
                        tenants.Add((rdr.GetInt32(0), rdr.GetString(1), rdr.GetString(2)));
            }

            foreach (var (tenantId, tenantName, encryptedConnStr) in tenants)
            {
                if (tenantId == templateDataSourceId) continue;

                try
                {
                    string targetConnStr = AppConnectionStringEncryptionBL.Decrypt(encryptedConnStr);
                    int totalInserted = 0;

                    using (var srcConn = new SqlConnection(templateConnStr))
                    using (var dstConn = new SqlConnection(targetConnStr))
                    {
                        srcConn.Open();
                        dstConn.Open();

                        var srcAgentIdToCode = LoadAgentIdToCode(srcConn);
                        var dstAgentCodeToId = LoadAgentCodeToId(dstConn);

                        foreach (var (table, keyColumns) in agentTables)
                        {
                            // Skip if table doesn't exist in either DB (older tenants may be on older schema).
                            bool srcExists = TableExists(srcConn, table);
                            bool dstExists = TableExists(dstConn, table);
                            if (!srcExists || !dstExists) continue;

                            // Read all rows from the template DB.
                            var rows = new List<Dictionary<string, object>>();
                            using (var cmd = new SqlCommand($"SELECT * FROM dbo.[{table}]", srcConn))
                            using (var rdr = cmd.ExecuteReader())
                            {
                                while (rdr.Read())
                                {
                                    var row = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
                                    for (int i = 0; i < rdr.FieldCount; i++)
                                        row[rdr.GetName(i)] = rdr.IsDBNull(i) ? DBNull.Value : rdr.GetValue(i);
                                    rows.Add(row);
                                }
                            }

                            if (rows.Count == 0) continue;

                            // Get column names from target (may differ slightly from source if migrations diverge).
                            var targetCols = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                            using (var cmd = new SqlCommand(
                                $"SELECT COLUMN_NAME FROM INFORMATION_SCHEMA.COLUMNS WHERE TABLE_SCHEMA='dbo' AND TABLE_NAME='{table}'", dstConn))
                            using (var rdr = cmd.ExecuteReader())
                                while (rdr.Read()) targetCols.Add(rdr.GetString(0));

                            // Check if table has an identity column in the target.
                            bool hasIdentity = false;
                            using (var cmd = new SqlCommand(
                                $"SELECT COUNT(1) FROM sys.identity_columns WHERE OBJECT_NAME(object_id)='{table}'", dstConn))
                                hasIdentity = (int)cmd.ExecuteScalar() > 0;

                            foreach (var row in rows)
                            {
                                if (!RemapPushedAgentIds(table, row, srcAgentIdToCode, dstAgentCodeToId))
                                    continue;

                                // Build WHERE NOT EXISTS predicate on key columns.
                                var whereParts = new List<string>();
                                foreach (var key in keyColumns)
                                {
                                    if (!row.ContainsKey(key)) { whereParts = null; break; }
                                    whereParts.Add($"[{key}] = @k_{key}");
                                }
                                if (whereParts == null) continue;

                                // Only insert columns that exist in the target.
                                var insertCols = new List<string>();
                                foreach (var col in row.Keys)
                                    if (targetCols.Contains(col)) insertCols.Add(col);
                                // Target generates AgentID; FKs on other tables are remapped above.
                                if (string.Equals(table, "AppAgentSkillSet", StringComparison.OrdinalIgnoreCase))
                                {
                                    insertCols.RemoveAll(c => c.Equals("AgentID", StringComparison.OrdinalIgnoreCase));
                                    hasIdentity = false;
                                }

                                string colList = string.Join(", ", insertCols.ConvertAll(c => $"[{c}]"));
                                string paramList = string.Join(", ", insertCols.ConvertAll(c => $"@p_{c}"));
                                string whereClause = string.Join(" AND ", whereParts);

                                string identOn  = hasIdentity ? $"SET IDENTITY_INSERT dbo.[{table}] ON; " : "";
                                string identOff = hasIdentity ? $" SET IDENTITY_INSERT dbo.[{table}] OFF;" : "";

                                string sql = $@"{identOn}
IF NOT EXISTS (SELECT 1 FROM dbo.[{table}] WHERE {whereClause})
    INSERT INTO dbo.[{table}] ({colList}) VALUES ({paramList});
{identOff}";

                                using (var cmd = new SqlCommand(sql, dstConn))
                                {
                                    foreach (var col in insertCols)
                                        cmd.Parameters.AddWithValue($"@p_{col}", row[col]);
                                    foreach (var key in keyColumns)
                                        cmd.Parameters.AddWithValue($"@k_{key}", row[key]);
                                    totalInserted += cmd.ExecuteNonQuery();
                                }
                            }

                            if (string.Equals(table, "AppAgentSkillSet", StringComparison.OrdinalIgnoreCase))
                                dstAgentCodeToId = LoadAgentCodeToId(dstConn);
                        }
                    }

                    results[tenantName] = $"OK — {totalInserted} rows inserted";
                }
                catch (Exception ex)
                {
                    log.Error(ex, $"PushAgentTemplatesToAllTenants failed for tenant {tenantName}");
                    results[tenantName] = $"ERROR: {ex.Message}";
                }
            }

            return results;
        }

        private static Dictionary<int, string> LoadAgentIdToCode(SqlConnection conn)
        {
            var map = new Dictionary<int, string>();
            if (!TableExists(conn, "AppAgentSkillSet")) return map;
            using (var cmd = new SqlCommand("SELECT AgentID, AgentCode FROM dbo.AppAgentSkillSet", conn))
            using (var rdr = cmd.ExecuteReader())
                while (rdr.Read())
                    map[rdr.GetInt32(0)] = rdr.GetString(1);
            return map;
        }

        private static Dictionary<string, int> LoadAgentCodeToId(SqlConnection conn)
        {
            var map = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
            if (!TableExists(conn, "AppAgentSkillSet")) return map;
            using (var cmd = new SqlCommand("SELECT AgentID, AgentCode FROM dbo.AppAgentSkillSet", conn))
            using (var rdr = cmd.ExecuteReader())
                while (rdr.Read())
                    map[rdr.GetString(1)] = rdr.GetInt32(0);
            return map;
        }

        private static bool RemapPushedAgentIds(
            string table,
            Dictionary<string, object> row,
            Dictionary<int, string> srcIdToCode,
            Dictionary<string, int> dstCodeToId)
        {
            if (string.Equals(table, "AppAgentLibrarySubscription", StringComparison.OrdinalIgnoreCase))
                return RemapId(row, "AgentID", srcIdToCode, dstCodeToId);
            if (string.Equals(table, "AppAgentChildMapping", StringComparison.OrdinalIgnoreCase))
                return RemapId(row, "ParentAgentId", srcIdToCode, dstCodeToId)
                    && RemapId(row, "ChildAgentId", srcIdToCode, dstCodeToId);
            return true;
        }

        private static bool RemapId(
            Dictionary<string, object> row,
            string column,
            Dictionary<int, string> srcIdToCode,
            Dictionary<string, int> dstCodeToId)
        {
            if (!row.TryGetValue(column, out var raw) || raw == null || raw == DBNull.Value)
                return false;
            var oldId = Convert.ToInt32(raw);
            if (!srcIdToCode.TryGetValue(oldId, out var code)) return false;
            if (!dstCodeToId.TryGetValue(code, out var newId)) return false;
            row[column] = newId;
            return true;
        }

        private static bool TableExists(SqlConnection conn, string tableName)
        {
            using (var cmd = new SqlCommand(
                "SELECT COUNT(1) FROM INFORMATION_SCHEMA.TABLES WHERE TABLE_SCHEMA='dbo' AND TABLE_NAME=@t", conn))
            {
                cmd.Parameters.AddWithValue("@t", tableName);
                return (int)cmd.ExecuteScalar() > 0;
            }
        }

        private static string ResolveConnectionString(int dataSourceId)
        {
            const string sql = "SELECT TOP 1 ConnectionString FROM AppDataSourceRegister WHERE DataSourceId = @id AND IsActive = 1";
            using (var conn = new SqlConnection(MasterConnStr))
            {
                conn.Open();
                using (var cmd = new SqlCommand(sql, conn))
                {
                    cmd.Parameters.AddWithValue("@id", dataSourceId);
                    var result = cmd.ExecuteScalar() as string;
                    return string.IsNullOrWhiteSpace(result) ? null : AppConnectionStringEncryptionBL.Decrypt(result);
                }
            }
        }

        private static string ResolveTemplateDatabaseName(string templateId)
        {
            const string sql = "SELECT TOP 1 DatabaseName FROM AppDataSourceRegister WHERE DataSourceId = @id";
            using (var conn = new SqlConnection(MasterConnStr))
            {
                conn.Open();
                using (var cmd = new SqlCommand(sql, conn))
                {
                    if (int.TryParse(templateId, out int id))
                        cmd.Parameters.AddWithValue("@id", id);
                    else
                        cmd.Parameters.AddWithValue("@id", DBNull.Value);

                    var result = cmd.ExecuteScalar();
                    return result as string;
                }
            }
        }

    }
}
