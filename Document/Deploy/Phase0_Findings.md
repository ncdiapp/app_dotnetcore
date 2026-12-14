# Phase 0 Findings — Self-Hosted Package

Date: 2026-12-13 · Plan: `SelfHostedPackage_Plan.md`
Method: static code review plus live tests on a throwaway SQL Server LocalDB instance (deleted afterwards) and a self-contained win-x64 publish run from `C:\Windows\System32`. Tested on a developer machine, not on a clean Windows Server VM, so the clean-VM install is still a Phase 2/4 item.

## Summary

| Question | Answer |
|---|---|
| Does it publish self-contained for win-x64? | **Yes.** 602 files, 532 MB, all 103 migrations and the embedding model included. About 2 minutes to publish. |
| Does it run when started like a service (working directory `System32`)? | **Yes.** It listens and `/health` returns 200. But see risk F6 (relative paths). |
| Can config come from environment variables? | **Yes.** `ConnectionStrings__AppMasterDBConnectionString` and `AppConnectionStringEncryptionKey` overrode the shipped values. |
| Does SQL integrated security work? | **Yes** for the master connection (tested with `Integrated Security=true`). Not tested through an encrypted `AppDataSourceRegister` entry. |
| Do all tenant migrations run on a blank database? | **Yes.** 103 of 103 applied with no errors, in a database named `AppMasterDB`. |
| Can the single database have any name? | **Yes since 2026-12-13.** Originally no (F1); now configurable, see the note under F1. |
| Is `AuditDb` used? | **No.** Dead config (F4). |
| Is the master overlap only three language tables? | **No.** I was wrong earlier: it is nine tables (F2). |

## Findings

### F1. The master database must be named `AppMasterDB` (superseded: now configurable)

> **Update 2026-12-13:** the 149 generated mappings now read `AppCatalog.MasterName` instead of the literal; `SingleDatabase` mode sets it from the connection string at startup, `SplitDatabase` keeps `AppMasterDB`. Verified on LocalDB with a database named `Acme_AppAI`: install, company creation, login, tenant and master queries, backup and restore. The text below is the original finding.
Every LLBLGen entity is mapped to catalog `AppMasterDB` (`LLBL/DatabaseSpecific/PersistenceInfoProvider.cs`). Tenant adapters rewrite the catalog with `CatalogNameOverwrites`, but master queries use `new DataAccessAdapter(AppMasterDBConnectionString)` with no rewrite. Live proof: pointing the app at a database that lacked the table produced `Invalid object name 'AppMasterDB.dbo.AppDataSourceRegister'`.

Consequence for Package A: name the single database `AppMasterDB` (no code change, the tenant rewrite becomes a no-op), or add a default overwrite in the `DataAccessAdapter` partial class so any name works. Recommendation: fixed name `AppMasterDB` for v1; a configurable name is a later improvement. This supersedes the plan's "database name is configurable" line.

### F2. Master/tenant overlap is bigger than three tables

> **Superseded in part (2026-12-13):** after reading the real dev AppMasterDB, the true overlap is **five** identical tables (`AppBatchLog`, `AppLogTrack`, `AppSystemSetting`, `AppBusinessPartnerInviteUser`, `AppBusinessPartnerInviteUserChildUser`), there are **13** master-only tables, and `AppBusinessPartner` is tenant data. The keep-list below was stale. See `AppAI.Web/MasterMigrations/README.md` and Phase 1 of the plan.

`Document/Design/MasterDB_Cleanup.sql` lists 22 tables that belong in master. Compared with what the 103 tenant migrations create:

- **Missing from tenant migrations, so the master baseline must create them (12):** `AppBackupLog`, `AppCompany`, `AppDataSourceRegister`, `AppSecurityAuthticationInfo`, `AppSecurityLoginAuditor`, `AppSecurityRegDomain`, `AppSecurityRegDomainORG`, `AppSecurityUser`, `AppSecurityUserContact`, `AppSecurityUserInvitation`, `AppSecurityUserSession`, `AppTimeZoneAbbreviation`.
- **Created by the tenant migrations as well (overlap):** `AppAISkill`, `AppAISkillRef`, `AppBatchLog`, `AppBuilderAgentSession`, `AppBusinessPartner`, `AppBusinessPartnerInviteUser`, `AppBusinessPartnerInviteUserChildUser`, `AppLogTrack`, plus `AppSysLabelLanguage` (not on the keep-list but created by both).
- **Master only:** `AppLanguage` and `AppLanguageKey`. Tenant migrations do not create them; the master script (`MasterDB_AddLanguageTables.sql`) does. Its header claims tenant DBs already have them via `V001`, which is true only for `AppSysLabelLanguage`. Worth checking how hosted tenant users read `AppLanguage` through `GetContextAdapter()`.
- The keep-list includes `AppBusinessPartner`, which CLAUDE.md Rule 5 says is tenant data. The two sources disagree.

Consequence: in `SingleDatabase` mode each overlapping name becomes one physical table holding both the platform rows and the company rows. That is probably fine for one company, but the master and tenant versions of each table must be schema-compared (Phase 1 step 1) before the baseline is written. The earlier "no BL merge needed" conclusion holds only for the language tables.

### F3. The master baseline scope is now known
12 tables are missing (F2) plus the overlapping ones to reconcile, plus the four OAuth tables (`MasterDB_OAuthTables.sql`, applied cleanly) and the language tables (script applied cleanly; it seeds exactly one default language). No script creates the 12 identity tables, so Phase 1 must generate them from a real master database, as planned.

### F4. `AuditDb` is dead config
The `AuditDb` connection string (database `McpChatAgent`) is referenced nowhere in `.cs` files. `AppDeployMode` is also unreferenced. Remove both from the shipped config.

### F5. Required configuration
Only two settings were needed to start the app:

| Setting | Notes |
|---|---|
| `ConnectionStrings:AppMasterDBConnectionString` | read once at startup (static field) |
| `AppConnectionStringEncryptionKey` | no default; `AppConnectionStringEncryptionBL` throws without it |

Everything else has a default in the shipped `appsettings.json`, but several defaults are dev values and must be blanked or replaced in the release: LLM, `LlmEnrichment` and `SemanticSearch` API keys, `Auth:ApiKey`, `ADServer*`/`ADPassword`, `Cursor:McpPublicBaseUrl` (a tunnel URL), `ApiSources` (a test PLM URL), and the two connection strings. GemBox licences are read from `GemBox:*License` (placeholder `SET_VIA_ENVIRONMENT`). Settings are read through `AppConfig.Get` (dot keys map to colon keys) and `IConfiguration`, so environment variables and an external JSON file both work.

The release build also publishes `appsettings.Development.json`; exclude it.

### F6. Paths that break under a Windows Service
A service's working directory is `System32`, and `Program Files` is read-only for the service account. These write or resolve relative to those locations:

| Location | Code | Fix |
|---|---|---|
| `FileRepository\` (uploaded files, company folders) | `AppCompanyBL`, `GenericAgentFileBL`, `Program.cs`, `LegacyEndpoints` (BaseDirectory) | one configurable `AppData:Root` |
| `memory\appbuilder`, `memory\dbgenie` | `AppBuilderAgentMemoryBL`, `DbGenieMemoryBL` (BaseDirectory) | same |
| `AgentPlugins\` (external DLLs) | `ExternalDllToolExecutor` (BaseDirectory) | same, or keep in the app folder if read-only |
| `App_Data/AiAgentWorkspace` | `CursorCloudAgentConfig` uses `Directory.GetCurrentDirectory()` | resolve against `AppData:Root` |
| Caches `enrichment-cache`, `embedding-cache`, `data-analysis-cache` | relative `CacheDirectory` settings | resolve against `AppData:Root` |
| Logs `${basedir}/logs` | NLog target in `appsettings.json` | point to `C:\ProgramData\AppAI\logs` |
| `AppReact\ImportDoc\...` lookups | `AppDataIntegrationAgentSkillBL/CatalogBL` (current directory and parent folders) | dev-only paths; confirm they degrade gracefully |

`Directory.GetCurrentDirectory()` is used in several places, so the service must also call `Directory.SetCurrentDirectory(AppContext.BaseDirectory)` (or a data directory) at startup.

### F7. Windows-only dependencies are fine for a Windows-only product
`System.Drawing.Common`, `System.DirectoryServices(.AccountManagement)` and the legacy Windows-identity provider are Windows-only. No COM or Office interop is active (the Word interop code is commented out). `DocumentExport:SofficePath` points at LibreOffice, which would be a customer-side prerequisite only for the document-export feature.

### F8. Migration runner behaviour
`AppTenantMigrationRunnerBL.RunPendingMigrations` is a plain `SqlConnection` runner: it reads all `*.sql` in one folder, splits on `GO`, and records each file name in `dbo._SchemaMigrations`. It works with any connection string, including integrated security. A master runner can be the same code pointed at a `MasterMigrations` folder; for `SingleDatabase` the bootstrap runs master scripts first, then tenant scripts.

`V010` says "run against AppMasterDB" but lives in the tenant folder, so it runs against tenant databases as well. In one database it behaved correctly (the table already existed). In hosted tenant databases it may recreate the invite table; check separately.

### F9. Startup does not fail fast
With the master tables missing, the app still starts and `/health` returns 200 while the log shows repeated `Invalid object name` errors (cache refresh and migration startup check). The installer should run its own post-start check (login page plus a query against `AppCompany`) rather than rely on the health endpoint.

## Not tested
- A clean Windows Server VM, and an actual Windows Service created with `sc` (the exe was run as a console process with the service working directory).
- The `UseWindowsService()` hosting call (not yet added).
- Integrated security through an encrypted data-source register entry.
- The master baseline, bootstrap, login and React front end (the publish had no `index.html`; `/` returned 200 but the app shell was not checked).
- The tests used a throwaway LocalDB instance; the SQL Server on this machine rejected my Windows login, and I did not use the credentials found in `appsettings.json`.
