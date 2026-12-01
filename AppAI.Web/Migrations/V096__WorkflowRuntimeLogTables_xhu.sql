-- Workflow run history. These tables are what Start Run, Monitor, and command logs write.
-- Idempotent: a tenant that already has them is left unchanged.
IF OBJECT_ID(N'dbo.AppBatchLog', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.AppBatchLog
    (
        BatchLogId int IDENTITY(1,1) NOT NULL CONSTRAINT PK_AppBatchLog PRIMARY KEY,
        BatchNumber nvarchar(2000) NULL,
        Description nvarchar(4000) NULL,
        TransactionId int NULL,
        TransactionRId nvarchar(4000) NULL,
        SequenceNumber int NULL,
        StartTime datetime NULL,
        EndTime datetime NULL,
        RuntimeFormData nvarchar(max) NULL,
        RuntimeWorkflowNodeTreeData nvarchar(max) NULL,
        ExecutingCommandLogicTreeNodeId nvarchar(2000) NULL,
        WorkflowProgressStatus nvarchar(2000) NULL,
        Notes nvarchar(max) NULL,
        AppCreatedById int NULL,
        AppCreatedDate datetime NULL,
        AppModifiedDate datetime NULL,
        AppModifiedById int NULL,
        AppCreatedByCompanyId int NULL
    );
END
GO

IF OBJECT_ID(N'dbo.AppLogTrack', N'U') IS NULL
BEGIN
    CREATE TABLE dbo.AppLogTrack
    (
        TrackID int IDENTITY(1,1) NOT NULL CONSTRAINT PK_AppLogTrack PRIMARY KEY,
        Catalogue nvarchar(4000) NULL,
        Description nvarchar(4000) NULL,
        StatusCode nvarchar(4000) NULL,
        Message nvarchar(max) NULL,
        OtherInfo nvarchar(max) NULL,
        LogDate datetime NULL,
        CommandId int NULL,
        TransactionId int NULL,
        TransactionRId nvarchar(4000) NULL,
        BatchNumber nvarchar(2000) NULL,
        TransactionName nvarchar(2000) NULL,
        CommandLogicTreeNodeId nvarchar(2000) NULL,
        AppCreatedById int NULL,
        AppCreatedDate datetime NULL,
        AppModifiedDate datetime NULL,
        AppModifiedById int NULL,
        AppCreatedByCompanyId int NULL
    );
END
GO
