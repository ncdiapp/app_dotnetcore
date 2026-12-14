# Installing AppAI (self-hosted, Windows)

## What you need

- Windows Server 2016 or later (or Windows 10/11 for a trial).
- An elevated PowerShell (Run as administrator).
- A SQL Server you manage. AppAI does not ship one. (Tested so far on SQL Server 2025 LocalDB only; the supported minimum version must be confirmed before release.)
  - A login that can create a database (`CREATE ANY DATABASE`), **or** an empty database with the name you will pass to `init -DatabaseName` that the login controls. Do not use `sa`.
  - Choose the database name. The default is `AppMasterDB`; use `-DatabaseName` in step 3 for another (1-100 letters, digits, `_`, `-`, `.`). If the SQL Server already holds a different AppAI database, pick a different name instead of reusing it. The name cannot be changed after install.
  - When SQL Server is on another machine: TCP/IP must be enabled on it, the firewall must allow its port (1433 by default) from this server, and you pass `-SqlServer "host"` or `"host\instance"` (add `,port` for a non-default port). The connection is encrypted and the server certificate is accepted as is.
- A free TCP port (default 5000 for http, 443 for https).
- For https: a certificate in the machine store (`Cert:\LocalMachine\My`) and its thumbprint.
- About 2 GB of disk for the program plus room for your data.

## 1. Check the package

You received a `.zip` and its SHA-256 by a separate route. Before extracting:

```powershell
(Get-FileHash .\appai-selfhost-<version>.zip -Algorithm SHA256).Hash
```

The value must equal the one you were sent. Then extract it (for example to `C:\Temp`). The zip contains one folder, `appai-selfhost-<version>`; the rest of this guide calls it `<pkg>`, for example `C:\Temp\appai-selfhost-<version>`. Check the signature:

```powershell
Get-AuthenticodeSignature <pkg>\app\AppAI.Web.exe | Format-List Status, SignerCertificate
```

`Status` must be `Valid` and the signer must be the vendor. Stop if either differs.

> **Test builds are unsigned.** A build the vendor marks as a test or trial build shows `NotSigned`. Continue only if the vendor told you so; the SHA-256 check above still applies.

## 2. Prepare

```powershell
cd <pkg>\deploy
Get-ChildItem <pkg> -Recurse | Unblock-File      # files from the internet are marked as blocked
```

If PowerShell refuses to run the script, start it as `powershell -ExecutionPolicy Bypass -File .\appai.ps1 <command> ...`.

## 3. `init` — check the machine and write settings

```powershell
.\appai.ps1 init -SqlServer "SQL01"                         # Windows authentication
.\appai.ps1 init -SqlServer "SQL01\PROD" -SqlUser appai     # SQL login (asks for the password)
.\appai.ps1 init -SqlServer "SQL01" -HttpsCertThumbprint ABCDEF...   # https on port 443
```

It checks that SQL Server is reachable and the login can create the database, that the port is free, then generates this install's secret keys and writes `C:\ProgramData\AppAI\config\appai.settings.json` (secrets stored with Windows DPAPI). Options: `-DatabaseName` (default `AppMasterDB`), `-PublicHost` (the server name users type in the browser; default this computer's name, or the certificate name for https), `-Port`, `-DataRoot` (default `C:\ProgramData\AppAI`), `-InstallRoot` (default `C:\Program Files\AppAI`).

`init` refuses to overwrite existing settings. `-Force` generates **new** keys, which makes secrets already stored in the database unreadable; use it only on a database you are discarding.

## 4. `install` — program, database, service

```powershell
.\appai.ps1 install
```

Copies the program to `C:\Program Files\AppAI\<version>`, creates the database and its tables, creates the `AppAI` Windows Service (runs as `NT SERVICE\AppAI`, starts automatically, restarts on failure), opens the firewall port and waits for a healthy response. It is safe to run again if it stops part-way.

## 5. `admin` — your company and first administrator

```powershell
.\appai.ps1 admin -Company "Acme Fashion" -Domain acme -AdminEmail admin@acme.com -AdminLogin admin
```

`-Domain` is 2–50 characters: lowercase letters, digits and hyphens. The command asks for the password (twice). To script it, set `APPAI_ADMIN_PASSWORD` instead; never put it on the command line.

Open `http://<server>:<port>/` (or https) and sign in with the login name and password you chose.

## Checking and troubleshooting

| Need | Command |
|---|---|
| Overall check (service, health, disk, certificate, database/schema) | `.\appai.ps1 diagnose` |
| Service and health only | `.\appai.ps1 status` |
| Run in this window to see errors directly | stop the service, then `.\appai.ps1 run` |
| Logs | `C:\ProgramData\AppAI\logs` |

Common problems:

- **"Database <name> exists but this login has no control over it" / "cannot create databases"** — grant the login the rights above, or create the empty database yourself and make the login its owner.
- **"Port N is already in use"** — pass another `-Port`.
- **"AppAI cannot start; fix the configuration"** — the message lists the missing setting; see CONFIG_REFERENCE.md.
- **"The database was upgraded by a newer AppAI version"** — you started an older program against a newer database. Use the newer package, or restore a backup (BACKUP_RESTORE.md).

## Removing

`.\appai.ps1 uninstall` removes the service and the firewall rule. Settings, data files and the database stay; delete them yourself if you want them gone.
