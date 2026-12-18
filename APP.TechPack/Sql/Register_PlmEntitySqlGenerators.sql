-- Run in the target tenant database after deploying APP.TechPack.dll.
-- Registers operations only; does not generate/execute import SQL or modify PLM data.
SET NOCOUNT ON;
SET XACT_ABORT ON;

BEGIN TRANSACTION;

-- Rename existing registrations in place, preserving IDs referenced by commands/tasks.
-- Stop on ambiguous registrations rather than silently orphaning existing command references.
IF EXISTS (
    SELECT 1 FROM dbo.AppExternalMethodRegister AS oldMethod
    JOIN dbo.AppExternalMethodRegister AS newMethod
      ON newMethod.AssemblyName = oldMethod.AssemblyName AND newMethod.TypeName = oldMethod.TypeName
     AND newMethod.MethodName = REPLACE(oldMethod.MethodName, N'GeneratePlm', N'GenerateOnePlm')
    WHERE oldMethod.AssemblyName = N'APP.TechPack' AND oldMethod.TypeName = N'APP.TechPack.PluginEntry'
      AND oldMethod.MethodName IN (N'GeneratePlmEntityCreateTableQuery', N'GeneratePlmEntityInsertDataQuery')
)
BEGIN
    ROLLBACK TRANSACTION;
    THROW 51000, 'Both old and renamed PLM methods are registered. Consolidate their command references before rerunning this script.', 1;
END;

UPDATE dbo.AppExternalMethodRegister
SET MethodName = REPLACE(MethodName, N'GeneratePlm', N'GenerateOnePlm')
WHERE AssemblyName = N'APP.TechPack' AND TypeName = N'APP.TechPack.PluginEntry'
  AND MethodName IN (N'GeneratePlmEntityCreateTableQuery', N'GeneratePlmEntityInsertDataQuery');

DECLARE @Methods TABLE (MethodName NVARCHAR(128), MethodDisplayName NVARCHAR(200));
INSERT INTO @Methods VALUES
    (N'GenerateOnePlmEntityCreateTableQuery', N'Generate One PLM Entity Create Table Query'),
    (N'GenerateOnePlmEntityInsertDataQuery', N'Generate One PLM Entity Insert / Update Data Query'),
    (N'GenerateAllPlmEntityCreateTableQuery', N'Generate All PLM Entity Create Table Queries'),
    (N'GenerateAllPlmEntityInsertDataQuery', N'Generate All PLM Entity Insert / Update Data Queries');

UPDATE r
SET r.MethodDisplayName = m.MethodDisplayName,
    r.InputParameterList = N'AppMasterDetailDto'
FROM dbo.AppExternalMethodRegister AS r
JOIN @Methods AS m ON m.MethodName = r.MethodName
WHERE r.AssemblyName = N'APP.TechPack' AND r.TypeName = N'APP.TechPack.PluginEntry';

INSERT INTO dbo.AppExternalMethodRegister
    (MethodDisplayName, AssemblyName, TypeName, MethodName, InputParameterList)
SELECT m.MethodDisplayName, N'APP.TechPack', N'APP.TechPack.PluginEntry', m.MethodName, N'AppMasterDetailDto'
FROM @Methods AS m
WHERE NOT EXISTS (
    SELECT 1 FROM dbo.AppExternalMethodRegister AS r WITH (UPDLOCK, HOLDLOCK)
    WHERE r.AssemblyName = N'APP.TechPack' AND r.TypeName = N'APP.TechPack.PluginEntry'
      AND r.MethodName = m.MethodName
);

COMMIT TRANSACTION;

SELECT r.MethodRegisterID, r.MethodDisplayName, r.AssemblyName, r.TypeName, r.MethodName
FROM dbo.AppExternalMethodRegister AS r
JOIN @Methods AS m ON m.MethodName = r.MethodName
WHERE r.AssemblyName = N'APP.TechPack' AND r.TypeName = N'APP.TechPack.PluginEntry';
