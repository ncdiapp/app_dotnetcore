-- ============================================================
-- Unlink_Tenant_From_MasterDB.sql
-- Folder: AppAI.Web/TenantAgentSeeds/TenantDbUtils/
-- TENANT utility — NOT a Flyway migration / NOT an agent seed.
--
-- Unlink one tenant DB from AppMasterDB registry.
-- Does NOT DROP the physical database — only removes MasterDB
-- links so it is no longer treated as a tenant under Master.
--
-- Target catalog: AppMasterDB
-- ============================================================

USE AppMasterDB;
GO

-- >>> SET THIS <<<
DECLARE @TargetTenantDbName SYSNAME = N'TenantDB_YOURNAME';
-- Example: N'TenantDB_TESTWORKFLOW1'

-- Derived from naming convention TenantDB_{CODE}
DECLARE @CompanyCode  NVARCHAR(100) = UPPER(REPLACE(@TargetTenantDbName, N'TenantDB_', N''));
DECLARE @DomainToken  NVARCHAR(100) = LOWER(@CompanyCode);

IF @TargetTenantDbName IS NULL
   OR LTRIM(RTRIM(@TargetTenantDbName)) = N''
   OR @TargetTenantDbName NOT LIKE N'TenantDB[_]%'
BEGIN
    RAISERROR(N'Set @TargetTenantDbName to a valid tenant DB name, e.g. TenantDB_ACME.', 16, 1);
    RETURN;
END

IF OBJECT_ID(N'tempdb..#CompanyIds') IS NOT NULL DROP TABLE #CompanyIds;
CREATE TABLE #CompanyIds (AppCompanyId INT PRIMARY KEY);

INSERT INTO #CompanyIds (AppCompanyId)
SELECT DISTINCT c.AppCompanyId
FROM AppCompany c
LEFT JOIN AppDataSourceRegister ds
    ON ds.DataSourceOwnerCompanyId = c.AppCompanyId
WHERE ds.DatabaseName COLLATE DATABASE_DEFAULT = @TargetTenantDbName COLLATE DATABASE_DEFAULT
   OR c.Code COLLATE DATABASE_DEFAULT = @CompanyCode COLLATE DATABASE_DEFAULT
   OR c.CompanyDomainIdentityToken COLLATE DATABASE_DEFAULT = @DomainToken COLLATE DATABASE_DEFAULT;

-- ------------------------------------------------------------
-- Preview (read-only)
-- ------------------------------------------------------------
PRINT N'Target DB: ' + @TargetTenantDbName
    + N'  Code=' + @CompanyCode
    + N'  DomainToken=' + @DomainToken;

SELECT N'Company' AS Kind, c.AppCompanyId, c.ShortName, c.Code, c.CompanyDomainIdentityToken
FROM AppCompany c
WHERE c.AppCompanyId IN (SELECT AppCompanyId FROM #CompanyIds);

SELECT N'DataSource' AS Kind, ds.DataSourceId, ds.DataSourceName, ds.DatabaseName,
       ds.DomainToken, ds.DataSourceOwnerCompanyId, ds.IsCompanyMasterDb
FROM AppDataSourceRegister ds
WHERE ds.DataSourceOwnerCompanyId IN (SELECT AppCompanyId FROM #CompanyIds)
   OR ds.DatabaseName COLLATE DATABASE_DEFAULT = @TargetTenantDbName COLLATE DATABASE_DEFAULT;

SELECT N'User' AS Kind, u.UserId, u.LoginName, u.MyOwnCompnanyId, u.AppCreatedByCompanyId
FROM AppSecurityUser u
WHERE u.MyOwnCompnanyId IN (SELECT AppCompanyId FROM #CompanyIds)
   OR u.AppCreatedByCompanyId IN (SELECT AppCompanyId FROM #CompanyIds);

IF NOT EXISTS (SELECT 1 FROM #CompanyIds)
BEGIN
    PRINT N'No matching MasterDB company / datasource rows found. Nothing to unlink.';
    RETURN;
END

-- ------------------------------------------------------------
-- Unlink (MasterDB metadata only — database stays on server)
-- ------------------------------------------------------------

DELETE s
FROM AppSecurityUserSession s
WHERE s.UserId IN (
    SELECT u.UserId
    FROM AppSecurityUser u
    WHERE u.MyOwnCompnanyId IN (SELECT AppCompanyId FROM #CompanyIds)
       OR u.AppCreatedByCompanyId IN (SELECT AppCompanyId FROM #CompanyIds)
);

-- Partner invite cleanup: detect real PK / company columns (schema differs by DB build)
IF OBJECT_ID(N'dbo.AppBusinessPartnerInviteUser', N'U') IS NOT NULL
BEGIN
    DECLARE @InvitePk SYSNAME =
    (
        SELECT TOP (1) c.name
        FROM sys.columns c
        INNER JOIN sys.index_columns ic
            ON ic.object_id = c.object_id AND ic.column_id = c.column_id
        INNER JOIN sys.indexes ix
            ON ix.object_id = ic.object_id AND ix.index_id = ic.index_id AND ix.is_primary_key = 1
        WHERE c.object_id = OBJECT_ID(N'dbo.AppBusinessPartnerInviteUser')
        ORDER BY ic.key_ordinal
    );

    DECLARE @HasAppCompanyId BIT =
        CASE WHEN COL_LENGTH(N'dbo.AppBusinessPartnerInviteUser', N'AppCompanyId') IS NOT NULL THEN 1 ELSE 0 END;
    DECLARE @HasCreatedByCompanyId BIT =
        CASE WHEN COL_LENGTH(N'dbo.AppBusinessPartnerInviteUser', N'AppCreatedByCompanyId') IS NOT NULL THEN 1 ELSE 0 END;

    IF @InvitePk IS NOT NULL AND (@HasAppCompanyId = 1 OR @HasCreatedByCompanyId = 1)
    BEGIN
        DECLARE @InviteFilter NVARCHAR(400) = N'1 = 0';
        IF @HasAppCompanyId = 1
            SET @InviteFilter += N' OR i.AppCompanyId IN (SELECT AppCompanyId FROM #CompanyIds)';
        IF @HasCreatedByCompanyId = 1
            SET @InviteFilter += N' OR i.AppCreatedByCompanyId IN (SELECT AppCompanyId FROM #CompanyIds)';

        IF OBJECT_ID(N'dbo.AppBusinessPartnerInviteUserChildUser', N'U') IS NOT NULL
           AND COL_LENGTH(N'dbo.AppBusinessPartnerInviteUserChildUser', @InvitePk) IS NOT NULL
        BEGIN
            DECLARE @sqlChild NVARCHAR(MAX) = N'
                DELETE cu
                FROM AppBusinessPartnerInviteUserChildUser cu
                INNER JOIN AppBusinessPartnerInviteUser i
                    ON i.' + QUOTENAME(@InvitePk) + N' = cu.' + QUOTENAME(@InvitePk) + N'
                WHERE ' + @InviteFilter + N';';
            EXEC sp_executesql @sqlChild;
            PRINT N'Deleted invite child rows via PK column: ' + @InvitePk;
        END
        ELSE
            PRINT N'Skip invite child cleanup (child table or FK column not present).';

        DECLARE @sqlInvite NVARCHAR(MAX) = N'
            DELETE i
            FROM AppBusinessPartnerInviteUser i
            WHERE ' + @InviteFilter + N';';
        EXEC sp_executesql @sqlInvite;
        PRINT N'Deleted invite rows via PK column: ' + @InvitePk;
    END
    ELSE
        PRINT N'Skip invite cleanup (no usable PK / company columns).';
END

IF OBJECT_ID(N'dbo.AppCompanyUserTypeRegister', N'U') IS NOT NULL
   AND COL_LENGTH(N'dbo.AppCompanyUserTypeRegister', N'AppCompanyId') IS NOT NULL
    DELETE FROM AppCompanyUserTypeRegister
    WHERE AppCompanyId IN (SELECT AppCompanyId FROM #CompanyIds);

IF OBJECT_ID(N'dbo.AppCompanyOrderModule', N'U') IS NOT NULL
   AND COL_LENGTH(N'dbo.AppCompanyOrderModule', N'AppCompanyId') IS NOT NULL
    DELETE FROM AppCompanyOrderModule
    WHERE AppCompanyId IN (SELECT AppCompanyId FROM #CompanyIds);

DELETE FROM AppSecurityUser
WHERE MyOwnCompnanyId IN (SELECT AppCompanyId FROM #CompanyIds)
   OR AppCreatedByCompanyId IN (SELECT AppCompanyId FROM #CompanyIds);

DELETE FROM AppDataSourceRegister
WHERE DataSourceOwnerCompanyId IN (SELECT AppCompanyId FROM #CompanyIds)
   OR DatabaseName COLLATE DATABASE_DEFAULT = @TargetTenantDbName COLLATE DATABASE_DEFAULT;

DELETE FROM AppCompany
WHERE AppCompanyId IN (SELECT AppCompanyId FROM #CompanyIds);

PRINT N'Unlink complete for ' + @TargetTenantDbName + N'. Physical DB was NOT dropped.';

-- ------------------------------------------------------------
-- Verify
-- ------------------------------------------------------------
SELECT N'Remaining DataSource' AS CheckKind, *
FROM AppDataSourceRegister
WHERE DatabaseName COLLATE DATABASE_DEFAULT = @TargetTenantDbName COLLATE DATABASE_DEFAULT;

SELECT N'Remaining Company' AS CheckKind, *
FROM AppCompany
WHERE Code COLLATE DATABASE_DEFAULT = @CompanyCode COLLATE DATABASE_DEFAULT
   OR CompanyDomainIdentityToken COLLATE DATABASE_DEFAULT = @DomainToken COLLATE DATABASE_DEFAULT;

SELECT name AS StillOnServer_NoLongerLinked
FROM sys.databases
WHERE name COLLATE DATABASE_DEFAULT = @TargetTenantDbName COLLATE DATABASE_DEFAULT;
GO
