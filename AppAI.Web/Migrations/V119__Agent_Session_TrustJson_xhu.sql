-- V119: Persist Workflow Fill Reuse/Trust markers on AppGenericAgentSession
-- so Trusted Import Setting / DataSet ids survive app restart and multi-instance.
-- Runtime also ensures the column via AppGenericAgentSessionBL.EnsureSchema.

IF OBJECT_ID(N'dbo.AppGenericAgentSession', N'U') IS NOT NULL
   AND COL_LENGTH(N'dbo.AppGenericAgentSession', N'TrustJson') IS NULL
BEGIN
    ALTER TABLE dbo.AppGenericAgentSession ADD TrustJson NVARCHAR(MAX) NULL;
END
GO
