# AppAI self-hosted — security notes

For the person who installs and runs AppAI on a Windows server. Describes what the package protects, what it does not, and what you are expected to do.

## What is stored where

| Item | Location | Protection |
|---|---|---|
| Application database (`AppMasterDB` by default; the name is set at `init`) | Your SQL Server | Your SQL Server's controls. We recommend Transparent Data Encryption (TDE) and encrypted backups. |
| SQL connection string, encryption key, internal runner key | `C:\ProgramData\AppAI\config\appai.settings.json` | Stored as `dpapi:` values (Windows DPAPI, machine scope) and the folder is limited to Administrators, SYSTEM and the installing user (the service account is added by `install`). |
| Secrets kept inside the database (data-source connection strings, MCP header tokens, Google credentials entered in tenant settings) | The application database | AES-256-GCM (`AES2:` values) under a key derived (HKDF-SHA256) from the encryption key above. Older `AES:` values (AES-CBC) are still read and are rewritten by `rotate-key`. |
| User passwords | The application database | Hashed (existing platform behaviour; not changed by this package). |
| Uploaded files | `C:\ProgramData\AppAI\FileRepository` | Windows file permissions only. Use BitLocker on the volume if you need encryption at rest. |
| Logs | `C:\ProgramData\AppAI\logs` | Windows file permissions. |

## What DPAPI does and does not do

A copy of `appai.settings.json` taken off the server (a backup, a disk image, an email) cannot be opened on another machine. It does **not** stop a process or an administrator on the same server from reading the values. Keep the server's local administrators to the people you trust with the data.

## Backups and the passphrase

`appai.ps1 backup` writes, to `<data>\backups\<time>`:

- `<database>.bak` (for example `AppMasterDB.bak`) — the database (written by the SQL Server service; see below).
- `files.zip` — uploaded files and agent plug-ins.
- `secrets.bin` — the settings **including the encryption key**, sealed with a passphrase you choose (PBKDF2-SHA256, 200,000 rounds, AES-256-CBC, HMAC-SHA256).

Without the encryption key a restored database cannot open its stored secrets, and without the passphrase the key cannot be recovered. **Keep the passphrase somewhere other than the backup.** The `.bak` itself is not encrypted by AppAI; use SQL Server backup encryption or an encrypted volume when backups leave the building.

## Key rotation

`appai.ps1 rotate-key` takes a backup, then re-encrypts every `AES:`/`AES2:` value in the database under a fresh key, and stores the new key (DPAPI-protected) in the settings. Run it when someone who knew the key leaves, or on a schedule you set. It needs the service stopped. If it stops half-way it can be run again.

Rotation changes the key that protects secrets stored in the database. It does not change the SQL login or user passwords.

## Network

- The installer opens one inbound TCP port (default 5000 for http, 443 with a certificate) in Windows Firewall, rule name `AppAI`.
- Use HTTPS (`init -HttpsCertThumbprint <thumbprint>`, certificate in the machine store) for anything beyond a test. Plain http sends passwords in clear text on the network.
- The app connects out only to services you configure (for example an AI provider) — leave those settings empty to keep the install offline.

## SQL Server permissions

- The installer's SQL login needs `CREATE ANY DATABASE` for first-time setup, or an existing empty database (the name you pass to `init`) it controls. Do not use `sa`.
- After install, the app's login needs `db_owner` on the application database (it creates and changes tables during upgrades). It needs nothing at server level.
- Prefer Windows authentication with a dedicated service account; the connection is encrypted (`Encrypt=True`) for every server except LocalDB.

## The service account

`install` runs the service as the virtual account `NT SERVICE\AppAI`, which has no password and no network identity beyond the machine account. It has read access to the config folder and modify access to the data folder, and nothing else.

## Known limits (this release)

- The package is signed only if the vendor build was given a code-signing certificate; check the signature and the SHA-256 we send you separately before installing.
- `backup`/`restore` cover the single-database (self-host) layout only.
- AppAI does not encrypt the database or the file folder itself.
- A second, older encryption routine (`EnDeCrypt`) is still used for a legacy login path (accounts created by very old versions), for invitation/registration link tokens, and for a few values in `AppSystemSetting`. It does not use the key above and `rotate-key` does not touch it. New passwords are hashed; this package's admin account is created with a hash.
