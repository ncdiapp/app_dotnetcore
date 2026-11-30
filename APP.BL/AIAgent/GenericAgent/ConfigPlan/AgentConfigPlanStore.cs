using System;
using System.Collections.Generic;
using System.Collections.Concurrent;
using System.Data;
using System.Data.Common;
using System.Linq;
using App.BL.AIAgent.GenericAgent.WorkflowConfig;
using APP.Framework;

namespace App.BL.AIAgent.GenericAgent.ConfigPlan
{
    public static class ConfigPlanStatus
    {
        public const string Planned = "planned";
        public const string Applying = "applying";
        public const string Applied = "applied";
        /// <summary>Some sub-operations were written, then a later one failed. Resumable (idempotent).</summary>
        public const string Partial = "partial";
        public const string Failed = "failed";
        public const string Declined = "declined";
        public const string Superseded = "superseded";
    }

    /// <summary>One immutable configuration plan (design §14.2). Only metadata + the declarative operations are stored.</summary>
    public sealed class AgentConfigPlanRow
    {
        public string PlanRef { get; set; }
        public string SkillKey { get; set; }
        public int UserId { get; set; }
        public string ObjectKind { get; set; }
        public int ObjectId { get; set; }
        public string BaseRevision { get; set; }
        public string PlanHash { get; set; }
        /// <summary>Canonical JSON of the declarative operations (covered by <see cref="PlanHash"/>).</summary>
        public string PlanJson { get; set; }
        /// <summary>Human-readable preview that was shown to the user (informational, not hashed).</summary>
        public string PreviewJson { get; set; }
        public string Status { get; set; }
        /// <summary>key → real id for objects already created by an interrupted apply (idempotent resume).</summary>
        public string CreatedIdsJson { get; set; }
        public string ResultJson { get; set; }
        public DateTime CreatedAt { get; set; }
        public DateTime ExpiresAt { get; set; }
        public DateTime? ConfirmedAt { get; set; }
        public int? ConfirmedByUserId { get; set; }
        public DateTime? AppliedAt { get; set; }
    }

    /// <summary>
    /// Tenant-DB store for configuration plans. Mirrors migration V095; the table is also ensured once per data source
    /// so a tenant that has not run the migration yet keeps working (same approach as the memory tables).
    /// </summary>
    public static class AgentConfigPlanStore
    {
        public static readonly TimeSpan PlanLifetime = TimeSpan.FromHours(24);
        private static readonly ConcurrentDictionary<int, bool> Ensured = new();

        private const string SchemaSql = @"
IF OBJECT_ID(N'dbo.AppAgentConfigPlan', N'U') IS NULL
CREATE TABLE dbo.AppAgentConfigPlan
(
    PlanRef           NVARCHAR(40)  NOT NULL CONSTRAINT PK_AppAgentConfigPlan PRIMARY KEY,
    SkillKey          NVARCHAR(100) NOT NULL,
    UserId            INT           NOT NULL,
    ObjectKind        NVARCHAR(40)  NOT NULL,
    ObjectId          INT           NOT NULL,
    BaseRevision      NVARCHAR(64)  NOT NULL,
    PlanHash          NVARCHAR(64)  NOT NULL,
    PlanJson          NVARCHAR(MAX) NOT NULL,
    PreviewJson       NVARCHAR(MAX) NULL,
    Status            NVARCHAR(20)  NOT NULL,
    CreatedIdsJson    NVARCHAR(MAX) NULL,
    ResultJson        NVARCHAR(MAX) NULL,
    CreatedAt         DATETIME2     NOT NULL CONSTRAINT DF_AppAgentConfigPlan_CreatedAt DEFAULT GETUTCDATE(),
    ExpiresAt         DATETIME2     NOT NULL,
    ConfirmedAt       DATETIME2     NULL,
    ConfirmedByUserId INT           NULL,
    AppliedAt         DATETIME2     NULL
);
IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_AppAgentConfigPlan_Object' AND object_id = OBJECT_ID(N'dbo.AppAgentConfigPlan'))
CREATE INDEX IX_AppAgentConfigPlan_Object ON dbo.AppAgentConfigPlan (ObjectKind, ObjectId, Status);";

        private const string Columns =
            "PlanRef, SkillKey, UserId, ObjectKind, ObjectId, BaseRevision, PlanHash, PlanJson, PreviewJson, Status, CreatedIdsJson, ResultJson, CreatedAt, ExpiresAt, ConfirmedAt, ConfirmedByUserId, AppliedAt";

        /// <summary>Content hash binding the plan to its identity, target object, base revision and exact operations.</summary>
        public static string ComputeHash(string planRef, string skillKey, int userId, string objectKind, int objectId, string baseRevision, string planJson)
            => WorkflowRevision.Sha256Hex($"{planRef}|{skillKey}|{userId}|{objectKind}|{objectId}|{baseRevision}|{planJson}");

        public static string NewPlanRef() => "plan-" + Guid.NewGuid().ToString("N").Substring(0, 20);

        public static bool Insert(AgentConfigPlanRow row, int dataSourceId, out string error)
        {
            error = null;
            try
            {
                var f = Fixture(dataSourceId);
                if (f == null) { error = "Tenant database is not available."; return false; }
                // Older, still-open plans for the same object are no longer applicable once a newer one is built.
                f.ExecuteNonQueryResult(
                    "UPDATE dbo.AppAgentConfigPlan SET Status=@Sup WHERE ObjectKind=@K AND ObjectId=@O AND UserId=@U AND Status IN (@P)",
                    Params(f, ("@Sup", ConfigPlanStatus.Superseded), ("@K", row.ObjectKind), ("@O", row.ObjectId), ("@U", row.UserId), ("@P", ConfigPlanStatus.Planned)));
                f.ExecuteNonQueryResult(
                    $"INSERT INTO dbo.AppAgentConfigPlan ({Columns}) VALUES (@PlanRef,@SkillKey,@UserId,@ObjectKind,@ObjectId,@BaseRevision,@PlanHash,@PlanJson,@PreviewJson,@Status,@CreatedIdsJson,@ResultJson,@CreatedAt,@ExpiresAt,@ConfirmedAt,@ConfirmedByUserId,@AppliedAt)",
                    Params(f,
                        ("@PlanRef", row.PlanRef), ("@SkillKey", row.SkillKey), ("@UserId", row.UserId), ("@ObjectKind", row.ObjectKind),
                        ("@ObjectId", row.ObjectId), ("@BaseRevision", row.BaseRevision), ("@PlanHash", row.PlanHash), ("@PlanJson", row.PlanJson),
                        ("@PreviewJson", row.PreviewJson), ("@Status", row.Status), ("@CreatedIdsJson", row.CreatedIdsJson), ("@ResultJson", row.ResultJson),
                        ("@CreatedAt", row.CreatedAt), ("@ExpiresAt", row.ExpiresAt), ("@ConfirmedAt", row.ConfirmedAt),
                        ("@ConfirmedByUserId", row.ConfirmedByUserId), ("@AppliedAt", row.AppliedAt)));
                return true;
            }
            catch (Exception ex)
            {
                NLog.LogManager.GetCurrentClassLogger().Error(ex, "AgentConfigPlanStore.Insert");
                error = "Could not store the plan: " + ex.Message;
                return false;
            }
        }

        public static AgentConfigPlanRow Get(string planRef, int dataSourceId)
        {
            if (string.IsNullOrWhiteSpace(planRef)) return null;
            try
            {
                var f = Fixture(dataSourceId);
                if (f == null) return null;
                var dt = f.RetriveDataTable($"SELECT {Columns} FROM dbo.AppAgentConfigPlan WHERE PlanRef=@R", Params(f, ("@R", planRef.Trim())));
                if (dt == null || dt.Rows.Count == 0) return null;
                return Map(dt.Rows[0]);
            }
            catch (Exception ex)
            {
                NLog.LogManager.GetCurrentClassLogger().Error(ex, "AgentConfigPlanStore.Get");
                return null;
            }
        }

        /// <summary>Atomic compare-and-set; returns false when the plan is not in one of <paramref name="fromStatuses"/> (e.g. concurrent apply).</summary>
        public static bool TryTransition(string planRef, int dataSourceId, string toStatus, params string[] fromStatuses)
        {
            try
            {
                var f = Fixture(dataSourceId);
                if (f == null) return false;
                var ps = new List<(string, object)> { ("@R", planRef), ("@To", toStatus) };
                var names = new List<string>();
                for (int i = 0; i < fromStatuses.Length; i++) { names.Add("@F" + i); ps.Add(("@F" + i, fromStatuses[i])); }
                var n = f.ExecuteNonQueryResult(
                    $"UPDATE dbo.AppAgentConfigPlan SET Status=@To WHERE PlanRef=@R AND Status IN ({string.Join(",", names)})",
                    Params(f, ps.ToArray()));
                return n > 0;
            }
            catch (Exception ex)
            {
                NLog.LogManager.GetCurrentClassLogger().Error(ex, "AgentConfigPlanStore.TryTransition");
                return false;
            }
        }

        public static void SaveProgress(string planRef, int dataSourceId, string status, string createdIdsJson, string resultJson,
            bool markConfirmed = false, int? confirmedByUserId = null, bool markApplied = false)
        {
            try
            {
                var f = Fixture(dataSourceId);
                if (f == null) return;
                f.ExecuteNonQueryResult(
                    @"UPDATE dbo.AppAgentConfigPlan
                      SET Status=@S,
                          CreatedIdsJson=COALESCE(@C, CreatedIdsJson),
                          ResultJson=COALESCE(@Res, ResultJson),
                          ConfirmedAt=CASE WHEN @Conf=1 AND ConfirmedAt IS NULL THEN GETUTCDATE() ELSE ConfirmedAt END,
                          ConfirmedByUserId=CASE WHEN @Conf=1 AND ConfirmedByUserId IS NULL THEN @CBy ELSE ConfirmedByUserId END,
                          AppliedAt=CASE WHEN @App=1 THEN GETUTCDATE() ELSE AppliedAt END
                      WHERE PlanRef=@R",
                    Params(f, ("@S", status), ("@C", createdIdsJson), ("@Res", resultJson), ("@Conf", markConfirmed ? 1 : 0),
                        ("@CBy", confirmedByUserId), ("@App", markApplied ? 1 : 0), ("@R", planRef)));
            }
            catch (Exception ex)
            {
                NLog.LogManager.GetCurrentClassLogger().Error(ex, "AgentConfigPlanStore.SaveProgress");
            }
        }

        // ── plumbing ───────────────────────────────────────────────────────────

        private static DatabaseSchemaMrg.DatabaseFixture Fixture(int dataSourceId)
        {
            var id = dataSourceId > 0 ? dataSourceId : AppDataSourceRegisterBL.GetDefaultDataSourceRegId();
            if (!id.HasValue || id.Value <= 0) return null;
            var fixture = AppCacheManagerBL.GetOneDatabaseFixture(id.Value);
            if (fixture != null && !Ensured.ContainsKey(id.Value))
            {
                try { fixture.ExecuteNonQueryResult(SchemaSql, new List<DbParameter>()); Ensured[id.Value] = true; }
                catch (Exception ex) { NLog.LogManager.GetCurrentClassLogger().Error(ex, "AgentConfigPlanStore.EnsureSchema ds={0}", id.Value); }
            }
            return fixture;
        }

        private static List<DbParameter> Params(DatabaseSchemaMrg.DatabaseFixture f, params (string Name, object Value)[] items)
        {
            var list = new List<DbParameter>(items.Length);
            foreach (var (name, value) in items)
            {
                var p = f.CreateParameter(name);
                p.Value = value ?? DBNull.Value;
                list.Add(p);
            }
            return list;
        }

        private static AgentConfigPlanRow Map(DataRow r) => new()
        {
            PlanRef = Str(r, "PlanRef"),
            SkillKey = Str(r, "SkillKey"),
            UserId = Convert.ToInt32(r["UserId"]),
            ObjectKind = Str(r, "ObjectKind"),
            ObjectId = Convert.ToInt32(r["ObjectId"]),
            BaseRevision = Str(r, "BaseRevision"),
            PlanHash = Str(r, "PlanHash"),
            PlanJson = Str(r, "PlanJson"),
            PreviewJson = Str(r, "PreviewJson"),
            Status = Str(r, "Status"),
            CreatedIdsJson = Str(r, "CreatedIdsJson"),
            ResultJson = Str(r, "ResultJson"),
            CreatedAt = Convert.ToDateTime(r["CreatedAt"]),
            ExpiresAt = Convert.ToDateTime(r["ExpiresAt"]),
            ConfirmedAt = r["ConfirmedAt"] == DBNull.Value ? null : Convert.ToDateTime(r["ConfirmedAt"]),
            ConfirmedByUserId = r["ConfirmedByUserId"] == DBNull.Value ? null : Convert.ToInt32(r["ConfirmedByUserId"]),
            AppliedAt = r["AppliedAt"] == DBNull.Value ? null : Convert.ToDateTime(r["AppliedAt"])
        };

        private static string Str(DataRow r, string col) => r[col] == DBNull.Value ? null : Convert.ToString(r[col]);
    }
}

