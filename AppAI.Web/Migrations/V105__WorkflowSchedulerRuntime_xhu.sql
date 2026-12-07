-- Durable scheduler state for the Windows Service adapter.
-- This migration is applied to each company-master tenant database.
IF OBJECT_ID(N'dbo.AppWorkflowScheduleJob', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.AppWorkflowScheduleJob
    (
        JobId BIGINT IDENTITY(1,1) NOT NULL CONSTRAINT PK_AppWorkflowScheduleJob PRIMARY KEY,
        TenantId INT NOT NULL,
        CompanyId INT NOT NULL,
        WorkflowTransactionId INT NOT NULL,
        WorkflowTransactionRId NVARCHAR(4000) NULL,
        JobName NVARCHAR(2000) NOT NULL,
        JobStatus INT NOT NULL CONSTRAINT DF_AppWorkflowScheduleJob_Status DEFAULT (0),
        ScheduleType INT NOT NULL,
        StartAtLocal DATETIME2(7) NOT NULL,
        EndAtLocal DATETIME2(7) NULL,
        TimeZoneId NVARCHAR(200) NOT NULL,
        RepeatEvery INT NOT NULL CONSTRAINT DF_AppWorkflowScheduleJob_RepeatEvery DEFAULT (1),
        WeekDaysCsv NVARCHAR(100) NULL,
        MonthDaysCsv NVARCHAR(200) NULL,
        OverlapPolicy INT NOT NULL CONSTRAINT DF_AppWorkflowScheduleJob_OverlapPolicy DEFAULT (0),
        MisfirePolicy INT NOT NULL CONSTRAINT DF_AppWorkflowScheduleJob_MisfirePolicy DEFAULT (0),
        WorkflowRevisionPolicy NVARCHAR(100) NOT NULL CONSTRAINT DF_AppWorkflowScheduleJob_RevisionPolicy DEFAULT (N'LatestPublished'),
        RetryPolicy INT NOT NULL CONSTRAINT DF_AppWorkflowScheduleJob_RetryPolicy DEFAULT (0),
        ParameterSnapshotJson NVARCHAR(MAX) NOT NULL CONSTRAINT DF_AppWorkflowScheduleJob_Parameters DEFAULT (N'{}'),
        RequestedExecutionIdentity NVARCHAR(500) NULL,
        CreatedByUserId INT NULL,
        CreatedByCompanyId INT NULL,
        NextRunAtUtc DATETIME2(7) NULL,
        LastRunAtUtc DATETIME2(7) NULL,
        LeaseId UNIQUEIDENTIFIER NULL,
        LeaseOwner NVARCHAR(200) NULL,
        LeaseUntilUtc DATETIME2(7) NULL,
        CreatedAtUtc DATETIME2(7) NOT NULL CONSTRAINT DF_AppWorkflowScheduleJob_Created DEFAULT (SYSUTCDATETIME()),
        ModifiedAtUtc DATETIME2(7) NOT NULL CONSTRAINT DF_AppWorkflowScheduleJob_Modified DEFAULT (SYSUTCDATETIME()),
        RowVersion ROWVERSION NOT NULL
    );
END
GO

IF COL_LENGTH(N'dbo.AppWorkflowScheduleJob', N'CreatedByUserId') IS NULL
    ALTER TABLE dbo.AppWorkflowScheduleJob ADD CreatedByUserId INT NULL;
GO

IF COL_LENGTH(N'dbo.AppWorkflowScheduleJob', N'CreatedByCompanyId') IS NULL
    ALTER TABLE dbo.AppWorkflowScheduleJob ADD CreatedByCompanyId INT NULL;
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_AppWorkflowScheduleJob_Due' AND object_id = OBJECT_ID(N'dbo.AppWorkflowScheduleJob'))
    CREATE INDEX IX_AppWorkflowScheduleJob_Due ON dbo.AppWorkflowScheduleJob (JobStatus, NextRunAtUtc, LeaseUntilUtc);
GO

IF OBJECT_ID(N'dbo.AppWorkflowRun', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.AppWorkflowRun
    (
        RunId UNIQUEIDENTIFIER NOT NULL CONSTRAINT PK_AppWorkflowRun PRIMARY KEY,
        JobId BIGINT NULL,
        TenantId INT NOT NULL,
        CompanyId INT NOT NULL,
        WorkflowTransactionId INT NOT NULL,
        WorkflowTransactionRId NVARCHAR(4000) NULL,
        TriggerSource INT NOT NULL,
        TriggerOccurrenceId NVARCHAR(200) NULL,
        IdempotencyKey NVARCHAR(500) NOT NULL,
        CorrelationId NVARCHAR(200) NOT NULL,
        Status INT NOT NULL,
        WorkflowRevision NVARCHAR(200) NULL,
        WorkflowHash NVARCHAR(200) NULL,
        RequestedExecutionIdentity NVARCHAR(500) NULL,
        ErrorMessage NVARCHAR(MAX) NULL,
        CreatedAtUtc DATETIME2(7) NOT NULL CONSTRAINT DF_AppWorkflowRun_Created DEFAULT (SYSUTCDATETIME()),
        StartedAtUtc DATETIME2(7) NULL,
        CompletedAtUtc DATETIME2(7) NULL
    );
END
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'UX_AppWorkflowRun_Idempotency' AND object_id = OBJECT_ID(N'dbo.AppWorkflowRun'))
    CREATE UNIQUE INDEX UX_AppWorkflowRun_Idempotency ON dbo.AppWorkflowRun (TenantId, IdempotencyKey);
GO

IF NOT EXISTS (SELECT 1 FROM sys.indexes WHERE name = N'IX_AppWorkflowRun_Job' AND object_id = OBJECT_ID(N'dbo.AppWorkflowRun'))
    CREATE INDEX IX_AppWorkflowRun_Job ON dbo.AppWorkflowRun (JobId, CreatedAtUtc);
GO
