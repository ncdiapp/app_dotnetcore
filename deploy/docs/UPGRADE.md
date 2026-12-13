# Upgrading AppAI

An upgrade moves the install from the version it runs now to the version in a newer package. Your settings, uploaded files and database stay; only the program and the database structure change.

## Before you start

- Plan a short outage: the service stops while the database structure is updated.
- Have the backup passphrase ready (see BACKUP_RESTORE.md). The upgrade takes a backup first and asks for it.
- Verify the new package's SHA-256 and signature exactly as in INSTALL.md step 1.
- Upgrade one version at a time unless the release notes say you can skip.

## Upgrade

Extract the **new** package to a new folder, open an elevated PowerShell there:

```powershell
cd C:\Temp\appai-<new-version>\deploy
.\appai.ps1 upgrade
```

What it does, in order:

1. Checks the new package is the same edition and a different version.
2. Takes a full backup (database, files, settings) into `C:\ProgramData\AppAI\backups\<time>`.
3. Stops the service.
4. Copies the new program to `C:\Program Files\AppAI\<new-version>` (the old folder stays).
5. Updates the database structure with the new program.
6. Points the service at the new program, starts it and waits for a healthy answer.

## If something fails

The command restores the database from the backup it took in step 2, points the service back at the old program and starts it, then reports what went wrong. Nothing you did between the backup and the failure is kept, but the service was stopped, so nothing was being written.

If even the rollback fails, the message says so. Restore by hand: from the **old** package run `.\appai.ps1 restore -Force -BackupPath <backup folder>` followed by `.\appai.ps1 install`.

## Why you cannot just start an older program

After an upgrade the database is newer than the old program. The old program refuses to start ("The database was upgraded by a newer AppAI version") rather than risk damaging data. To go back, restore the backup taken before the upgrade.

## After the upgrade

Run `.\appai.ps1 diagnose`; it should report no items needing attention. Old program folders under `C:\Program Files\AppAI` can be deleted once you are satisfied; keep the backup for as long as your policy requires.
