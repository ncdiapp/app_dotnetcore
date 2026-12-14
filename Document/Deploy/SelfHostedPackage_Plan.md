# Self-Hosted Package — Plan (Windows)

Status: draft for approval · Date: 2026-12-13
Related: `Document/Market/AppAI_Go_To_Market_Strategy.md` section 7 (deployment options)

## 1. Goal

Let a customer (or us, for a Dedicated SaaS customer) stand up a complete AppAI environment from nothing with a few commands, on a **Windows Server** and their own SQL Server, with their own keys.

Windows is the only supported platform. There are no containers in v1. The customer supplies the SQL Server; we do not bundle one.

### Two packages from one build

One code base and one build script produce two deployment packages (`build-release.ps1 -Edition SelfHost|MultiTenant`):

| | **Package A: Self-Host** | **Package B: Multi-Tenant** |
|---|---|---|
| Database mode | `SingleDatabase`: one database, one company | `SplitDatabase`: AppMasterDB + one tenant DB per company |
| Bootstrap creates | The database, the one company and its admin | AppMasterDB and a SysAdmin; companies are provisioned later through the existing tenant provisioning |
| SQL permission needed | Create and own one database | Server-level `dbcreator` (it creates a database per company) |
| Typical user | Self-hosting customer; also a Dedicated SaaS instance we run for one customer (decided) | Us running hosted multi-tenant SaaS; a partner who serves several companies |
| Phase | 0–4 | Shares Phases 0–2 with A; adds half a week (section 5) |

Both packages share the same service hosting, config layout, key handling, backup and upgrade tooling. They differ only in default config, the bootstrap flow and the documentation set.

**Out of scope for v1:** Docker/Linux, Kubernetes/Helm, MSI installer, high availability, auto-update, multi-region DR. Revisit after the first self-hosted customer asks.

## 2. Findings from the code (baseline)

| Area | Today | Gap |
|---|---|---|
| Tenant DB | `AppTenantProvisioningBL.ProvisionNewTenant` creates the DB and runs 105 `V###__*.sql` scripts from `AppAI.Web/Migrations/` (copied to output) | None |
| Migration policy | `Migrations:RunOnStartup` off in production; `POST /webapi/TenantProvisioning/RunMigrations` applies pending scripts | Explicit "migrate" step in the installer |
| **AppMasterDB** | No script builds it from empty. Repo has only increments: `V010`, `Document/Design/MasterDB_*.sql` | **Blocker.** Needs a baseline |
| Connection-string encryption | AES-256, key = SHA-256(`AppConnectionStringEncryptionKey`); no rotation | Key generated per install; consolidate schemes |
| Other crypto | `APP.Framework/EnDeCrypt.cs` (hardcoded salt), `McpHeaderSecrets.cs` | Three schemes; document or consolidate |
| Config | `appsettings.json` has a dev `sa` connection string and a placeholder secret key | Production config lives outside the app folder; no secrets in the release zip |
| Frontend | `UseStaticFiles` + `MapFallbackToFile("index.html")`; no `index.html` committed in `wwwroot` | Build React and copy into `wwwroot` in the release build |
| Satellites | `AppWorkflow.Worker` (worker exe, scheduler off by default); `APP.McpGateway` is a library hosted inside the web app; `APP.OAuth` is off by default | Worker as an optional second Windows Service |
| Local paths | `AppDomain.CurrentDomain.BaseDirectory/memory/appbuilder` and similar | Configurable data directory under `C:\ProgramData\AppAI` |
| Packaging / CI | None (no build script, installer or pipeline) | Build from scratch |
| First admin | No bootstrap path found | CLI command |

Unverified (check in Phase 0): where uploaded files are stored, the full list of required `AppConfig` keys, which SQL Server versions are supported, whether the app works with Windows integrated authentication to SQL Server, and whether `appsettings` keys can be overridden by an external config file or environment variables (`__` separator).

## 3. Target deliverable

One zip per edition per version, produced by a build script (`appai-selfhost-<version>.zip` and `appai-multitenant-<version>.zip`). Layout of each:

```
appai-<edition>-<version>.zip
├── app/                         # self-contained win-x64 publish of AppAI.Web (React built into wwwroot)
├── worker/                      # optional: AppWorkflow.Worker publish
├── deploy/
│   ├── appai.ps1                # CLI: init, install, admin, migrate, backup, restore, upgrade, diagnose
│   └── config.template.json     # every setting, commented
└── docs/
    ├── INSTALL.md
    ├── UPGRADE.md
    ├── BACKUP_RESTORE.md
    ├── SECURITY.md              # keys, TLS, network, what is encrypted
    └── CONFIG_REFERENCE.md
```

Installed layout on the customer server:

```
C:\Program Files\AppAI\<version>\     # app binaries (replaced on upgrade)
C:\ProgramData\AppAI\config\          # appsettings.Production.json, generated keys (ACL-restricted, DPAPI-protected)
C:\ProgramData\AppAI\data\            # uploaded files, agent memory (configurable AppData:Root)
C:\ProgramData\AppAI\logs\            # NLog output
C:\ProgramData\AppAI\backups\         # appai backup output
```

Binaries are separated from config and data so an upgrade or rollback only swaps the version folder.

### Runtime on Windows

- **Windows Service**, not IIS, by default: `AppAI.Web` hosted with `UseWindowsService()`, created and started by `appai install`. IIS remains an option for customers that require it. The worker is an optional second service.
- **Self-contained publish** (`dotnet publish -r win-x64 --self-contained`), so the customer does not need to install the .NET runtime.
- **Service account:** a dedicated account (virtual account `NT SERVICE\AppAI` or a customer-provided domain account) with modify rights only on `C:\ProgramData\AppAI`.
- **TLS:** Kestrel HTTPS using a certificate from the Windows certificate store, configured by `appai init`. A customer reverse proxy or IIS in front also works.
- **Code signing:** the `.exe` files, DLLs and `appai.ps1` are Authenticode-signed in the release build, so Windows SmartScreen, AppLocker and an `AllSigned` PowerShell policy accept them (see Phase 4 and decision 4).
- **Dependency note (CLAUDE.md rule):** this adds the NuGet package `Microsoft.Extensions.Hosting.WindowsServices` to `AppAI.Web` and `AppWorkflow.Worker`.

### Database layout

**Package A (Self-Host): one SQL Server instance, one database, one company.** Master (identity/ACL) and tenant (business) tables live in the same database, created automatically by `appai init` / bootstrap. **Package B (Multi-Tenant)** keeps the existing layout (AppMasterDB + one tenant DB per company).

| Mode | Databases | Used by |
|---|---|---|
| `SingleDatabase` | 1 (for example `AppAI`): master tables + the one company's tenant tables | Package A |
| `SplitDatabase` (existing) | AppMasterDB + one tenant DB per company | Package B |

How it works: both the master connection string and the data-source register entry for the company point at the same database. No change to BL query code is expected; `AppTenantAdapterBL.GetContextAdapter()` already handles "tables in both" and would resolve to the same physical table.

**Why this is feasible (checked in the repo):**
- Identity tables (`AppSecurityUser`, `AppCompany`, `AppDataSourceRegister`) are created by no tenant migration, so they do not collide with the 183 tenant tables.
- **Corrected after reading the real dev master (Phase 1):** five tables are created by both the tenant migrations and the master with identical definitions: `AppBatchLog`, `AppLogTrack`, `AppSystemSetting`, `AppBusinessPartnerInviteUser`, `AppBusinessPartnerInviteUserChildUser`. In one database each is a single physical table. `AppLanguage`, `AppLanguageKey` and 11 others are master-only (13 total, script `M001`). The three `AppAgent*` tables are excluded because the dev master holds an older copy. (The earlier "nine tables" count in `Phase0_Findings.md` came from the stale keep-list and is superseded.)
- 103 of 103 tenant migrations applied cleanly to a blank database, and the master language and OAuth scripts then applied on top with no conflict and exactly one default language.
- Master scripts will be named `M###`, tenant scripts `V###`; the runner is a plain folder-based runner, so a second folder with the same code works.

**Rules and limits:**
- **One company per self-host install.** Every company needs its own copy of the same 183 tenant tables, so a second company cannot share the catalog. Customers needing several companies use `SplitDatabase`.
- The customer supplies one SQL login (or the service account, if integrated authentication works) that can create and own the database; never `sa`.
- **The database name is configurable in Package A** (Phase 0 finding F1, superseded 2026-12-13). The generated mappings read one static `AppCatalog.MasterName` (`LLBL/DatabaseSpecific/AdapterExtend/AppCatalog.cs`). At startup `MasterDbBootstrapBL.ApplyMasterCatalogName()` sets it to the connection string's database in `SingleDatabase` mode; `SplitDatabase` (hosted) keeps `AppMasterDB`. `init -DatabaseName` chooses it (default `AppMasterDB`); the MultiTenant edition must keep `AppMasterDB`.
- **AuditDb** (and `AppDeployMode`) are confirmed dead config: no code references them. Remove both from the shipped config.

**Baseline rules for the merged schema (Phase 1):**
1. Create each shared table once (`IF OBJECT_ID(...) IS NULL`). Which definition wins is decided per table after the schema comparison in Phase 1 step 1 (the tenant migration definition is the default).
2. Seed exactly one default language (`IsDefault = 1`); provisioning must not add a second.
3. Verify SysAdmin label edits and company labels in `AppSysLabelLanguage` do not overwrite each other (rows use tenant-specific `MenuID`, `FormID`, `TransactionFieldID`).

### Customer experience

Run from an elevated PowerShell on the server:

```
.\appai.ps1 init      # checks prerequisites, asks for SQL Server + certificate, generates keys, writes config
.\appai.ps1 install   # copies binaries, creates the Windows Service, runs migrations, starts it
.\appai.ps1 admin     # Package A: creates the first company and admin user
                      # Package B: creates the SysAdmin; companies are then added through tenant provisioning
```

SQL Server is always the customer's own instance; `init` fails with a clear message if it cannot connect or lacks the needed permission.

## 4. Phases

### Phase 0 — Discovery spike (0.5 week) — **done (partly), see `Phase0_Findings.md`**

Result: the self-contained win-x64 publish runs from a `System32` working directory, accepts config from environment variables and integrated SQL security, all 103 tenant migrations apply to a blank database, and `AuditDb` is dead. It also found that the database must be named `AppMasterDB`, that nine tables overlap (not three), and the list of paths that break under a service. Still untested: a clean Windows Server VM with a real service, and the React front end. Roll those into Phase 2.

Original scope: resolve the "unverified" items above. Output: a list of required config keys, file-storage locations, and supported SQL Server versions.

- Publish `AppAI.Web` self-contained for win-x64, run it as a Windows Service on a clean Windows Server VM, and note failures.
- Grep every `AppConfig.Get("…")` and `GetConnectionString` key into `CONFIG_REFERENCE.md`.
- Confirm external config loading (settings outside the app folder) and SQL integrated authentication.
- Single-database checks: run both migration runners against one database; confirm the LLBLGen catalog rewrite works with a database name other than `AppMasterDB`; confirm `AuditDb` is unused.

**Exit:** the service starts on a clean Windows VM against a blank SQL Server (even if it errors on missing master tables), and the single-database checks have a yes/no answer.

### Phase 1 — AppMasterDB baseline and bootstrap (1–1.5 weeks) — **critical path** — status 2026-12-13: steps 1–5 built and verified on LocalDB; see "Phase 1 status" below the exit criteria

1. **Done (2026-12-13), schema part.** Baseline generated with SMO from the real dev AppMasterDB and saved as `AppAI.Web/MasterMigrations/M001__MasterOnlyTables.sql` (13 master-only tables) and `M002__MasterSharedTables.sql` (5 tables the tenant scripts also create; split mode only). Verified on blank databases: single mode (103 tenant scripts + M001) = 194 tables; split mode (M001 + M002) = 18 tables, 7 foreign keys, columns identical to the dev master (226 columns). The real dev master has no `AppBusinessPartner` (so it is tenant data, as CLAUDE.md Rule 5 says; the old keep-list was stale) and its three `AppAgent*` tables are an older copy of the tenant ones, so they are excluded. **Seed data done:** `M003__MasterReferenceData.sql` (English default + Chinese, per the Chairman's decision). **Still to do for step 1:** a compare of indexes and defaults, which were scripted but not diffed.

   **Seed data (shipped in M003):** `AppSecurityRegDomain` (8 role rows: SysAdmin, Employee, Customer, Supplier, ClientAgent, SaasCompanyAdmin, SupplierAgent, CompanyAnonymousUser), `AppTimeZoneAbbreviation` (350 reference rows), `AppLanguage` with at least English as default plus `AppLanguageKey` labels (dev has 184 English, 183 Chinese, 2 Korean), and `AppSystemSetting` (6 rows; `ApplicationURL` and `InternalApiRestEndPoint` default to localhost and must be set by the installer; the two IIS names do not apply to a Windows Service). Not seeded: companies, users, sessions and data-source rows are customer data.
2. Add a master migration mechanism mirroring the tenant one: `AppAI.Web/MasterMigrations/M001__Baseline.sql`, tracked in `_SchemaMigrations`, idempotent, `GO`-split. Fold in `V010` and `Document/Design/MasterDB_*.sql` so they are not applied twice on an existing install.
3. Add `MasterDbBootstrapBL`: create the DB if missing, run pending master migrations. Add a `Deployment:DatabaseMode` setting (`SingleDatabase` | `SplitDatabase`). In `SingleDatabase`, bootstrap creates one database, applies `M###` then `V###` scripts to it, and registers the company's data source with the same connection string. Apply the baseline rules from section 3 (shared tables once, one default language).
4. First-run admin: create the first company + SysAdmin user + provision its tenant DB via `ProvisionNewTenant`. Expose as a CLI mode, e.g. `AppAI.Web.exe --bootstrap --company "X" --admin-email …` (password read from an environment variable or stdin, never argv).
5. Test: blank SQL Server → bootstrap → login works → the database has all `M###` and `V###` applied. Run in both modes (`SingleDatabase` and `SplitDatabase`); hosted behaviour must not change.

**Exit:** empty server to working login with zero manual SQL. Schema-compare of a bootstrapped DB against the current dev master DB shows no unintended differences.

Note: existing installs must be unaffected. The baseline script must be skipped (or recorded as applied) when AppMasterDB already has tables.

**Phase 1 status (2026-12-13).** Built: `APP.BL/MasterAdmin/MasterDbBootstrapBL.cs` (modes, ordering, adoption of an existing master, single-company provisioning with rollback), a folder/filter overload and `MarkVersionsApplied` on the migration runner, a `--bootstrap` command in `Program.cs` (`AppAI.Web/Services/BootstrapCli.cs`; admin password only from `APPAI_ADMIN_PASSWORD`), and a guard so `ProvisionNewTenant` refuses a second company in single-database mode. Config: `Deployment:DatabaseMode` = `SingleDatabase` or `SplitDatabase` (default `SplitDatabase`, so hosted behaviour is unchanged; an unknown value throws instead of silently falling back). Verified with the published exe on throwaway LocalDB instances:

| Test | Result |
|---|---|
| Single mode, no database beforehand | database created; 103 tenant + 2 master scripts (M001, M003); company, admin (company-admin role, hashed password), encrypted data-source row; 195 tables; one default language |
| Single mode re-run | 0 scripts applied, "company already exists", exit 0 |
| App started on that database from a `System32` working directory | no errors in the log; login with the admin returns a session, a wrong password is rejected |
| Missing admin password; database name not allowed (empty, system database, odd characters) | clear error, exit code 1, nothing created |
| Split mode, fresh | 19 tables (18 + history), M001–M003 applied, 8 roles, 350 time zones, 1 default language |
| Split mode, existing master with no history table | the 3 master scripts marked applied, nothing re-run or re-seeded |
| Unit tests (`MasterDbBootstrapTests`) | 20 pass |

Not done in Phase 1: creating a SysAdmin user (needed for Package B and optional for A; dev data shows SysAdmin is `DomainID 1` attached to a host company); the `appai admin` wrapper and `appai.ps1`; a schema diff of indexes and defaults; running the bootstrap against a copy of a real hosted master to prove adoption on real data; the React app shell was not checked.

Known sharp edge: if the `ConnectionStrings` environment variable is missing, the bootstrap falls back to the connection string in the shipped `appsettings.json` (a dev server). It cannot be reached from a customer site, but the shipped file must be blanked (Phase 2 step 3) so a mistake fails loudly instead of pointing at a real server.

### Phase 2 — Windows packaging (1 week)

1. `deploy/build-release.ps1 -Edition SelfHost|MultiTenant`: `npm run build` for `AppReact`, `dotnet publish` of `AppAI.Web` (and optionally `AppWorkflow.Worker`) as self-contained win-x64, copy the React output into `wwwroot`, include migrations, write the edition's default config (`Deployment:DatabaseMode`), sign the binaries and `appai.ps1`, zip as `appai-<edition>-<version>.zip`.
2. Add `UseWindowsService()` to `AppAI.Web` and `AppWorkflow.Worker`.
3. Configuration: load `C:\ProgramData\AppAI\config\appsettings.Production.json` (and environment variables) on top of the shipped `appsettings.json`. Remove secrets and the `sa` string from the shipped file; fail fast with a clear message listing every missing required key.
4. Make the data directory configurable (`AppData:Root`) and move every writable path under it: `FileRepository`, `memory/appbuilder`, `memory/dbgenie`, `App_Data/AiAgentWorkspace`, and the three cache folders; point the NLog file target at the logs folder. Call `Directory.SetCurrentDirectory` at startup because a service starts in `System32`. Full list in `Phase0_Findings.md` F6. Also exclude `appsettings.Development.json` from the release and blank the dev values in `appsettings.json` (F5).
5. `appai.ps1 init` and `install`: prerequisite checks (OS version, admin rights, port free, SQL connectivity and permissions), create folders with ACLs, create and start the service(s), health check on the existing health endpoint.
6. TLS from the Windows certificate store via Kestrel configuration.

**Exit:** on a clean Windows VM, `init` + `install` + `admin` reaches the login page; the service restarts after a reboot; data survives a service restart and a version-folder swap.

**Phase 2 status (2026-12-13):** code and tooling built; verified on a dev machine without a service.

| Built | Where |
|---|---|
| Data root (`APPAI_DATA_ROOT`, default `C:\ProgramData\AppAI`): FileRepository, agent memory, logs (`${gdc:item=AppLogDir}`) live outside the program folder | `APP.Framework/AppPaths.cs` and the call sites |
| External config `APPAI_CONFIG_DIR\appai.settings.json` | `AppAI.Web/Program.cs` |
| Fail-fast startup validation (connection string, encryption key) | `APP.Framework/StartupConfigValidator.cs` |
| Windows Service hosting (`UseWindowsService`, service name `AppAI`) | `Program.cs`, new NuGet dependency `Microsoft.Extensions.Hosting.WindowsServices` 10.0.5 on `AppAI.Web` |
| Release build: self-contained win-x64, React build in `wwwroot`, sanitized `appsettings.json`, zip + SHA-256, optional signing | `deploy/build-release.ps1`, `deploy/sanitize-appsettings.js` |
| Installer CLI: `init`, `install`, `admin`, `run`, `status`, `uninstall` | `deploy/appai.ps1` |

Verified: build produced a 398 MB zip with the expected layout (no `appsettings.Development.json`/`web.config`, no secret-looking values in `appsettings.json`, 103 tenant + 3 master scripts, React assets). Using the extracted package on LocalDB: `init`, `install -NoService` (schema only), `admin`, and `run` all worked; admin login succeeded and a wrong password was rejected; `/` served the SPA; files and logs landed under the data root; starting with no config failed fast with a clear message; `uninstall -WhatIf` is safe. 26 unit tests pass.

**Not verified yet:** creating the real Windows Service (session was not elevated), reboot survival, firewall rule, HTTPS from the certificate store, a clean Windows Server VM, signing with a real certificate (build warns UNSIGNED), the optional worker service (not wired into `install`), and the browser UI beyond the HTTP checks. `appai.ps1` picks `Encrypt=False` only for LocalDB; every other server uses `Encrypt=True;TrustServerCertificate=True`, which was not exercised against a full SQL Server.

### Phase 3 — Keys, security, operations (1–1.5 weeks)

1. `appai init` generates a random 32-byte `AppConnectionStringEncryptionKey`, session/JWT secret and `InternalRunnerKey`, and stores them in the config folder protected with Windows DPAPI (machine scope) and an ACL limited to the service account and Administrators.
2. Key handling hardening for `AppConnectionStringEncryptionBL`: use HKDF or PBKDF2 instead of a bare SHA-256, keep the `AES:` prefix, add a versioned prefix (`AES2:`) so old values still decrypt; add a `rotate-key` command that re-encrypts `AppDataSourceRegister` values.
3. Inventory and document the other two crypto paths (`EnDeCrypt`, `McpHeaderSecrets`); migrate to the same key source in a later release if risk is low.
4. Backup/restore: `appai backup` (SQL `BACKUP DATABASE` for the database or databases, a zip of `C:\ProgramData\AppAI\data` and `config`); `appai restore`. Document RPO/RTO expectations. Note that SQL Server writes the `.bak` file as the SQL service account, so the backup folder needs rights for it.
5. Customer-controlled export: confirm what the platform can already export (application export, data export) and wire it into `appai export`.
6. `SECURITY.md`: what is encrypted, key custody, ports, least-privilege SQL permissions (not `sa`), TDE recommendation, Windows Firewall rule created by `install`.

**Exit:** two installs have different keys; a backup taken from one restores on a fresh server; key rotation works on a test install.

**Phase 3 status (2026-12-13):** items 1, 2, 4 and 6 built and verified on LocalDB with the packaged exe; item 3 documented; item 5 decided (see below). New NuGet dependency: `System.Security.Cryptography.ProtectedData` 9.0.0 on `APP.Framework`.

| Item | What was built | Verified |
|---|---|---|
| 1 Keys | `init` generates fresh keys per install; the connection string, encryption key and runner key are stored as `dpapi:` (machine scope) and opened at startup (`ConfigProtector`, `Program.cs`) | App starts and logs in from a DPAPI-protected file; a damaged value gives a clear startup error (unit test) |
| 2 Hardening | `AES2:` = AES-256-GCM with HKDF-SHA256 key; `AES:` still readable; writes use AES2 only when `Security:EncryptionVersion=2` (set by `init`; hosted installs unchanged) | 10 unit tests (round trip, wrong key, tamper, v1 compatibility) |
| 2 `rotate-key` | `appai.ps1 rotate-key`: backup, dry run, re-encrypt, verify, then store the new key. Scans every text column of the master DB and every registered DB for `AES:`/`AES2:` values (no fixed table list), idempotent, refuses tables with no single-column PK | Real run: values in `AppDataSourceRegister`, `AppAgentMcpServer.Headers` and `AppTenantSetting` all moved to AES2, login works after |
| 3 Inventory | `EnDeCrypt` is a separate legacy routine (legacy login path, link tokens, some `AppSystemSetting` values); not rotated. Listed in SECURITY.md | Code read only |
| 4 Backup/restore | `backup` = `.bak` + `files.zip` + `secrets.bin` (settings sealed with a passphrase, PBKDF2 200k + AES-CBC + HMAC); `restore` rebuilds settings (re-protected for the new machine), database and files, then `install` catches the schema up | Backup on one LocalDB, restore to a fresh LocalDB and data root, restored app logs in with the pre-rotation key; wrong passphrase refused before any change |
| 5 Export | Not built as `appai export`. The customer already holds the whole database, and `backup` is their full export. The in-app config-pack export (`AppConfigPackBL.Export`) needs a signed-in session, so a CLI wrapper would need its own auth. Decision for you below | n/a |
| 6 SECURITY.md | `deploy/docs/SECURITY.md` (ships in the package) | Reviewed against the code |

**Not verified:** a SQL Server on another machine (`-BackupSqlDir` path), the service account's access to the DPAPI-protected config under a real service, Windows PowerShell 5.1 vs 7 differences (tests ran on the PowerShell 5.1 that the tool uses), restore of a multi-tenant (SplitDatabase) install (not supported yet; `backup` refuses it), backups over 2 GB (zip code uses the .NET API for that reason but was only run on small data), rotation on a database with millions of rows (it reads every candidate column in full).

### Phase 4 — Upgrade path, CI, docs, pilot (1–1.5 weeks)

1. CI pipeline: run build-release for both editions on a Windows runner, run tests, sign, publish the zips as release artifacts. The signing certificate must be obtained before this step (see decision 4); keep the private key in a hardware token or a CI secret store, not in the repo.
2. `appai upgrade`: back up, unzip the new version to a new folder, stop the service, run master + tenant migrations, repoint the service, start, health check; on failure repoint to the previous version folder. Migrations are already versioned, which makes this straightforward.
3. Version endpoint and a compatibility check (refuse to start if the DB schema is newer than the app).
4. Write INSTALL, UPGRADE, BACKUP_RESTORE, CONFIG_REFERENCE.
5. `appai diagnose`: versions, pending migrations, SQL connectivity, certificate expiry, free disk.
6. **Dry run:** a teammate who has not seen the code installs it on a clean Windows VM using only the docs. Fix every stumble.

**Exit:** a clean-VM install and one upgrade (N → N+1) both succeed following only the docs.

**Phase 4 status (2026-12-13):** items 1–5 built; item 3 and 2 verified on LocalDB with the packaged exe; item 6 (clean-VM dry run) not done and needs a person.

| Item | What was built | Verified |
|---|---|---|
| 1 CI | `.github/workflows/release.yml`: tests, then `build-release.ps1` for SelfHost and MultiTenant on a Windows runner, signing from repository secrets when present, zips + SHA-256 as artifacts, on `v*` tags or by hand | YAML parses only. Never run on GitHub (nothing was pushed). The MultiTenant package has not been built or tried anywhere |
| 2 `upgrade` | `deploy/appai-upgrade.ps1`: same-edition check, full backup, stop, copy beside the old version, schema update by the new program, repoint service, start, health check. On failure after the database was touched: restore the pre-upgrade backup, repoint to the old program, remove the half-installed folder | 1.0.0 to 1.1.0 (new migration applied, state switched, old folder kept); 1.1.0 to 1.2.0 with a broken migration: rolled back, database back to the 1.1.0 content (the good migration in the same run undone), retry works without `-Force`; same-version refused; `-WhatIf` changes nothing. All with `-NoService` |
| 3 Compatibility | `SchemaCompatibilityBL` compares `_SchemaMigrations` with shipped scripts; startup refuses (single-database mode, non-Development) when the database is newer than the program or has updates pending; `/health` now returns the program `version` | Old 1.0.0 program refused against the upgraded database with a plain message; `--diagnose` reports Current/Pending/Newer |
| 4 Docs | `deploy/docs/` INSTALL, UPGRADE, BACKUP_RESTORE, CONFIG_REFERENCE, SECURITY; copied into the package | Checked against the scripts; not followed by a stranger |
| 5 `diagnose` | `appai.ps1 diagnose`: versions, service, health, free disk, certificate expiry, database/schema state | Run on a no-service install (flags the missing service, reports schema OK) |

**Not verified:** the service paths of `upgrade` (stop/repoint/start/health, and rolling back to the old service) because the session is not elevated; certificate-expiry output with a real certificate; the CI workflow; the MultiTenant edition; upgrade across a SQL Server on another machine (`-BackupSqlDir`); the documented SQL Server minimum version.

## 5. Timeline and ordering

Roughly 4.5–5.5 weeks for one developer for both packages (estimates, not commitments). Phase 1 is the long pole and must come first. Phases 2 and 3 can overlap after Phase 1.

- **Package A first.** Phases 0–4 deliver Package A.
- **Package B adds about half a week:** the edition switch in the build script, a bootstrap path that creates only AppMasterDB and a SysAdmin, a check that the SQL login has `dbcreator`, and the multi-tenant install notes. It reuses everything else.
- **Minimum to run an instance ourselves** (Dedicated SaaS or hosted multi-tenant): Phases 0, 1 and 2, about 3 weeks. Phases 3–4 matter when a customer runs it on their own server.

## 6. Acceptance criteria

- [ ] Package A: blank customer SQL Server + `appai init / install / admin` on a clean Windows Server → login works, no manual SQL
- [ ] Package A uses one database (`SingleDatabase`); language tables hold exactly one default language and no duplicate tables
- [ ] Package B: same steps create AppMasterDB and a SysAdmin; a second company can then be provisioned and gets its own tenant DB (`SplitDatabase` unchanged)
- [ ] Binaries and `appai.ps1` in both zips are signed and verify on a clean machine
- [ ] Runs as a Windows Service, restarts after reboot; data survives a version-folder swap
- [ ] No secret, `sa` password, or customer value in the release zip or shipped config
- [ ] Each install generates its own encryption and session keys; keys are not stored in plain text
- [ ] Backup and restore verified on a second server
- [ ] Upgrade from release N to N+1 verified, migrations applied, health green; failed upgrade rolls back to N
- [ ] Existing hosted/dev installs unaffected by master baseline and config changes
- [ ] Docs verified by a clean-VM dry run
- [ ] No `catch {}` without logging in new bootstrap/backup code

## 7. Risks

| Risk | Impact | Mitigation |
|---|---|---|
| Master baseline drifts from the real production master DB | Fresh installs differ from hosted | Schema-compare in CI against a freshly bootstrapped DB; one source of truth for master DDL |
| Single-database mode hides a table or ID collision beyond the language tables | Wrong labels or failed migrations on self-host only | Phase 0 test of both runners on one database; schema-compare in CI; keep `SplitDatabase` as the tested hosted path |
| Customer later needs a second company | Cannot add it to a single database | Document the one-company rule; provide a documented migration to `SplitDatabase` (backup, split, re-register) before selling multi-company self-host |
| Customer servers differ (patches, antivirus, ports, GPOs, SQL versions) | Installs fail in ways we cannot reproduce | Self-contained publish; prerequisite checks in `init`; `appai diagnose`; list supported Windows and SQL versions in the docs |
| Config scattered across many `AppConfig.Get` keys | Missing key surfaces as a runtime error late | Config reference + startup validation that lists every missing key at once |
| Support burden from customer-run installs | Slows the team | `appai diagnose`; keep self-hosted to strategic accounts |
| Key loss | Encrypted data sources unreadable | Document key custody; `appai backup` includes the config folder and warns if the keys are not backed up |
| Upgrade swap leaves the service on a half-applied state | Outage | Backup before upgrade; versioned folders; migrations are idempotent; rollback repoints to the previous folder (note: a rollback after a DB migration needs the pre-upgrade backup restored) |
| Licensing of bundled third-party components (Wijmo, LLBLGen, DayPilot) in the redistributed zip | Legal exposure | Review the licenses for redistribution before the first self-hosted delivery |
| Open-source decision (GTM section 8) changes what can be shipped | Scope shift | Decide which components ship in the self-hosted zip before Phase 4 |
| Code-signing certificate not obtained in time, or the key leaks | Unsigned zips blocked by customer policy; compromised signing | Order the certificate at the start of Phase 2 (validation can take days to weeks); keep the key on a hardware token or CI secret store; timestamp every signature |
| Customer SQL login lacks the needed rights (Package B needs `dbcreator`) | Install fails midway | `init` checks permissions before changing anything and prints exactly what is missing |
| A customer later requires Linux or containers | Rework | Not planned for v1; the single-database design and external config do not block adding a Dockerfile later |

## 8. Decisions

Decided by the Chairman (2026-12-13):

1. **Two deployment packages:** A = Self-Host (single database, one company) and B = Multi-Tenant (split databases). One build, two editions.
2. **SQL Server:** customer-supplied only; nothing is bundled.
3. **Hosting model:** Windows Service by default; IIS optional.

4. **Code signing: yes.** Binaries and `appai.ps1` are Authenticode-signed. This needs a code-signing certificate, to be ordered at the start of Phase 2 because validation can take days to weeks.
5. **Dedicated SaaS uses Package A** (one company, one database, run by us).

6. **Distribution: delivered by hand** (no public download link, no release portal in v1). Each delivery should include the zip's SHA-256 hash, given to the customer separately, so they can verify the file; signing covers the contents.

All decisions are settled; nothing is open.

## 9. Files likely to be added or changed

New: `deploy/build-release.ps1` (with the `-Edition` switch and signing step), `deploy/appai.ps1`, `deploy/config.template.json`, `AppAI.Web/MasterMigrations/M001__Baseline.sql`, `APP.BL/MasterAdmin/MasterDbBootstrapBL.cs`, `Document/Deploy/*.md`, CI workflow.
Changed: `AppAI.Web/Program.cs` (bootstrap/CLI mode, Windows Service hosting, external config, startup validation), `AppAI.Web/appsettings.json` (secrets removed), `AppAI.Web/AppAI.Web.csproj` and `AppWorkflow.Worker/AppWorkflow.Worker.csproj` (WindowsServices package, include master migrations), `APP.BL/TenantBusiness/AppConnectionStringEncryptionBL.cs` (key derivation, versioned prefix), `APP.BL/AIAgent/AppBuilderAgent/AppBuilderAgentMemoryBL.cs` (data dir).

DB-mapped work (Phase 1) follows the CLAUDE.md schema-first rule: read the live master DDL before writing any DTO or mapper.
