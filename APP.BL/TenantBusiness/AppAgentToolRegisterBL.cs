using System;
using System.Collections.Generic;
using System.Data;
using System.Data.Common;
using System.Linq;
using App.BL;

namespace App.BL.TenantBusiness
{
    public sealed record AppAgentToolRegisterDto(
        int    Id,
        string SkillKey,
        string ToolName,
        string Description,
        string ParameterSchemaJson,
        string ToolType,
        string ToolConfig,
        bool   IsActive,
        string CallNotes = null);

    public static class AppAgentToolRegisterBL
    {
        public static List<AppAgentToolRegisterDto> GetBySkillKey(string skillKey)
        {
            if (string.IsNullOrWhiteSpace(skillKey)) return new List<AppAgentToolRegisterDto>();
            var fixture = GetFixture();
            if (fixture == null) return new List<AppAgentToolRegisterDto>();
            return GetBySkillKey(skillKey, fixture);
        }

        public static List<AppAgentToolRegisterDto> GetBySkillKey(string skillKey, int dataSourceId)
        {
            if (string.IsNullOrWhiteSpace(skillKey)) return new List<AppAgentToolRegisterDto>();
            var fixture = AppCacheManagerBL.GetOneDatabaseFixture(dataSourceId);
            if (fixture == null) return new List<AppAgentToolRegisterDto>();
            return GetBySkillKey(skillKey, fixture);
        }

        private static List<AppAgentToolRegisterDto> GetBySkillKey(string skillKey, DatabaseSchemaMrg.DatabaseFixture fixture)
        {
            var dt = fixture.RetriveDataTable(
                @"SELECT ToolRegisterId, SkillKey, ToolName, ToolDescription, ParameterSchemaJson,
                         ToolType, ToolConfig, IsActive, CallNotes
                  FROM dbo.AppAgentToolRegister
                  WHERE SkillKey=@SkillKey AND IsActive=1
                  ORDER BY ToolRegisterId",
                new List<DbParameter> { P(fixture, "@SkillKey", skillKey.Trim()) });

            return MapAll(dt);
        }

        // Returns agent-owned tools UNION subscribed library tools.
        // Agent-owned rows are ordered first; dedup keeps first occurrence (agent wins on name collision).
        public static List<AppAgentToolRegisterDto> GetBySkillKeyWithLibraries(string skillKey)
        {
            if (string.IsNullOrWhiteSpace(skillKey)) return new List<AppAgentToolRegisterDto>();
            var fixture = GetFixture();
            if (fixture == null) return new List<AppAgentToolRegisterDto>();
            return GetBySkillKeyWithLibraries(skillKey, fixture);
        }

        public static List<AppAgentToolRegisterDto> GetBySkillKeyWithLibraries(string skillKey, int dataSourceId)
        {
            if (string.IsNullOrWhiteSpace(skillKey)) return new List<AppAgentToolRegisterDto>();
            var fixture = AppCacheManagerBL.GetOneDatabaseFixture(dataSourceId);
            if (fixture == null) return new List<AppAgentToolRegisterDto>();
            return GetBySkillKeyWithLibraries(skillKey, fixture);
        }

        public static List<AppAgentToolRegisterDto> GetAllActiveLibraryTools()
        {
            var fixture = GetFixture();
            if (fixture == null) return new List<AppAgentToolRegisterDto>();
            return GetAllActiveLibraryTools(fixture);
        }

        public static List<AppAgentToolRegisterDto> GetAllActiveLibraryTools(int dataSourceId)
        {
            var fixture = AppCacheManagerBL.GetOneDatabaseFixture(dataSourceId);
            if (fixture == null) return new List<AppAgentToolRegisterDto>();
            return GetAllActiveLibraryTools(fixture);
        }

        private static List<AppAgentToolRegisterDto> GetAllActiveLibraryTools(DatabaseSchemaMrg.DatabaseFixture fixture)
        {
            var dt = fixture.RetriveDataTable(@"
SELECT t.LibraryToolId AS ToolRegisterId, t.LibraryKey AS SkillKey, t.ToolName, t.ToolDescription,
       t.ParameterSchemaJson, t.ToolType, t.ToolConfig, t.IsActive, t.CallNotes
FROM dbo.AppAgentLibraryTool t
INNER JOIN dbo.AppAgentToolLibrary l ON t.LibraryKey=l.LibraryKey
WHERE t.IsActive=1 AND l.IsActive=1
ORDER BY l.LibraryKey, t.SortOrder, t.LibraryToolId",
                new List<DbParameter>());

            var rows = MapAll(dt);
            var seen = new System.Collections.Generic.HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var result = new List<AppAgentToolRegisterDto>();
            foreach (var r in rows)
                if (seen.Add(r.ToolName))
                    result.Add(r);
            return result;
        }

        private static List<AppAgentToolRegisterDto> GetBySkillKeyWithLibraries(string skillKey, DatabaseSchemaMrg.DatabaseFixture fixture)
        {
            var dt = fixture.RetriveDataTable(@"
SELECT t.ToolRegisterId, t.SkillKey, t.ToolName, t.ToolDescription, t.ParameterSchemaJson,
       t.ToolType, t.ToolConfig, t.IsActive, t.CallNotes, 0 AS IsLibraryTool
FROM dbo.AppAgentToolRegister t
WHERE t.SkillKey=@SkillKey AND t.IsActive=1
UNION ALL
SELECT t.LibraryToolId, t.LibraryKey, t.ToolName, t.ToolDescription, t.ParameterSchemaJson,
       t.ToolType, t.ToolConfig, t.IsActive, t.CallNotes, 1 AS IsLibraryTool
FROM dbo.AppAgentLibraryTool t
INNER JOIN dbo.AppAgentLibrarySubscription s ON t.LibraryKey=s.LibraryKey
INNER JOIN dbo.AppAgentSkillSet k ON k.AgentID = s.AgentID
WHERE k.AgentCode=@SkillKey AND t.IsActive=1
ORDER BY IsLibraryTool, ToolRegisterId",
                new List<DbParameter> { P(fixture, "@SkillKey", skillKey.Trim()) });

            // Agent-owned tools come first (IsLibraryTool=0); dedup by ToolName — agent wins on collision.
            var rows = MapAll(dt);

            // Built-in App Builder owns transaction operations as well as the initial hierarchy.
            // Resolve from active library registrations so execution and handoff inventory agree.
            if (App.BL.AIAgent.GenericAgent.BuilderCommandCapabilities.Applies(skillKey))
                rows.AddRange(App.BL.AIAgent.GenericAgent.BuilderCommandCapabilities.Select(GetAllActiveLibraryTools(fixture)));

            // Drop library tools this agent has excluded. Library rows carry the LibraryKey in SkillKey
            // (agent-owned rows carry the agent key, which is never a library key in practice).
            var excluded = AppAgentToolExclusionBL.GetBySkillKey(skillKey, fixture);
            if (excluded.Count > 0)
            {
                var blocked = new System.Collections.Generic.HashSet<string>(
                    excluded
                        .Where(e => !AppAgentToolExclusionBL.IsNeverExclude(e.LibraryKey, e.ToolName))
                        .Select(e => e.LibraryKey + "\u0001" + e.ToolName), StringComparer.OrdinalIgnoreCase);
                rows = rows.Where(r => string.Equals(r.SkillKey, skillKey.Trim(), StringComparison.OrdinalIgnoreCase)
                                       || !blocked.Contains(r.SkillKey + "\u0001" + r.ToolName)).ToList();
            }

            var seen = new System.Collections.Generic.HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var result = new List<AppAgentToolRegisterDto>();
            foreach (var r in rows)
                if (seen.Add(r.ToolName))
                    result.Add(r);
            return result;
        }

        // Controller-facing aliases (accept explicit dsId, bypass ServerContext)
        public static List<AppAgentToolRegisterDto> GetToolsBySkillKey(int dataSourceId, string skillKey)
            => GetBySkillKey(skillKey, dataSourceId);

        public static bool UpsertTool(int dataSourceId, AppAgentToolRegisterDto dto)
        {
            if (dto == null) return false;
            var fixture = AppCacheManagerBL.GetOneDatabaseFixture(dataSourceId);
            if (fixture == null) return false;
            if (dto.Id > 0)
            {
                fixture.ExecuteNonQueryResult(
                    @"UPDATE dbo.AppAgentToolRegister SET
                        SkillKey=@SkillKey, ToolName=@ToolName, ToolDescription=@Description,
                        ParameterSchemaJson=@ParameterSchemaJson, ToolType=@ToolType,
                        ToolConfig=@ToolConfig, IsActive=@IsActive, CallNotes=@CallNotes
                      WHERE ToolRegisterId=@Id",
                    UpsertParams(fixture, dto));
                return true;
            }

            var existing = fixture.RetriveDataTable(
                @"SELECT TOP 1 ToolRegisterId FROM dbo.AppAgentToolRegister
                  WHERE SkillKey=@SkillKey AND ToolName=@ToolName",
                new List<DbParameter>
                {
                    P(fixture, "@SkillKey", dto.SkillKey ?? ""),
                    P(fixture, "@ToolName", dto.ToolName ?? ""),
                });
            if (existing != null && existing.Rows.Count > 0)
            {
                var existingId = Convert.ToInt32(existing.Rows[0]["ToolRegisterId"]);
                var updateDto = dto with { Id = existingId };
                fixture.ExecuteNonQueryResult(
                    @"UPDATE dbo.AppAgentToolRegister SET
                        ToolDescription=@Description,
                        ParameterSchemaJson=@ParameterSchemaJson, ToolType=@ToolType,
                        ToolConfig=@ToolConfig, IsActive=@IsActive, CallNotes=@CallNotes
                      WHERE ToolRegisterId=@Id",
                    UpsertParams(fixture, updateDto));
                return true;
            }

            fixture.ExecuteNonQueryResult(
                @"INSERT INTO dbo.AppAgentToolRegister
                    (SkillKey, ToolName, ToolDescription, ParameterSchemaJson, ToolType, ToolConfig, IsActive, CallNotes)
                  VALUES (@SkillKey, @ToolName, @Description, @ParameterSchemaJson, @ToolType, @ToolConfig, @IsActive, @CallNotes)",
                UpsertParams(fixture, dto));
            return true;
        }

        public static bool DeleteTool(int dataSourceId, int id)
        {
            if (id <= 0) return false;
            var fixture = AppCacheManagerBL.GetOneDatabaseFixture(dataSourceId);
            if (fixture == null) return false;
            fixture.ExecuteNonQueryResult(
                "DELETE FROM dbo.AppAgentToolRegister WHERE ToolRegisterId=@Id",
                new List<DbParameter> { P(fixture, "@Id", id) });
            return true;
        }

        public static int Upsert(AppAgentToolRegisterDto dto)
        {
            if (dto == null) return 0;
            var fixture = GetFixture();
            if (fixture == null) return 0;

            if (dto.Id > 0)
            {
                fixture.ExecuteNonQueryResult(
                    @"UPDATE dbo.AppAgentToolRegister SET
                        SkillKey=@SkillKey, ToolName=@ToolName, ToolDescription=@Description,
                        ParameterSchemaJson=@ParameterSchemaJson, ToolType=@ToolType,
                        ToolConfig=@ToolConfig, IsActive=@IsActive, CallNotes=@CallNotes
                      WHERE ToolRegisterId=@Id",
                    UpsertParams(fixture, dto));
                return dto.Id;
            }

            // Id=0: update existing SkillKey+ToolName row instead of inserting a duplicate.
            var existing = fixture.RetriveDataTable(
                @"SELECT TOP 1 ToolRegisterId FROM dbo.AppAgentToolRegister
                  WHERE SkillKey=@SkillKey AND ToolName=@ToolName",
                new List<DbParameter>
                {
                    P(fixture, "@SkillKey", dto.SkillKey ?? ""),
                    P(fixture, "@ToolName", dto.ToolName ?? ""),
                });
            if (existing != null && existing.Rows.Count > 0)
            {
                var existingId = Convert.ToInt32(existing.Rows[0]["ToolRegisterId"]);
                var updateDto = dto with { Id = existingId };
                fixture.ExecuteNonQueryResult(
                    @"UPDATE dbo.AppAgentToolRegister SET
                        ToolDescription=@Description,
                        ParameterSchemaJson=@ParameterSchemaJson, ToolType=@ToolType,
                        ToolConfig=@ToolConfig, IsActive=@IsActive, CallNotes=@CallNotes
                      WHERE ToolRegisterId=@Id",
                    UpsertParams(fixture, updateDto));
                return existingId;
            }

            var dt = fixture.RetriveDataTable(
                @"INSERT INTO dbo.AppAgentToolRegister
                    (SkillKey, ToolName, ToolDescription, ParameterSchemaJson, ToolType, ToolConfig, IsActive, CallNotes)
                  OUTPUT INSERTED.ToolRegisterId
                  VALUES (@SkillKey, @ToolName, @Description, @ParameterSchemaJson, @ToolType, @ToolConfig, @IsActive, @CallNotes)",
                UpsertParams(fixture, dto));

            if (dt != null && dt.Rows.Count > 0)
                return Convert.ToInt32(dt.Rows[0][0]);
            return 0;
        }

        public static bool Delete(int id)
        {
            if (id <= 0) return false;
            var fixture = GetFixture();
            if (fixture == null) return false;

            fixture.ExecuteNonQueryResult(
                "DELETE FROM dbo.AppAgentToolRegister WHERE ToolRegisterId=@Id",
                new List<DbParameter> { P(fixture, "@Id", id) });
            return true;
        }

        public static bool SetActive(int id, bool active)
        {
            if (id <= 0) return false;
            var fixture = GetFixture();
            if (fixture == null) return false;

            fixture.ExecuteNonQueryResult(
                "UPDATE dbo.AppAgentToolRegister SET IsActive=@IsActive WHERE ToolRegisterId=@Id",
                new List<DbParameter>
                {
                    P(fixture, "@IsActive", active),
                    P(fixture, "@Id",       id)
                });
            return true;
        }

        private static List<AppAgentToolRegisterDto> MapAll(DataTable dt)
        {
            var result = new List<AppAgentToolRegisterDto>();
            if (dt == null) return result;
            foreach (DataRow row in dt.Rows)
                result.Add(Map(row));
            return result;
        }

        private static AppAgentToolRegisterDto Map(DataRow row)
        {
            return new AppAgentToolRegisterDto(
                Id:                  Convert.ToInt32(row["ToolRegisterId"]),
                SkillKey:            row["SkillKey"] as string ?? "",
                ToolName:            row["ToolName"] as string ?? "",
                Description:         row["ToolDescription"] as string ?? "",
                ParameterSchemaJson: row["ParameterSchemaJson"] as string ?? "",
                ToolType:            row["ToolType"] as string ?? "BuiltIn",
                ToolConfig:          row["ToolConfig"] as string ?? "",
                IsActive:            row["IsActive"] != DBNull.Value && Convert.ToBoolean(row["IsActive"]),
                CallNotes:           Col(row, "CallNotes"));
        }

        private static List<DbParameter> UpsertParams(DatabaseSchemaMrg.DatabaseFixture f, AppAgentToolRegisterDto d)
        {
            return new List<DbParameter>
            {
                P(f, "@Id",                  d.Id > 0 ? (object)d.Id : DBNull.Value),
                P(f, "@SkillKey",            d.SkillKey),
                P(f, "@ToolName",            d.ToolName),
                P(f, "@Description",         d.Description),
                P(f, "@ParameterSchemaJson", d.ParameterSchemaJson),
                P(f, "@ToolType",            d.ToolType ?? "BuiltIn"),
                P(f, "@ToolConfig",          d.ToolConfig),
                P(f, "@IsActive",            d.IsActive),
                P(f, "@CallNotes",           (object)d.CallNotes ?? DBNull.Value)
            };
        }

        private static string Col(DataRow row, string name)
        {
            if (row?.Table == null || !row.Table.Columns.Contains(name) || row[name] == DBNull.Value)
                return null;
            return row[name] as string;
        }

        private static DatabaseSchemaMrg.DatabaseFixture GetFixture()
        {
            var id = AppDataSourceRegisterBL.GetDefaultDataSourceRegId();
            if (!id.HasValue) return null;
            return AppCacheManagerBL.GetOneDatabaseFixture(id.Value);
        }

        private static DbParameter P(DatabaseSchemaMrg.DatabaseFixture f, string name, object value)
        {
            var p = f.CreateParameter(name);
            p.Value = value ?? DBNull.Value;
            return p;
        }
    }
}
