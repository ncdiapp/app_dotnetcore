# Master migrations

Scripts for the AppMasterDB (identity/ACL) side of the schema, named `M{NNN}__{Description}.sql`.
Tenant scripts stay in `../Migrations` (`V{NNN}__*.sql`). Status: **self-hosted package, Phase 1**
(see `Document/Deploy/SelfHostedPackage_Plan.md`); run by the `--bootstrap` command below.

| Script | Contents | Split mode (master DB) | Single mode (one DB) |
|---|---|---|---|
| M001 | 13 master-only tables (`AppCompany`, `AppDataSourceRegister`, `AppSecurityUser`, ..., `AppLanguage`, `AppLanguageKey`, `AppTimeZoneAbbreviation`, `AppBackupLog`) | apply | apply **after** all `V###` |
| M002 | 5 tables the tenant scripts also create (`AppBatchLog`, `AppLogTrack`, `AppSystemSetting`, `AppBusinessPartnerInviteUser`, `...ChildUser`) | apply after M001 | **skip** |
| M003 | Reference data: 8 roles, 350 time zones, English (default) + Chinese languages and labels, 6 system settings | apply | apply |

Verified on blank SQL Server LocalDB databases: single mode (103 tenant scripts + M001 + M003) gives 195 tables
(including the migration history);
split mode (M001 + M002 + M003) gives 18 tables (19 with the history) and 7 foreign keys, columns identical to the dev master.
The three `AppAgent*` tables that also exist in the dev master are deliberately excluded: the tenant
definitions are newer and provisioning copies agent templates from a template data source.

Seed rows were exported from the dev master with audit columns nulled; customer data is not seeded.

## Running them

`AppAI.Web.exe --bootstrap` (see `Services/BootstrapCli.cs` and `APP.BL/MasterAdmin/MasterDbBootstrapBL.cs`):

```
Deployment__DatabaseMode=SingleDatabase           # or SplitDatabase (default)
ConnectionStrings__AppMasterDBConnectionString=...   # database must be named AppMasterDB
AppConnectionStringEncryptionKey=...
APPAI_ADMIN_PASSWORD=...                            # single mode only
AppAI.Web.exe --bootstrap --company "Acme" --domain acme --admin-email a@acme.com --admin-login admin
```

Single mode: creates the database, applies the tenant `V###` scripts, then M001 and M003 (M002 is skipped), then creates the one
company and its admin. Split mode: applies M001–M003 only. Safe to re-run. An existing master schema with no history
is adopted (scripts recorded as applied, not re-run).
