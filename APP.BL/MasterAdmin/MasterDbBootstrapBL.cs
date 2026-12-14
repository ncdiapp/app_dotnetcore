using System;
using System.Collections.Generic;
using System.Data.SqlClient;
using System.Linq;
using System.Text.RegularExpressions;
using APP.Framework;
using APP.LBL.DatabaseSpecific;

namespace App.BL
{
    public enum AppDatabaseMode
    {
        // AppMasterDB + one tenant database per company (hosted / multi-tenant package).
        SplitDatabase = 0,
        // One database (any valid name, default AppMasterDB) holding master and tenant tables for exactly one company (self-host package).
        SingleDatabase = 1
    }

    public class MasterBootstrapRequest
    {
        public string CompanyName { get; set; }
        public string DomainToken { get; set; }
        public string AdminEmail { get; set; }
        public string AdminLoginName { get; set; }
        public string AdminPassword { get; set; }
        // Optional, SingleDatabase only: base addresses (http://server:5000) written to the seeded URL settings.
        public string PublicUrl { get; set; }
        public string InternalUrl { get; set; }
    }

    public class MasterBootstrapResult
    {
        public bool Success { get; set; }
        public string ErrorMessage { get; set; }
        public AppDatabaseMode Mode { get; set; }
        public int TenantScriptsApplied { get; set; }
        public int MasterScriptsApplied { get; set; }
        public bool ExistingMasterAdopted { get; set; }
        public int? CompanyId { get; set; }
        public int? DataSourceId { get; set; }
        public List<string> Steps { get; } = new List<string>();
    }

    // Builds an AppAI database from nothing (self-hosted package): creates the database, applies the
    // tenant (V###) and master (M###) scripts, and in single-database mode creates the one company and
    // its admin. Safe to re-run: applied scripts are skipped and an existing company is left alone.
    public static class MasterDbBootstrapBL
    {
        // Hosted installs always use this name; a single-database install may use any valid name.
        public const string DefaultDatabaseName = AppCatalog.DefaultMasterName;

        private static readonly Regex ValidDatabaseName = new Regex(@"^[A-Za-z0-9_.\-]{1,100}$", RegexOptions.Compiled);
        private static readonly string[] SystemDatabases = { "master", "model", "msdb", "tempdb" };

        public static string ValidateDatabaseName(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return "The database name is empty.";
            if (!ValidDatabaseName.IsMatch(name))
                return $"The database name \"{name}\" is not allowed: use 1-100 letters, digits, underscore, hyphen or dot.";
            if (SystemDatabases.Contains(name, StringComparer.OrdinalIgnoreCase))
                return $"\"{name}\" is a SQL Server system database.";
            return null;
        }

        // Tells the data layer which database name the entity mappings point at. Call once at startup, after
        // configuration is loaded and before the first query. SingleDatabase uses the name in the connection
        // string; SplitDatabase keeps AppMasterDB.
        public static string ApplyMasterCatalogName()
        {
            string name = DefaultDatabaseName;
            if (GetConfiguredMode() == AppDatabaseMode.SingleDatabase)
            {
                name = new SqlConnectionStringBuilder(AppCompanyBL.AppMasterDBConnectionString).InitialCatalog;
                string problem = ValidateDatabaseName(name);
                if (problem != null)
                    throw new InvalidOperationException("ConnectionStrings:AppMasterDBConnectionString: " + problem);
            }
            AppCatalog.MasterName = name;
            return name;
        }

        // M002 recreates tables the tenant scripts already create, so it only applies in split mode.
        private static readonly string[] SplitOnlyScriptPrefixes = { "M002__" };

        public static AppDatabaseMode ParseMode(string value)
        {
            if (string.IsNullOrWhiteSpace(value)) return AppDatabaseMode.SplitDatabase;
            if (Enum.TryParse(value.Trim(), true, out AppDatabaseMode mode) && Enum.IsDefined(typeof(AppDatabaseMode), mode))
                return mode;
            throw new InvalidOperationException(
                $"Deployment:DatabaseMode '{value}' is not valid. Use SingleDatabase or SplitDatabase.");
        }

        public static AppDatabaseMode GetConfiguredMode() => ParseMode(AppConfig.Get("Deployment.DatabaseMode"));

        public static bool IsMasterScriptIncluded(AppDatabaseMode mode, string version)
        {
            if (string.IsNullOrEmpty(version) || !version.StartsWith("M", StringComparison.OrdinalIgnoreCase))
                return false;
            return mode == AppDatabaseMode.SplitDatabase
                || !SplitOnlyScriptPrefixes.Any(p => version.StartsWith(p, StringComparison.OrdinalIgnoreCase));
        }

        // True when the caller supplied any company/admin detail. With none, a single-database bootstrap only
        // builds the schema (the installer creates the company later with the same command).
        public static bool HasCompanyDetails(MasterBootstrapRequest r) =>
            r != null && !(string.IsNullOrWhiteSpace(r.CompanyName) && string.IsNullOrWhiteSpace(r.DomainToken)
                && string.IsNullOrWhiteSpace(r.AdminEmail) && string.IsNullOrWhiteSpace(r.AdminLoginName)
                && string.IsNullOrWhiteSpace(r.AdminPassword));

        public static string ValidateRequest(MasterBootstrapRequest r)
        {
            if (string.IsNullOrWhiteSpace(r?.CompanyName) || string.IsNullOrWhiteSpace(r.DomainToken)
                || string.IsNullOrWhiteSpace(r.AdminEmail) || string.IsNullOrWhiteSpace(r.AdminLoginName)
                || string.IsNullOrWhiteSpace(r.AdminPassword))
                return "Company name, domain, admin email, admin login and admin password are required.";
            if (!Regex.IsMatch(r.DomainToken, @"^[a-z0-9\-]{2,50}$"))
                return "Domain must be 2-50 lowercase letters, digits or hyphens.";
            return null;
        }

        public static MasterBootstrapResult Bootstrap(MasterBootstrapRequest request, AppDatabaseMode? modeOverride = null)
        {
            var result = new MasterBootstrapResult();
            try
            {
                string connStr = AppCompanyBL.AppMasterDBConnectionString;
                var mode = modeOverride ?? GetConfiguredMode();
                result.Mode = mode;
                result.Steps.Add("Mode: " + mode);

                var builder = ParseConnection(connStr);
                string urlProblem = ServerUrlSettingsBL.ValidateBaseUrl(request?.PublicUrl, "--public-url")
                    ?? ServerUrlSettingsBL.ValidateBaseUrl(request?.InternalUrl, "--internal-url");
                if (urlProblem != null) return Fail(result, urlProblem);
                bool createCompany = mode == AppDatabaseMode.SingleDatabase && HasCompanyDetails(request);
                if (createCompany)
                {
                    string requestError = ValidateRequest(request);
                    if (requestError != null) return Fail(result, requestError);
                }

                EnsureDatabase(builder);
                result.Steps.Add("Database " + builder.InitialCatalog + " is present.");

                if (IsMasterInstalled(connStr) && !IsRecorded(connStr, "M001__"))
                {
                    var existing = MasterVersionsOnDisk(mode);
                    AppTenantMigrationRunnerBL.MarkVersionsApplied(connStr, existing);
                    result.ExistingMasterAdopted = true;
                    result.Steps.Add("Existing master schema found; marked " + existing.Count + " master script(s) as applied.");
                }

                if (mode == AppDatabaseMode.SingleDatabase)
                {
                    result.TenantScriptsApplied = AppTenantMigrationRunnerBL.RunPendingMigrations(connStr);
                    result.Steps.Add("Tenant scripts applied: " + result.TenantScriptsApplied);
                }

                result.MasterScriptsApplied = AppTenantMigrationRunnerBL.RunPendingMigrations(
                    connStr, AppTenantMigrationRunnerBL.GetMasterMigrationsFolder(), v => IsMasterScriptIncluded(mode, v));
                result.Steps.Add("Master scripts applied: " + result.MasterScriptsApplied);
                if (mode == AppDatabaseMode.SingleDatabase)
                    ServerUrlSettingsBL.Apply(connStr, ServerUrlSettingsBL.Plan(request?.PublicUrl, request?.InternalUrl), result.Steps);

                if (createCompany)
                    ProvisionHostCompany(request, connStr, builder.InitialCatalog, result);
                else if (mode == AppDatabaseMode.SingleDatabase)
                    result.Steps.Add("Schema ready. Create the company with --company, --domain, --admin-email, --admin-login (and the password variable).");
                else
                    result.Steps.Add("Split mode: add companies through tenant provisioning (no company created here).");

                result.Success = true;
            }
            catch (Exception ex)
            {
                NLog.LogManager.GetCurrentClassLogger().Error(ex, "Master bootstrap failed");
                Fail(result, ex.Message);
            }
            return result;
        }

        private static MasterBootstrapResult Fail(MasterBootstrapResult result, string message)
        {
            result.Success = false;
            result.ErrorMessage = message;
            return result;
        }

        private static SqlConnectionStringBuilder ParseConnection(string connStr)
        {
            if (string.IsNullOrWhiteSpace(connStr))
                throw new InvalidOperationException("ConnectionStrings:AppMasterDBConnectionString is not configured.");
            var builder = new SqlConnectionStringBuilder(connStr);
            string problem = ValidateDatabaseName(builder.InitialCatalog);
            if (problem != null) throw new InvalidOperationException(problem);
            if (!string.Equals(builder.InitialCatalog, AppCatalog.MasterName, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException(
                    $"The connection string names database '{builder.InitialCatalog}' but the data layer is set to '{AppCatalog.MasterName}'. " +
                    "Hosted (split) installs must use AppMasterDB; call ApplyMasterCatalogName() at startup.");
            return builder;
        }

        private static void EnsureDatabase(SqlConnectionStringBuilder target)
        {
            var serverOnly = new SqlConnectionStringBuilder(target.ConnectionString) { InitialCatalog = "master" };
            using (var conn = new SqlConnection(serverOnly.ConnectionString))
            {
                conn.Open();
                string sql = $"IF DB_ID(N'{target.InitialCatalog}') IS NULL CREATE DATABASE [{target.InitialCatalog}] COLLATE SQL_Latin1_General_CP1_CI_AS;";
                using (var cmd = new SqlCommand(sql, conn) { CommandTimeout = 120 })
                    cmd.ExecuteNonQuery();
            }
        }

        private static bool IsMasterInstalled(string connStr)
            => Scalar(connStr, "SELECT CASE WHEN OBJECT_ID(N'dbo.AppCompany', N'U') IS NOT NULL THEN 1 ELSE 0 END") == 1;

        private static bool IsRecorded(string connStr, string versionPrefix)
            => Scalar(connStr, @"IF OBJECT_ID(N'dbo._SchemaMigrations', N'U') IS NULL SELECT 0
                                 ELSE SELECT COUNT(1) FROM dbo._SchemaMigrations WHERE Version LIKE @p + '%'", versionPrefix) > 0;

        private static List<string> MasterVersionsOnDisk(AppDatabaseMode mode)
        {
            string folder = AppTenantMigrationRunnerBL.GetMasterMigrationsFolder();
            if (!System.IO.Directory.Exists(folder)) return new List<string>();
            return System.IO.Directory.GetFiles(folder, "*.sql")
                .Select(System.IO.Path.GetFileNameWithoutExtension)
                .Where(v => IsMasterScriptIncluded(mode, v)).OrderBy(v => v).ToList();
        }

        private static int Scalar(string connStr, string sql, string p = null)
        {
            using (var conn = new SqlConnection(connStr))
            {
                conn.Open();
                using (var cmd = new SqlCommand(sql, conn))
                {
                    if (p != null) cmd.Parameters.AddWithValue("@p", p);
                    return Convert.ToInt32(cmd.ExecuteScalar());
                }
            }
        }

        private static void ProvisionHostCompany(MasterBootstrapRequest r, string connStr, string dbName, MasterBootstrapResult result)
        {
            if (Scalar(connStr, "SELECT COUNT(1) FROM dbo.AppCompany") > 0)
            {
                result.Steps.Add("A company already exists; no company was created.");
                return;
            }

            int companyId = 0;
            try
            {
                companyId = AppTenantProvisioningBL.CreateCompanyInMaster(r.CompanyName, r.DomainToken);
                AppTenantProvisioningBL.CreateAdminUser(companyId, r.AdminLoginName, r.AdminPassword, r.AdminEmail);
                int dataSourceId = AppTenantProvisioningBL.RegisterTenantDataSource(companyId, dbName, connStr, r.DomainToken);
                AppTenantProvisioningBL.FillNullDataSourceFromReferences(connStr, dataSourceId);
                result.CompanyId = companyId;
                result.DataSourceId = dataSourceId;
                result.Steps.Add("Created company '" + r.CompanyName + "' (id " + companyId + ") and admin '" + r.AdminLoginName + "'.");
            }
            catch (Exception ex)
            {
                NLog.LogManager.GetCurrentClassLogger().Error(ex, "Host company provisioning failed; rolling back company {0}", companyId);
                if (companyId > 0) RollBackCompany(connStr, companyId);
                throw;
            }
        }

        private static void RollBackCompany(string connStr, int companyId)
        {
            try
            {
                using (var conn = new SqlConnection(connStr))
                {
                    conn.Open();
                    using (var cmd = new SqlCommand(@"
                        DELETE FROM dbo.AppDataSourceRegister WHERE DataSourceOwnerCompanyID = @c;
                        DELETE FROM dbo.AppSecurityUser WHERE MyOwnCompnanyID = @c;
                        DELETE FROM dbo.AppCompany WHERE AppCompanyID = @c;", conn))
                    {
                        cmd.Parameters.AddWithValue("@c", companyId);
                        cmd.ExecuteNonQuery();
                    }
                }
            }
            catch (Exception ex)
            {
                NLog.LogManager.GetCurrentClassLogger().Error(ex, "Rollback of company {0} failed; remove it manually", companyId);
            }
        }
    }
}
