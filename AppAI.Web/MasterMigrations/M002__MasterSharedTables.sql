-- ============================================================
-- M002: master copies of tables that the tenant V### scripts also create
-- (5 tables, identical definitions). Apply ONLY in SplitDatabase mode.
-- In SingleDatabase mode the tenant scripts already created them; running
-- this script there fails with "already an object named ...".
-- Generated (SMO) from the dev AppMasterDB on 2026-12-13.
-- ============================================================
-- ===== AppBatchLog =====
SET ANSI_NULLS ON
SET QUOTED_IDENTIFIER ON
CREATE TABLE [dbo].[AppBatchLog](
	[BatchLogId] [int] IDENTITY(1,1) NOT NULL,
	[BatchNumber] [nvarchar](2000) NULL,
	[Description] [nvarchar](4000) NULL,
	[TransactionId] [int] NULL,
	[TransactionRId] [nvarchar](4000) NULL,
	[SequenceNumber] [int] NULL,
	[StartTime] [datetime] NULL,
	[EndTime] [datetime] NULL,
	[RuntimeFormData] [nvarchar](max) NULL,
	[RuntimeWorkflowNodeTreeData] [nvarchar](max) NULL,
	[ExecutingCommandLogicTreeNodeId] [nvarchar](2000) NULL,
	[WorkflowProgressStatus] [nvarchar](2000) NULL,
	[Notes] [nvarchar](max) NULL,
	[AppCreatedById] [int] NULL,
	[AppCreatedDate] [datetime] NULL,
	[AppModifiedDate] [datetime] NULL,
	[AppModifiedById] [int] NULL,
	[AppCreatedByCompanyId] [int] NULL,
 CONSTRAINT [PK_AppBatchLog] PRIMARY KEY CLUSTERED 
(
	[BatchLogId] ASC
)WITH (PAD_INDEX = OFF, STATISTICS_NORECOMPUTE = OFF, IGNORE_DUP_KEY = OFF, ALLOW_ROW_LOCKS = ON, ALLOW_PAGE_LOCKS = ON, OPTIMIZE_FOR_SEQUENTIAL_KEY = OFF) ON [PRIMARY]
) ON [PRIMARY] TEXTIMAGE_ON [PRIMARY]

GO
-- ===== AppBusinessPartnerInviteUser =====
SET ANSI_NULLS ON
SET QUOTED_IDENTIFIER ON
CREATE TABLE [dbo].[AppBusinessPartnerInviteUser](
	[ParternerInvitedUserId] [int] IDENTITY(1,1) NOT NULL,
	[AppBusinessPartnerId] [int] NULL,
	[UserId] [int] NULL,
	[AppCreatedById] [int] NULL,
	[AppCreatedDate] [datetime] NULL,
	[AppModifiedDate] [datetime] NULL,
	[AppModifiedById] [int] NULL,
	[AppCompanyId] [int] NULL,
	[AppCreatedByCompanyId] [int] NULL,
	[EmInvitedUserType] [int] NULL,
 CONSTRAINT [PK_AppBusinessPartnerInviteUser] PRIMARY KEY CLUSTERED 
(
	[ParternerInvitedUserId] ASC
)WITH (PAD_INDEX = OFF, STATISTICS_NORECOMPUTE = OFF, IGNORE_DUP_KEY = OFF, ALLOW_ROW_LOCKS = ON, ALLOW_PAGE_LOCKS = ON, OPTIMIZE_FOR_SEQUENTIAL_KEY = OFF) ON [PRIMARY]
) ON [PRIMARY]

CREATE NONCLUSTERED INDEX [IX_AppBPInviteUser_CreatedByCompany] ON [dbo].[AppBusinessPartnerInviteUser]
(
	[AppCreatedByCompanyId] ASC
)WITH (PAD_INDEX = OFF, STATISTICS_NORECOMPUTE = OFF, SORT_IN_TEMPDB = OFF, DROP_EXISTING = OFF, ONLINE = OFF, ALLOW_ROW_LOCKS = ON, ALLOW_PAGE_LOCKS = ON, OPTIMIZE_FOR_SEQUENTIAL_KEY = OFF) ON [PRIMARY]
CREATE NONCLUSTERED INDEX [IX_AppBPInviteUser_UserId] ON [dbo].[AppBusinessPartnerInviteUser]
(
	[UserId] ASC
)WITH (PAD_INDEX = OFF, STATISTICS_NORECOMPUTE = OFF, SORT_IN_TEMPDB = OFF, DROP_EXISTING = OFF, ONLINE = OFF, ALLOW_ROW_LOCKS = ON, ALLOW_PAGE_LOCKS = ON, OPTIMIZE_FOR_SEQUENTIAL_KEY = OFF) ON [PRIMARY]
GO
-- ===== AppBusinessPartnerInviteUserChildUser =====
SET ANSI_NULLS ON
SET QUOTED_IDENTIFIER ON
CREATE TABLE [dbo].[AppBusinessPartnerInviteUserChildUser](
	[Id] [int] IDENTITY(1,1) NOT NULL,
	[ParternerInvitedUserId] [int] NULL,
	[ChildUserId] [int] NULL,
	[AppCreatedDate] [datetime] NULL,
 CONSTRAINT [PK_AppBPInviteUserChildUser] PRIMARY KEY CLUSTERED 
(
	[Id] ASC
)WITH (PAD_INDEX = OFF, STATISTICS_NORECOMPUTE = OFF, IGNORE_DUP_KEY = OFF, ALLOW_ROW_LOCKS = ON, ALLOW_PAGE_LOCKS = ON, OPTIMIZE_FOR_SEQUENTIAL_KEY = OFF) ON [PRIMARY]
) ON [PRIMARY]

ALTER TABLE [dbo].[AppBusinessPartnerInviteUserChildUser]  WITH CHECK ADD  CONSTRAINT [FK_AppBPInviteChildUser_InviteUser] FOREIGN KEY([ParternerInvitedUserId])
REFERENCES [dbo].[AppBusinessPartnerInviteUser] ([ParternerInvitedUserId])
ALTER TABLE [dbo].[AppBusinessPartnerInviteUserChildUser] CHECK CONSTRAINT [FK_AppBPInviteChildUser_InviteUser]
GO
-- ===== AppLogTrack =====
SET ANSI_NULLS ON
SET QUOTED_IDENTIFIER ON
CREATE TABLE [dbo].[AppLogTrack](
	[TrackID] [int] IDENTITY(1,1) NOT NULL,
	[Catalogue] [nvarchar](4000) NULL,
	[Description] [nvarchar](4000) NULL,
	[StatusCode] [nvarchar](4000) NULL,
	[Message] [nvarchar](max) NULL,
	[OtherInfo] [nvarchar](max) NULL,
	[LogDate] [datetime] NULL,
	[CommandId] [int] NULL,
	[TransactionId] [int] NULL,
	[TransactionRId] [nvarchar](4000) NULL,
	[BatchNumber] [nvarchar](2000) NULL,
	[TransactionName] [nvarchar](2000) NULL,
	[CommandLogicTreeNodeId] [nvarchar](2000) NULL,
	[AppCreatedById] [int] NULL,
	[AppCreatedDate] [datetime] NULL,
	[AppModifiedDate] [datetime] NULL,
	[AppModifiedById] [int] NULL,
	[AppCreatedByCompanyId] [int] NULL,
 CONSTRAINT [PK_AppLogTrack] PRIMARY KEY CLUSTERED 
(
	[TrackID] ASC
)WITH (PAD_INDEX = OFF, STATISTICS_NORECOMPUTE = OFF, IGNORE_DUP_KEY = OFF, ALLOW_ROW_LOCKS = ON, ALLOW_PAGE_LOCKS = ON, OPTIMIZE_FOR_SEQUENTIAL_KEY = OFF) ON [PRIMARY]
) ON [PRIMARY] TEXTIMAGE_ON [PRIMARY]

GO
-- ===== AppSystemSetting =====
SET ANSI_NULLS ON
SET QUOTED_IDENTIFIER ON
CREATE TABLE [dbo].[AppSystemSetting](
	[SetupId] [int] IDENTITY(1,1) NOT NULL,
	[SetupCode] [varchar](100) NOT NULL,
	[SetupValue] [nvarchar](max) NULL,
	[Description] [nvarchar](500) NULL,
 CONSTRAINT [PK_AppSystemSetting] PRIMARY KEY CLUSTERED 
(
	[SetupId] ASC
)WITH (PAD_INDEX = OFF, STATISTICS_NORECOMPUTE = OFF, IGNORE_DUP_KEY = OFF, ALLOW_ROW_LOCKS = ON, ALLOW_PAGE_LOCKS = ON, OPTIMIZE_FOR_SEQUENTIAL_KEY = OFF) ON [PRIMARY],
 CONSTRAINT [UQ_AppSystemSetting_SetupCode] UNIQUE NONCLUSTERED 
(
	[SetupCode] ASC
)WITH (PAD_INDEX = OFF, STATISTICS_NORECOMPUTE = OFF, IGNORE_DUP_KEY = OFF, ALLOW_ROW_LOCKS = ON, ALLOW_PAGE_LOCKS = ON, OPTIMIZE_FOR_SEQUENTIAL_KEY = OFF) ON [PRIMARY]
) ON [PRIMARY] TEXTIMAGE_ON [PRIMARY]

GO
