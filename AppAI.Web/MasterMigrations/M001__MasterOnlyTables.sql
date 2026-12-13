-- ============================================================
-- M001: AppMasterDB baseline — tables that exist ONLY in the master database.
-- Generated (SMO) from the dev AppMasterDB on 2026-12-13; column-for-column
-- identical to it (13 tables). Run against a blank AppMasterDB, or the
-- database that is both master and tenant in SingleDatabase mode (after the
-- tenant V### scripts). Not idempotent: the migration runner records it once.
-- Existing installs must be marked as applied without running it.
-- ============================================================
-- ===== AppBackupLog =====
SET ANSI_NULLS ON
SET QUOTED_IDENTIFIER ON
CREATE TABLE [dbo].[AppBackupLog](
	[BackupName] [nvarchar](500) NULL,
	[StartBackupTime] [datetime] NULL
) ON [PRIMARY]

GO
-- ===== AppCompany =====
SET ANSI_NULLS ON
SET QUOTED_IDENTIFIER ON
CREATE TABLE [dbo].[AppCompany](
	[AppCompanyID] [int] IDENTITY(1,1) NOT NULL,
	[Code] [nvarchar](50) NULL,
	[ShortName] [nvarchar](200) NULL,
	[FullName] [nvarchar](500) NULL,
	[RegistrationNumber] [nvarchar](50) NULL,
	[ValueAddedTaxID] [nvarchar](50) NULL,
	[Adress1] [nvarchar](200) NULL,
	[Adress2] [nvarchar](200) NULL,
	[Adress3] [nvarchar](200) NULL,
	[City] [nvarchar](50) NULL,
	[Language] [nvarchar](50) NULL,
	[State] [nvarchar](50) NULL,
	[PostCode] [nvarchar](20) NULL,
	[Country] [nvarchar](20) NULL,
	[Status] [nvarchar](10) NULL,
	[CurrencyCode] [nvarchar](10) NULL,
	[ContactPhone] [nvarchar](20) NULL,
	[ContactName] [nvarchar](20) NULL,
	[ContactFax] [nvarchar](20) NULL,
	[ParentCompayID] [int] NULL,
	[AppCreatedByID] [int] NULL,
	[AppCreatedDate] [datetime] NULL,
	[AppModifiedDate] [datetime] NULL,
	[AppModifiedByID] [int] NULL,
	[EmApplicationVersionEdition] [int] NULL,
	[AppCreatedByCompanyID] [int] NULL,
	[GlobalGuid] [uniqueidentifier] NULL,
	[CompanyDomainIdentityToken] [nvarchar](500) NULL,
	[OtherSettings] [nvarchar](max) NULL,
 CONSTRAINT [PK_AppCompany] PRIMARY KEY CLUSTERED 
(
	[AppCompanyID] ASC
)WITH (PAD_INDEX = OFF, STATISTICS_NORECOMPUTE = OFF, IGNORE_DUP_KEY = OFF, ALLOW_ROW_LOCKS = ON, ALLOW_PAGE_LOCKS = ON, OPTIMIZE_FOR_SEQUENTIAL_KEY = OFF) ON [PRIMARY]
) ON [PRIMARY] TEXTIMAGE_ON [PRIMARY]

GO
-- ===== AppDataSourceRegister =====
SET ANSI_NULLS ON
SET QUOTED_IDENTIFIER ON
CREATE TABLE [dbo].[AppDataSourceRegister](
	[DataSourceID] [int] IDENTITY(1,1) NOT NULL,
	[DataSourceName] [nvarchar](200) NULL,
	[Description] [nvarchar](300) NULL,
	[DataSourceType] [int] NULL,
	[ConnectionString] [nvarchar](1000) NULL,
	[AppCreatedByID] [int] NULL,
	[AppCreatedDate] [datetime] NULL,
	[AppModifiedDate] [datetime] NULL,
	[AppModifiedByID] [int] NULL,
	[DataSourceOwnerCompanyID] [int] NULL,
	[DatabaseName] [nvarchar](100) NULL,
	[IsCompanyMasterDB] [bit] NULL,
	[AppCreatedByCompanyID] [int] NULL,
	[CustomDomain] [nvarchar](255) NULL,
	[DomainToken] [nvarchar](100) NULL,
 CONSTRAINT [PK_AppDataSourceRegister] PRIMARY KEY CLUSTERED 
(
	[DataSourceID] ASC
)WITH (PAD_INDEX = OFF, STATISTICS_NORECOMPUTE = OFF, IGNORE_DUP_KEY = OFF, ALLOW_ROW_LOCKS = ON, ALLOW_PAGE_LOCKS = ON, OPTIMIZE_FOR_SEQUENTIAL_KEY = OFF) ON [PRIMARY]
) ON [PRIMARY]

ALTER TABLE [dbo].[AppDataSourceRegister]  WITH NOCHECK ADD  CONSTRAINT [FK_AppDataSourceRegister_AppCompany] FOREIGN KEY([DataSourceOwnerCompanyID])
REFERENCES [dbo].[AppCompany] ([AppCompanyID])
ALTER TABLE [dbo].[AppDataSourceRegister] CHECK CONSTRAINT [FK_AppDataSourceRegister_AppCompany]
GO
-- ===== AppLanguage =====
SET ANSI_NULLS ON
SET QUOTED_IDENTIFIER ON
CREATE TABLE [dbo].[AppLanguage](
	[LanguageID] [int] IDENTITY(1,1) NOT NULL,
	[Name] [nvarchar](50) NOT NULL,
	[Description] [nvarchar](50) NULL,
	[IsDefault] [bit] NOT NULL,
	[DefaultCultureInfoCode] [nvarchar](50) NULL,
	[SystemTimeStamp] [timestamp] NOT NULL,
	[AppCreatedByID] [int] NULL,
	[AppCreatedDate] [datetime] NULL,
	[AppModifiedDate] [datetime] NULL,
	[AppModifiedByID] [int] NULL,
	[AppCreatedByCompanyID] [int] NULL,
 CONSTRAINT [PK_AppLanguage] PRIMARY KEY CLUSTERED 
(
	[LanguageID] ASC
)WITH (PAD_INDEX = OFF, STATISTICS_NORECOMPUTE = OFF, IGNORE_DUP_KEY = OFF, ALLOW_ROW_LOCKS = ON, ALLOW_PAGE_LOCKS = ON, OPTIMIZE_FOR_SEQUENTIAL_KEY = OFF) ON [PRIMARY]
) ON [PRIMARY]

GO
-- ===== AppLanguageKey =====
SET ANSI_NULLS ON
SET QUOTED_IDENTIFIER ON
CREATE TABLE [dbo].[AppLanguageKey](
	[LanguageKeyID] [int] IDENTITY(1,1) NOT NULL,
	[ResourceKey] [nvarchar](400) NOT NULL,
	[LanguageID] [int] NOT NULL,
	[Value] [nvarchar](1000) NOT NULL,
	[SystemTimeStamp] [timestamp] NOT NULL,
	[AppCreatedByID] [int] NULL,
	[AppCreatedDate] [datetime] NULL,
	[AppModifiedDate] [datetime] NULL,
	[AppModifiedByID] [int] NULL,
	[AppCreatedByCompanyID] [int] NULL,
	[ApplicationID] [int] NULL,
 CONSTRAINT [PK_AppLanguageKey] PRIMARY KEY CLUSTERED 
(
	[LanguageKeyID] ASC
)WITH (PAD_INDEX = OFF, STATISTICS_NORECOMPUTE = OFF, IGNORE_DUP_KEY = OFF, ALLOW_ROW_LOCKS = ON, ALLOW_PAGE_LOCKS = ON, OPTIMIZE_FOR_SEQUENTIAL_KEY = OFF) ON [PRIMARY],
 CONSTRAINT [UC_AppLanguageID_ResourceKey] UNIQUE NONCLUSTERED 
(
	[LanguageID] ASC,
	[ResourceKey] ASC
)WITH (PAD_INDEX = OFF, STATISTICS_NORECOMPUTE = OFF, IGNORE_DUP_KEY = OFF, ALLOW_ROW_LOCKS = ON, ALLOW_PAGE_LOCKS = ON, OPTIMIZE_FOR_SEQUENTIAL_KEY = OFF) ON [PRIMARY]
) ON [PRIMARY]

ALTER TABLE [dbo].[AppLanguageKey]  WITH NOCHECK ADD  CONSTRAINT [FK_AppLanguageKey_AppLanguage] FOREIGN KEY([LanguageID])
REFERENCES [dbo].[AppLanguage] ([LanguageID])
ALTER TABLE [dbo].[AppLanguageKey] CHECK CONSTRAINT [FK_AppLanguageKey_AppLanguage]
GO
-- ===== AppSecurityAuthticationInfo =====
SET ANSI_NULLS ON
SET QUOTED_IDENTIFIER ON
CREATE TABLE [dbo].[AppSecurityAuthticationInfo](
	[AuthtincatinID] [int] NULL
) ON [PRIMARY]

GO
-- ===== AppSecurityLoginAuditor =====
SET ANSI_NULLS ON
SET QUOTED_IDENTIFIER ON
CREATE TABLE [dbo].[AppSecurityLoginAuditor](
	[LogID] [int] IDENTITY(1,1) NOT NULL,
	[LoginName] [nvarchar](100) NULL,
	[Password] [nvarchar](100) NULL,
	[HostAddress] [nvarchar](200) NULL,
	[State] [nvarchar](50) NULL,
	[LoginTime] [datetime] NULL,
	[AppCreatedByID] [int] NULL,
	[AppCreatedDate] [datetime] NULL,
	[AppModifiedDate] [datetime] NULL,
	[AppModifiedByID] [int] NULL,
	[AppCreatedByCompanyID] [int] NULL,
 CONSTRAINT [PK_AppSecurityLoginAuditor] PRIMARY KEY CLUSTERED 
(
	[LogID] ASC
)WITH (PAD_INDEX = OFF, STATISTICS_NORECOMPUTE = OFF, IGNORE_DUP_KEY = OFF, ALLOW_ROW_LOCKS = ON, ALLOW_PAGE_LOCKS = ON, OPTIMIZE_FOR_SEQUENTIAL_KEY = OFF) ON [PRIMARY]
) ON [PRIMARY]

GO
-- ===== AppSecurityRegDomain =====
SET ANSI_NULLS ON
SET QUOTED_IDENTIFIER ON
CREATE TABLE [dbo].[AppSecurityRegDomain](
	[DomainID] [int] IDENTITY(1,1) NOT FOR REPLICATION NOT NULL,
	[DomainCode] [nvarchar](30) NOT NULL,
	[DomainType] [int] NULL,
	[Description] [nvarchar](800) NULL,
	[DefaultPage] [nvarchar](800) NULL,
	[SystemTimeStamp] [timestamp] NOT NULL,
	[AppCreatedByID] [int] NULL,
	[AppCreatedDate] [datetime] NULL,
	[AppModifiedDate] [datetime] NULL,
	[AppModifiedByID] [int] NULL,
	[AppCreatedByCompanyID] [int] NULL,
 CONSTRAINT [PK_AppSecurityRegDomain] PRIMARY KEY CLUSTERED 
(
	[DomainID] ASC
)WITH (PAD_INDEX = OFF, STATISTICS_NORECOMPUTE = OFF, IGNORE_DUP_KEY = OFF, ALLOW_ROW_LOCKS = ON, ALLOW_PAGE_LOCKS = ON, OPTIMIZE_FOR_SEQUENTIAL_KEY = OFF) ON [PRIMARY]
) ON [PRIMARY]

GO
-- ===== AppSecurityUser =====
SET ANSI_NULLS ON
SET QUOTED_IDENTIFIER ON
CREATE TABLE [dbo].[AppSecurityUser](
	[UserID] [int] IDENTITY(1,1) NOT FOR REPLICATION NOT NULL,
	[LoginName] [nvarchar](50) NOT NULL,
	[UserName] [nvarchar](50) NOT NULL,
	[Email] [nvarchar](80) NOT NULL,
	[DomainID] [int] NOT NULL,
	[ExchangeServiceUrl] [nvarchar](800) NULL,
	[MenuSetting] [int] NULL,
	[UserLanguage] [int] NULL,
	[Password] [nvarchar](800) NOT NULL,
	[CultureInfoCode] [nvarchar](10) NULL,
	[IsBuiltIntUser] [bit] NULL,
	[IsActive] [bit] NOT NULL,
	[IsDeleted] [bit] NOT NULL,
	[LanguageID] [int] NULL,
	[ADLoginName] [nvarchar](200) NULL,
	[DocumentID] [int] NULL,
	[TimeZoneInfoToken] [nvarchar](200) NULL,
	[CurrentContactEmail] [nvarchar](200) NULL,
	[ADPassword] [nvarchar](800) NULL,
	[ADDomain] [nvarchar](800) NULL,
	[RefreshToken] [nvarchar](800) NULL,
	[CompanyCalendarID] [int] NULL,
	[AppCreatedByID] [int] NULL,
	[AppCreatedDate] [datetime] NULL,
	[AppModifiedDate] [datetime] NULL,
	[AppModifiedByID] [int] NULL,
	[MyDocumentFolderID] [int] NULL,
	[PersonalRate] [float] NULL,
	[CurrencyID] [int] NULL,
	[IsPersonalEmailAccount] [bit] NULL,
	[EmailNotificationReceiveMode] [int] NULL,
	[DefaultDesktopID] [int] NULL,
	[GlobalGuid] [uniqueidentifier] NULL,
	[IsRegisterCompleted] [bit] NULL,
	[OrganizationID] [int] NULL,
	[MyOwnCompnanyID] [int] NULL,
	[MappingExternalEmployeeAccountID] [nvarchar](50) NULL,
	[AppCreatedByCompanyID] [int] NULL,
 CONSTRAINT [PK_AppSecurityUser] PRIMARY KEY CLUSTERED 
(
	[UserID] ASC
)WITH (PAD_INDEX = OFF, STATISTICS_NORECOMPUTE = OFF, IGNORE_DUP_KEY = OFF, ALLOW_ROW_LOCKS = ON, ALLOW_PAGE_LOCKS = ON, OPTIMIZE_FOR_SEQUENTIAL_KEY = OFF) ON [PRIMARY]
) ON [PRIMARY]

ALTER TABLE [dbo].[AppSecurityUser] ADD  CONSTRAINT [DF_AppSecurityUser_CultureInfoCode]  DEFAULT (N'en-US') FOR [CultureInfoCode]
ALTER TABLE [dbo].[AppSecurityUser] ADD  CONSTRAINT [DF_AppSecurityUser_IsActive]  DEFAULT ((1)) FOR [IsActive]
ALTER TABLE [dbo].[AppSecurityUser] ADD  CONSTRAINT [DF_AppSecurityUser_IsDeleted]  DEFAULT ((0)) FOR [IsDeleted]
ALTER TABLE [dbo].[AppSecurityUser]  WITH CHECK ADD  CONSTRAINT [FK_AppSecurityUser_AppCompany] FOREIGN KEY([MyOwnCompnanyID])
REFERENCES [dbo].[AppCompany] ([AppCompanyID])
ALTER TABLE [dbo].[AppSecurityUser] CHECK CONSTRAINT [FK_AppSecurityUser_AppCompany]
GO
-- ===== AppSecurityUserContact =====
SET ANSI_NULLS ON
SET QUOTED_IDENTIFIER ON
CREATE TABLE [dbo].[AppSecurityUserContact](
	[ContactID] [int] IDENTITY(1,1) NOT NULL,
	[UserID] [int] NULL,
	[ContactType] [int] NULL,
	[ContactFormat] [nvarchar](200) NULL,
	[AdditionalContactInfo] [nvarchar](300) NULL,
	[Comments] [nvarchar](500) NULL,
	[IsForwardMessageToThisContact] [bit] NULL,
	[AppCreatedByID] [int] NULL,
	[AppCreatedDate] [datetime] NULL,
	[AppModifiedDate] [datetime] NULL,
	[AppModifiedByID] [int] NULL,
	[AppCreatedByCompanyID] [int] NULL,
 CONSTRAINT [PK_AppSecurityUserContact] PRIMARY KEY CLUSTERED 
(
	[ContactID] ASC
)WITH (PAD_INDEX = OFF, STATISTICS_NORECOMPUTE = OFF, IGNORE_DUP_KEY = OFF, ALLOW_ROW_LOCKS = ON, ALLOW_PAGE_LOCKS = ON, OPTIMIZE_FOR_SEQUENTIAL_KEY = OFF) ON [PRIMARY]
) ON [PRIMARY]

ALTER TABLE [dbo].[AppSecurityUserContact]  WITH NOCHECK ADD  CONSTRAINT [FK_AppSecurityUserContact_AppSecurityUser] FOREIGN KEY([UserID])
REFERENCES [dbo].[AppSecurityUser] ([UserID])
ON DELETE CASCADE
ALTER TABLE [dbo].[AppSecurityUserContact] CHECK CONSTRAINT [FK_AppSecurityUserContact_AppSecurityUser]
GO
-- ===== AppSecurityUserInvitation =====
SET ANSI_NULLS ON
SET QUOTED_IDENTIFIER ON
CREATE TABLE [dbo].[AppSecurityUserInvitation](
	[InvitationID] [int] IDENTITY(1,1) NOT NULL,
	[InvitingUserID] [int] NULL,
	[InvitingOrgID] [int] NULL,
	[InvitingBusinessPartnerID] [int] NULL,
	[InvitedUserID] [int] NULL,
	[InvitedUserEmail] [nvarchar](200) NULL,
	[EmUserType] [int] NULL,
	[AppCreatedByID] [int] NULL,
	[AppCreatedDate] [datetime] NULL,
	[AppModifiedDate] [datetime] NULL,
	[AppModifiedByID] [int] NULL,
	[AppCreatedByCompanyID] [int] NULL,
 CONSTRAINT [PK_AppSecurityUserInvitation] PRIMARY KEY CLUSTERED 
(
	[InvitationID] ASC
)WITH (PAD_INDEX = OFF, STATISTICS_NORECOMPUTE = OFF, IGNORE_DUP_KEY = OFF, ALLOW_ROW_LOCKS = ON, ALLOW_PAGE_LOCKS = ON, OPTIMIZE_FOR_SEQUENTIAL_KEY = OFF) ON [PRIMARY]
) ON [PRIMARY]

ALTER TABLE [dbo].[AppSecurityUserInvitation]  WITH NOCHECK ADD  CONSTRAINT [FK_AppSecurityUserInvitation_AppSecurityUser] FOREIGN KEY([InvitingUserID])
REFERENCES [dbo].[AppSecurityUser] ([UserID])
ALTER TABLE [dbo].[AppSecurityUserInvitation] CHECK CONSTRAINT [FK_AppSecurityUserInvitation_AppSecurityUser]
GO
-- ===== AppSecurityUserSession =====
SET ANSI_NULLS ON
SET QUOTED_IDENTIFIER ON
CREATE TABLE [dbo].[AppSecurityUserSession](
	[UserSessionID] [int] IDENTITY(1,1) NOT NULL,
	[UserID] [int] NOT NULL,
	[ExpirationDate] [datetime] NOT NULL,
	[SessionID] [nvarchar](100) NOT NULL,
	[ApplicationType] [int] NOT NULL,
	[AppCreatedByID] [int] NULL,
	[AppCreatedDate] [datetime] NULL,
	[AppModifiedDate] [datetime] NULL,
	[AppModifiedByID] [int] NULL,
	[AppCreatedByCompanyID] [int] NULL,
	[EmExternalSigninType] [int] NULL,
	[ExternalAcessToken] [nvarchar](4000) NULL,
 CONSTRAINT [PK_AppSecurityUserSession] PRIMARY KEY CLUSTERED 
(
	[UserSessionID] ASC
)WITH (PAD_INDEX = OFF, STATISTICS_NORECOMPUTE = OFF, IGNORE_DUP_KEY = OFF, ALLOW_ROW_LOCKS = ON, ALLOW_PAGE_LOCKS = ON, OPTIMIZE_FOR_SEQUENTIAL_KEY = OFF) ON [PRIMARY]
) ON [PRIMARY]

ALTER TABLE [dbo].[AppSecurityUserSession]  WITH NOCHECK ADD  CONSTRAINT [FK_AppSecurityUserSession_AppSecurityUser] FOREIGN KEY([UserID])
REFERENCES [dbo].[AppSecurityUser] ([UserID])
ALTER TABLE [dbo].[AppSecurityUserSession] CHECK CONSTRAINT [FK_AppSecurityUserSession_AppSecurityUser]
GO
-- ===== AppTimeZoneAbbreviation =====
SET ANSI_NULLS ON
SET QUOTED_IDENTIFIER ON
CREATE TABLE [dbo].[AppTimeZoneAbbreviation](
	[Abbreviation] [nvarchar](50) NULL,
	[TimeZoneName] [nvarchar](200) NULL,
	[Location] [nvarchar](150) NULL,
	[Offset] [nvarchar](100) NULL,
	[OffsetInminuts] [int] NULL,
	[TimeZoneID] [int] IDENTITY(1,1) NOT NULL,
	[MicrosoftTimeZoneCode] [nvarchar](300) NULL,
 CONSTRAINT [PK_AppTimeZoneAbbreviation] PRIMARY KEY CLUSTERED 
(
	[TimeZoneID] ASC
)WITH (PAD_INDEX = OFF, STATISTICS_NORECOMPUTE = OFF, IGNORE_DUP_KEY = OFF, ALLOW_ROW_LOCKS = ON, ALLOW_PAGE_LOCKS = ON, OPTIMIZE_FOR_SEQUENTIAL_KEY = OFF) ON [PRIMARY]
) ON [PRIMARY]

GO
