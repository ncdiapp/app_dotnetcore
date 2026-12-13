# Configuration reference

## Where settings live

`C:\ProgramData\AppAI\config\appai.settings.json` is read on top of the program's own `appsettings.json`, so an upgrade never overwrites it. Environment variables and command-line arguments override both (use `__` for the colon: `Kestrel__Endpoints__Main__Url`).

The folder is readable only by Administrators, SYSTEM and the account that ran `init` (plus the service account after `install`). Edit the file with the service stopped, then start it. Values starting with `dpapi:` are protected for this machine; leave them as they are. A plain value in the file also works; the next `init`, `restore` or `rotate-key` protects the three secret settings again.

## Written by `init`

| Setting | Meaning |
|---|---|
| `ConnectionStrings:AppMasterDBConnectionString` | SQL Server connection. Database name must be `AppMasterDB`. Encrypted connection (`Encrypt=True`) except for LocalDB. |
| `AppConnectionStringEncryptionKey` | Secret that protects values stored in the database. Never share it; losing it makes those values unreadable. Change with `rotate-key`, not by editing. |
| `Security:EncryptionVersion` | `2` = AES-256-GCM (`AES2:` values). |
| `Deployment:DatabaseMode` | `SingleDatabase` (self-host). |
| `WorkflowScheduler:InternalRunnerKey` | Secret for the built-in workflow scheduler. |
| `Kestrel:Endpoints:Main:Url` | Listen address, e.g. `http://0.0.0.0:5000` or `https://0.0.0.0:443`. |
| `Kestrel:Endpoints:Main:Certificate` | For https: `Subject`, `Store` (`My`), `Location` (`LocalMachine`) of the certificate. |
| `Cursor:WorkspaceRoot`, `DataAnalysis:CacheDirectory`, `LlmEnrichment:CacheDirectory`, `SemanticSearch:CacheDirectory`, `Agent:ExternalDllRepo` | Folders under the data root (`C:\ProgramData\AppAI`). |

## Optional integrations (empty by default)

The package ships these blank. The product works without them; features that need them stay off until you fill them in `appai.settings.json`.

| Setting | Enables |
|---|---|
| `LlmEnrichment:AzureOpenAI:Endpoint`, `...:ApiKey`; `SemanticSearch:AzureOpenAI:Endpoint`, `...:ApiKey` | AI features that use Azure OpenAI |
| `Saml:*` | Single sign-on through SAML |
| `ADServerName`, `ADUser` and related | Active Directory sign-in |
| `Cursor:McpPublicBaseUrl` | Public address for agent connections |

Anything you configure here sends data to that service. Leave empty to keep the install offline.

## Environment variables read by the program

| Variable | Meaning |
|---|---|
| `APPAI_CONFIG_DIR` | Folder holding `appai.settings.json` (set by the installer on the service) |
| `APPAI_DATA_ROOT` | Data root: uploaded files, logs, caches (default: program folder when unset) |
| `APPAI_ADMIN_PASSWORD` | Password for `admin` (read once; not stored) |
| `APPAI_BACKUP_PASSPHRASE` | Passphrase for unattended `backup` / `rotate-key` |
| `APPAI_SQL_PASSWORD` | SQL login password for `init` (otherwise it asks) |
| `ASPNETCORE_ENVIRONMENT` | `Production` for installs (set by the installer) |

## Data folders (`C:\ProgramData\AppAI` by default)

| Folder | Contents | Back up? |
|---|---|---|
| `config` | Settings and install record | Yes (inside `secrets.bin`) |
| `FileRepository` | Uploaded files | Yes |
| `AgentPlugins` | Agent plug-ins | Yes |
| `logs` | Application logs | No |
| `cache`, `AiAgentWorkspace` | Rebuildable | No |
| `backups` | Backups made by `appai.ps1 backup` | Copy off the server |
