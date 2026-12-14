# Backup and restore

Applies to the self-hosted (single-database) edition.

## Back up

```powershell
.\appai.ps1 backup
```

Asks for a passphrase (12+ characters, entered twice) and writes `C:\ProgramData\AppAI\backups\<yyyyMMdd-HHmmss>\`:

| File | Contents |
|---|---|
| `<database>.bak` (for example `AppMasterDB.bak`) | The database (SQL Server backup with checksums) |
| `files.zip` | Uploaded files and agent plug-ins (not caches) |
| `secrets.bin` | Your settings, **including the encryption key**, sealed with the passphrase |
| `manifest.json` | Version and edition |

- **Keep the passphrase somewhere other than the backup.** Without it the settings and key cannot be recovered, and a restored database cannot open its stored secrets.
- **Copy the folder off the server** (another machine or storage). A backup that only exists on the server is lost with the server.
- If SQL Server runs on another machine, add `-BackupSqlDir <folder>`: a folder as *SQL Server* sees it, writable by the SQL Server service account. The `.bak` is written there and you must copy it from that machine yourself.
- The `.bak` is not encrypted by AppAI; use SQL Server backup encryption or an encrypted disk when backups leave your premises.
- To run unattended, set `APPAI_BACKUP_PASSPHRASE` for the scheduled task's environment.

Expectations: the backup is a point in time; whatever was entered after it is lost on restore. How often to back up decides how much you can lose (your RPO). Time to recover is the restore time plus `install` (minutes for small databases; the database restore dominates).

## Restore on a new (or the same) server

1. Install SQL Server access as for a new install, and extract the **same or a newer** package.
2. Copy the backup folder to the server.
3. In an elevated PowerShell:

```powershell
.\appai.ps1 restore -BackupPath D:\restore\20261213-123455 -SqlServer "SQL02"
.\appai.ps1 install
```

`restore` asks for the passphrase, restores the database named in the backup (replacing any database with that name), unpacks the files, and writes the settings protected for this machine. `-SqlServer` points the install at the new SQL Server; leave it out to keep the original name. If the server already has AppAI settings, add `-Force`.

`install` then copies the program, brings the database structure up to the package's version and starts the service. Sign in with your existing users.

## Test it

Restore onto a spare machine at least once before you need it, and run `.\appai.ps1 diagnose` there.

## Rotating the encryption key

`.\appai.ps1 rotate-key` (service stopped) takes a backup first, then re-encrypts every stored secret under a new key. Backups taken earlier still restore, because each carries the key it was made with.
