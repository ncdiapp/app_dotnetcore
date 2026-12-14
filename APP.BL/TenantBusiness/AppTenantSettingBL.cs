using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Data;
using System.Data.SqlClient;
using System.Linq;
using APP.Components.Dto;
using APP.Components.EntityDto;
using APP.Framework;
using APP.Framework.Collections;
using APP.Framework.Communication;
using APP.Framework.Validation;
using APP.LBL.DatabaseSpecific;

namespace App.BL
{
    /// <summary>
    /// Reads from the current tenant DB (AppTenantDB_{companyId}).AppTenantSetting.
    /// Each company's settings are cached independently; call InvalidateCache to refresh.
    /// </summary>
    public static class AppTenantSettingBL
    {
        private static readonly ConcurrentDictionary<int, Dictionary<string, string>> _companyCache
            = new ConcurrentDictionary<int, Dictionary<string, string>>();

        // Hosted: a company connection equal to the master connection is the SysAdmin session, and the master database
        // has no AppTenantSetting table. Single-database install: every company uses the master database, which does.
        private static bool IsMasterOnlyConnection(string connStr)
        {
            if (MasterDbBootstrapBL.GetConfiguredMode() == AppDatabaseMode.SingleDatabase) return false;
            return string.Equals(connStr.Trim(), AppCompanyBL.AppMasterDBConnectionString?.Trim(), StringComparison.OrdinalIgnoreCase);
        }

        internal static Dictionary<string, string> GetOrLoadCache(int companyId)
        {
            return _companyCache.GetOrAdd(companyId, id =>
            {
                var dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                var identity = (AppClientIdentity?)ServerContext.Instance.CurrnetClientIdentity;
                var connStr = identity?.CurrentUserDbConnectionString;
                if (string.IsNullOrEmpty(connStr))
                    return dict;

                // AppTenantSetting is tenant-only — AppMasterDB (SysAdmin) does not have this table.
                if (IsMasterOnlyConnection(connStr))
                    return dict;

                using (var adapter = new DataAccessAdapter(connStr))
                {
                    const string sql = "SELECT SetupCode, SetupValue FROM dbo.AppTenantSetting";
                    var dt = adapter.ExecuteDataTableRetrievalQuery(sql, new List<SqlParameter>());
                    foreach (DataRow row in dt.Rows)
                    {
                        var key = row[0] as string;
                        if (!string.IsNullOrEmpty(key))
                            dict[key] = row[1] as string;
                    }
                }
                return dict;
            });
        }

        public static void InvalidateCache(int companyId)
        {
            Dictionary<string, string> discarded;
            _companyCache.TryRemove(companyId, out discarded);
        }

        public static string GetStringValue(EmTenantSettings key)
        {
            var raw = ServerContext.Instance.CurrnetClientIdentity;
            if (!(raw is AppClientIdentity identity))
                return null;

            var companyId = identity.CurrentWorkingCompanyId is int id ? id : 0;
            if (companyId == 0)
                return null;

            var cache = GetOrLoadCache(companyId);
            cache.TryGetValue(key.ToString(), out var val);
            return val;
        }

        // Overload for background threads where ServerContext.Instance is unavailable.
        public static string GetStringValue(EmTenantSettings key, AppClientIdentity identity)
        {
            var companyId = identity.CurrentWorkingCompanyId is int id ? id : 0;
            if (companyId == 0) return null;

            var cache = _companyCache.GetOrAdd(companyId, _ =>
            {
                var dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                var connStr = identity.CurrentUserDbConnectionString;
                if (string.IsNullOrEmpty(connStr)) return dict;
                if (IsMasterOnlyConnection(connStr))
                    return dict;
                using (var adapter = new DataAccessAdapter(connStr))
                {
                    const string sql = "SELECT SetupCode, SetupValue FROM dbo.AppTenantSetting";
                    var dt = adapter.ExecuteDataTableRetrievalQuery(sql, new List<SqlParameter>());
                    foreach (DataRow row in dt.Rows)
                    {
                        var k = row[0] as string;
                        if (!string.IsNullOrEmpty(k)) dict[k] = row[1] as string;
                    }
                }
                return dict;
            });
            cache.TryGetValue(key.ToString(), out var val);
            return val;
        }

        public static int? GetIntValue(EmTenantSettings key)
        {
            var raw = GetStringValue(key);
            int result;
            return int.TryParse(raw, out result) ? (int?)result : null;
        }

        public static bool GetBoolValue(EmTenantSettings key)
        {
            var raw = GetStringValue(key) ?? string.Empty;
            return raw == "1" || string.Equals(raw.Trim(), bool.TrueString, StringComparison.OrdinalIgnoreCase);
        }

        public static ObservableSet<AppSetupExDto> RetrieveAllAsDto()
        {
            var set = new ObservableSet<AppSetupExDto>();
            var identity = (AppClientIdentity?)ServerContext.Instance.CurrnetClientIdentity;
            var connStr = identity?.CurrentUserDbConnectionString;
            if (string.IsNullOrEmpty(connStr)) return set;

            using (var adapter = new DataAccessAdapter(connStr))
            {
                const string sql = @"SELECT SetupId, SetupCode, SetupValue, Description, EntityId, UsageType, Category, SubCategory
                                     FROM dbo.AppTenantSetting
                                     ORDER BY SetupCode";
                var dt = adapter.ExecuteDataTableRetrievalQuery(sql, new List<SqlParameter>());
                foreach (DataRow row in dt.Rows)
                {
                    var code = row["SetupCode"] as string;
                    if (string.IsNullOrEmpty(code)) continue;

                    var dto = new AppSetupExDto
                    {
                        Id = row["SetupId"],
                        SetupCode = code,
                        SetupValue = row["SetupValue"] as string,
                        Description = row["Description"] as string ?? code,
                        Category = row["Category"] as string,
                        SubCategory = row["SubCategory"] as string,
                    };

                    if (string.Equals(code, nameof(EmTenantSettings.GoogleDocumentAICredentialJson), StringComparison.OrdinalIgnoreCase)
                        && !string.IsNullOrWhiteSpace(dto.SetupValue))
                        dto.SetupValue = "[configured] Enter a new service-account JSON to replace it.";

                    if (row["EntityId"] != DBNull.Value && int.TryParse(row["EntityId"]?.ToString(), out var entityId))
                        dto.EntityId = entityId;

                    if (row["UsageType"] != DBNull.Value && int.TryParse(row["UsageType"]?.ToString(), out var usageType))
                        dto.UsageType = usageType;

                    if (dto.UsageType.HasValue
                        && dto.UsageType.Value == (int)EmAppApplicationSettingValueType.List
                        && dto.EntityId.HasValue)
                    {
                        dto.EntityDataSource = AppEntityInfoBL.GetLookupItemList(dto.EntityId.Value, string.Empty, false);
                    }

                    dto.StopChangeTracking();
                    set.Add(dto);
                }
            }
            return set;
        }

        public static IEnumerable<string> RetrieveAllWebPageTemplateFileNameList()
        {
            var fileNameList = new List<string>();
            string path = GetStringValue(EmTenantSettings.WebPageTemplatePath);
            if (System.IO.Directory.Exists(path))
            {
                foreach (var file in System.IO.Directory.GetFiles(path))
                    fileNameList.Add(System.IO.Path.GetFileName(file));
            }
            return fileNameList;
        }

        public static OperationCallResult<AppSetupExDto> SaveAll(ObservableSet<AppSetupExDto> aSet)
        {
            var result = new OperationCallResult<AppSetupExDto>();
            var validation = new ValidationResult();
            result.ValidationResult = validation;

            var identity = (AppClientIdentity?)ServerContext.Instance.CurrnetClientIdentity;
            var connStr = identity?.CurrentUserDbConnectionString;
            if (string.IsNullOrEmpty(connStr))
            {
                validation.Items.Add(new ValidationItem(typeof(AppSetupExDto), "no_conn", ValidationItemType.Error, "No tenant connection available."));
                return result;
            }

            var companyId = identity?.CurrentWorkingCompanyId is int id ? id : 0;
            // React/Angular POST JSON may not populate ObservableSet change-tracking; honor IsModified from client.
            var modified = aSet
                .Where(o => o != null && !o.IsNew && o.IsModified)
                .ToList();
            if (!modified.Any())
                modified = aSet.FindModifiedItems().Where(o => !o.IsNew).ToList();

            if (!modified.Any())
            {
                result.ObjectList = RetrieveAllAsDto();
                return result;
            }

            using (var adapter = new DataAccessAdapter(connStr))
            {
                adapter.StartTransaction(IsolationLevel.ReadCommitted, "SaveTenantSettings");
                try
                {
                    foreach (var dto in modified)
                    {
                        var value = dto.SetupValue ?? string.Empty;
                        if (string.Equals(dto.SetupCode, nameof(EmTenantSettings.GoogleDocumentAICredentialJson), StringComparison.OrdinalIgnoreCase))
                        {
                            if (value.StartsWith("[configured]", StringComparison.OrdinalIgnoreCase))
                                continue;
                            value = AppConnectionStringEncryptionBL.Encrypt(value);
                        }
                        const string sql = "UPDATE dbo.AppTenantSetting SET SetupValue = @val WHERE SetupCode = @code";
                        adapter.ExecuteExecuteNonQuery(sql, new List<SqlParameter>
                        {
                            new SqlParameter("@val", (object)value),
                            new SqlParameter("@code", dto.SetupCode)
                        });
                    }
                    adapter.Commit();
                    if (companyId > 0) InvalidateCache(companyId);
                    result.ObjectList = RetrieveAllAsDto();
                }
                catch (Exception ex)
                {
                    adapter.Rollback();
                    validation.Items.Add(new ValidationItem(typeof(AppSetupExDto), "save_error", ValidationItemType.Error, ex.Message));
                }
            }
            return result;
        }
    }
}
