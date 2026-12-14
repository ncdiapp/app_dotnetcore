# AppAI install steps (test package, unsigned)

A short checklist for installing the SelfHost test package on another Windows machine. The full guide is `INSTALL.md`; settings are in `CONFIG_REFERENCE.md`.

In the commands below, `<version>` stands for the version in your zip file name, for example `2026.12.13-abc1234` in `appai-selfhost-2026.12.13-abc1234.zip`. The SHA-256 is the one you were sent with the package.

## Before you start

- Windows Server 2016 or later, or Windows 10/11, with about 2 GB of free disk.
- An administrator account on that machine.
- A SQL Server you manage, reachable from that machine. Use a login that can create databases. Do not use `sa`. The database is named `AppMasterDB` unless you choose another name with `-DatabaseName` in step 4. If this SQL Server already has an `AppMasterDB` that you need, choose another name.
- If SQL Server is on another machine: TCP/IP enabled, and its port (1433 by default) open in the firewall.

## 1. Copy the package

Copy the `.zip` and its `.sha256` file to the machine, for example into `C:\Temp`.

## 2. Check the SHA-256

Open **PowerShell as administrator**:

```powershell
cd C:\Temp
(Get-FileHash .\appai-selfhost-<version>.zip -Algorithm SHA256).Hash
```

The value must equal the hash you were sent (case does not matter). Stop if it differs.

This build is unsigned, so skip the signature check in `INSTALL.md`.

## 3. Extract and unblock

Run the lines one at a time and wait for the prompt to return after each (extracting takes a while and prints nothing).

```powershell
Add-Type -AssemblyName System.IO.Compression.FileSystem
[IO.Compression.ZipFile]::ExtractToDirectory("C:\Temp\appai-selfhost-<version>.zip", "C:\Temp\appai")
cd C:\Temp\appai\appai-selfhost-<version>\deploy
Get-ChildItem C:\Temp\appai -Recurse | Unblock-File
```

This extracts to `C:\Temp\appai\appai-selfhost-<version>` and stops with a visible error if something is wrong. `Expand-Archive` also works but gave no output when it failed.

If PowerShell refuses to run the script, start each command below as `powershell -ExecutionPolicy Bypass -File .\appai.ps1 <command> ...`.

## 4. init: check the machine and write settings

```powershell
.\appai.ps1 init -SqlServer "SQL01"                       # Windows authentication
.\appai.ps1 init -SqlServer "SQL01\PROD" -SqlUser appai   # SQL login (asks for the password)
```

Optional: `-DatabaseName Acme_AppAI` (default `AppMasterDB`; use a new name if `AppMasterDB` already exists on the server), `-Port 8080` (default 5000). Leave out `-HttpsCertThumbprint` for plain http.

`init` writes `C:\ProgramData\AppAI\config\appai.settings.json` and refuses to overwrite existing settings.

## 5. install: program, database, service

```powershell
.\appai.ps1 install
```

Copies the program to `C:\Program Files\AppAI\<version>`, creates the database and tables, creates and starts the `AppAI` Windows Service, opens the firewall port and waits for a healthy response. It is safe to run again if it stops part-way.

## 6. admin: company and first administrator

```powershell
.\appai.ps1 admin -Company "Acme Fashion" -Domain acme -AdminEmail admin@acme.com -AdminLogin admin
```

Use your own values. `-Domain` is 2-50 characters: lowercase letters, digits and hyphens. The command asks for the password twice.

## 7. Open and check

- Browse to `http://<server>:5000/` (or your port) and sign in with the login and password from step 6.
- `.\appai.ps1 status` checks the service and health.
- `.\appai.ps1 diagnose` runs the full check (service, health, disk, certificate, database and schema).

## If something fails

| Symptom | What to do |
|---|---|
| "cannot create databases" or "no control over <database>" | Grant the login the right to create databases, or create the empty database yourself and make the login its owner. |
| "Port N is already in use" | Run `init` again with another `-Port` (add `-Force` only on a fresh install). |
| "AppAI cannot start; fix the configuration" | The message names the missing setting; see `CONFIG_REFERENCE.md`. |
| Service does not become healthy | Stop the service, run `.\appai.ps1 run` to see errors in the window, and read the logs in `C:\ProgramData\AppAI\logs`. |

Please keep the output of `.\appai.ps1 diagnose` and any error text. The Windows Service install path has not been verified on a real machine yet.

## Removing

`.\appai.ps1 uninstall` removes the service and the firewall rule. Settings, data files and the database stay; delete them yourself if you want them gone.
