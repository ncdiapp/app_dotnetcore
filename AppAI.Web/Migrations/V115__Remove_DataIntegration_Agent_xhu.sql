-- V115: Remove Data Integration Agent from Agent Management only
-- (AgentCode = data-integration). Keeps CursorCloudAgent runtime tables/skills
-- and shared libraries platform-data-integration-config / data-analyze.
-- Idempotent.
-- Note: AppAgentSkillSet.SkillKey was renamed to AgentCode in V066 — do not reference SkillKey
-- in the same batch (SQL Server validates all branches at compile time).

SET NOCOUNT ON;

DECLARE @AgentCode nvarchar(100) = N'data-integration';
DECLARE @AgentId int = NULL;

IF OBJECT_ID(N'dbo.AppAgentSkillSet', N'U') IS NOT NULL
   AND COL_LENGTH(N'dbo.AppAgentSkillSet', N'AgentCode') IS NOT NULL
    SELECT @AgentId = AgentID FROM dbo.AppAgentSkillSet WHERE AgentCode = @AgentCode;

/* ── Child-Agent links (no ON DELETE CASCADE) ─────────────────────────────── */
IF OBJECT_ID(N'dbo.AppAgentChildMapping', N'U') IS NOT NULL AND @AgentId IS NOT NULL
BEGIN
    DELETE FROM dbo.AppAgentChildMapping
    WHERE ParentAgentId = @AgentId OR ChildAgentId = @AgentId;
END
GO

DECLARE @AgentCode nvarchar(100) = N'data-integration';

/* ── Legacy agent-owned tools (pre-library or leftover) ────────────────────── */
IF OBJECT_ID(N'dbo.AppAgentToolRegister', N'U') IS NOT NULL
   AND COL_LENGTH(N'dbo.AppAgentToolRegister', N'SkillKey') IS NOT NULL
BEGIN
    EXEC sp_executesql
        N'DELETE FROM dbo.AppAgentToolRegister WHERE SkillKey = @Code',
        N'@Code nvarchar(100)',
        @Code = @AgentCode;
END
GO

/* ── SkillSet row (cascades subscriptions, exclusions, history, generic sessions, memory)
   Does NOT drop CursorCloudAgentSession or AppAISkill — BL / standalone UI still use them. */
IF OBJECT_ID(N'dbo.AppAgentSkillSet', N'U') IS NOT NULL
   AND COL_LENGTH(N'dbo.AppAgentSkillSet', N'AgentCode') IS NOT NULL
BEGIN
    DELETE FROM dbo.AppAgentSkillSet WHERE AgentCode = N'data-integration';
END
GO
