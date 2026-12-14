# Install AppAI on a test machine: step by step

This walks you from "I have the zip file" to "I am signed in to AppAI", with what you should see after each step and what to do when it does not match. It takes about 20 minutes. The full reference is `INSTALL.md`.

In the commands below, `<version>` is the version in your zip file name. For `appai-selfhost-2026.12.13-9f29afb.zip` it is `2026.12.13-9f29afb`.

**How to run the commands**

- Open **PowerShell as administrator** (right-click PowerShell, Run as administrator).
- Paste **one line at a time** and press Enter. Wait until the prompt (`PS ...>`) comes back before the next line. Some lines take a minute and print nothing while they work.
- Copy only the commands. Do not copy the lines that start with three backticks.

---

## Step 1. Make a SQL login for AppAI (one time, about 2 minutes)

AppAI runs as a Windows service. A service cannot use your Windows account to reach SQL Server, so give it a SQL login. Do this on the SQL Server that will hold the database.

1. Open **SQL Server Management Studio** and connect to the server (for example `localhost`) with an account that can create logins.
2. Click **New Query**, paste this, change the password, and click **Execute**:

```sql
CREATE LOGIN appai WITH PASSWORD = 'ChangeMe-123!', CHECK_POLICY = OFF;
ALTER SERVER ROLE dbcreator ADD MEMBER appai;
```

You should see "Commands completed successfully."

- If the next steps later say the login fails, check that the server allows SQL logins: right-click the server in SSMS, **Properties**, **Security**, and choose **SQL Server and Windows Authentication mode** (restart SQL Server after changing it).
- The `dbcreator` role lets `appai` create the database and own it. It needs nothing else.
- Do not use `sa`.

## Step 2. Copy and check the package

1. Copy the `.zip` (and the `.sha256` file) to the machine, for example into `C:\Temp`.
2. Check the file is intact:

```powershell
cd C:\Temp
(Get-FileHash .\appai-selfhost-<version>.zip -Algorithm SHA256).Hash
```

The text printed must equal the hash you were sent (capital or small letters do not matter). If it differs, copy the file again.

This test build is unsigned, so skip the signature check in `INSTALL.md`.

## Step 3. Extract

```powershell
Add-Type -AssemblyName System.IO.Compression.FileSystem
[IO.Compression.ZipFile]::ExtractToDirectory("C:\Temp\appai-selfhost-<version>.zip", "C:\Temp\appai")
```

This takes up to a minute and prints nothing. When the prompt comes back, go into the folder and unblock the files:

```powershell
cd C:\Temp\appai\appai-selfhost-<version>\deploy
Get-ChildItem C:\Temp\appai -Recurse | Unblock-File
dir
```

You should see `appai.ps1`, `appai-ops.ps1`, `appai-upgrade.ps1` and a `docs` folder.

If PowerShell says scripts are disabled, allow them for this window only, then continue:

```powershell
Set-ExecutionPolicy -Scope Process -ExecutionPolicy Bypass
```

## Step 4. `init`: check the machine and write settings

Use your SQL Server name (`localhost` if it is this machine) and pick a database name. If the server already has an `AppMasterDB` you need, **choose a new name** such as `Acme_AppAI`; the default is `AppMasterDB`.

```powershell
.\appai.ps1 init -SqlServer "localhost" -SqlUser appai -DatabaseName Acme_AppAI
```

It asks for the password of the `appai` login (what you typed in step 1). You should see:

```
Checking prerequisites
  - SQL Server: login can create Acme_AppAI
  - Port 5000 is free
  - Settings written to C:\ProgramData\AppAI\config\appai.settings.json ...
Next: .\appai.ps1 install
```

Check that the first line names **your** database name. Other options: `-Port 8080` if port 5000 is used, and `-PublicHost crm.acme.com` if users reach the server by a name other than the computer name. `init` prints `Address users will use: ...`; `install` stores it in the application's System Settings (`ApplicationURL` and `InternalApiRestEndPoint`), so you do not have to edit them. A value you edited yourself is never overwritten.

**It says "Already initialised"?** An earlier `init` left settings behind, possibly with a different database name. If you have **not** run `install` yet on this machine, run the same command again with `-Force` at the end. If you have, see "Start over" at the bottom.

## Step 5. `install`: program, database and service

```powershell
.\appai.ps1 install
```

It copies the program, creates the database and its tables (about 100 scripts, takes a minute or two), creates the `AppAI` service and starts it. You should end with:

```
Database schema is ready
AppAI is running at http://localhost:5000/
Next: .\appai.ps1 admin -Company ...
```

**It stops with an error?** See "If something goes wrong" below. It is safe to run `install` again after fixing the problem, except for "Service AppAI already exists" (see the table).

## Step 6. `admin`: create your company and first user

Choose your own values. The domain is 2 to 50 lowercase letters, digits or hyphens.

```powershell
.\appai.ps1 admin -Company "Acme Fashion" -Domain acme -AdminEmail admin@acme.com -AdminLogin admin
```

It asks for a password twice. You should see `Created company 'Acme Fashion' ... and admin 'admin'` and `Bootstrap completed.`

## Step 7. Sign in

Open a browser on the same machine and go to `http://localhost:5000/` (it shows the sign-in page). Sign in with the login name (`admin`) and the password from step 6.

From another machine use `http://<server name>:5000/`. The installer opened the firewall port for you.

## Step 8. Check that everything is healthy

```powershell
.\appai.ps1 status
.\appai.ps1 diagnose
```

`status` should show `Service : Running` and `Health  : OK`. `diagnose` lists each check; send me its output if anything is marked as a problem.

**Done.** The program is in `C:\Program Files\AppAI`, the settings, logs and files are in `C:\ProgramData\AppAI`, and the database is on your SQL Server.

---

## If something goes wrong

| What you see | What to do |
|---|---|
| `Already initialised ... -Force` | Settings from an earlier `init` exist. Run `init` again with `-Force` if you have not run `install` yet. Otherwise see "Start over". |
| `cannot create databases` or `no control over <name>` | The login in step 1 lacks the `dbcreator` role, or a database with that name already exists that the login does not own. Fix the role, or use a different `-DatabaseName`. |
| `Cannot open server`, `login failed`, `network-related error` | Check the server name, that SQL Server is running, that SQL logins are allowed (step 1) and, if the server is another machine, that TCP/IP is enabled and port 1433 is open. |
| `Port 5000 is already in use` | Run `init` again with `-Port 8080 -Force`. |
| `Run as administrator` / access denied | Reopen PowerShell as administrator. |
| `Service AppAI already exists` | An earlier install made the service. If you only want to restart it: `Restart-Service AppAI`. To reinstall, see "Start over". |
| `Service started but did not become healthy` | The program could not start. Read the newest file in `C:\ProgramData\AppAI\logs`, or stop the service and run `.\appai.ps1 run` to see the error in the window. The usual cause is the SQL login or password. Send me the last lines of the log. |
| The browser jumps to `/appai/health` and shows text instead of the sign-in page | You are on an older build. Open `http://localhost:5000/login` instead. |
| `AppAI cannot start; fix the configuration` | The message names the missing setting. See `CONFIG_REFERENCE.md`. |

Please save the exact text of any error. This test is also the first time the Windows service part runs on a real machine, so problems there are worth reporting.

## Start over (clean slate)

Use this to repeat the test. It removes what the installer made on this machine; it does **not** touch any other database.

```powershell
.\appai.ps1 uninstall
Remove-Item "C:\ProgramData\AppAI" -Recurse -Force
Remove-Item "C:\Program Files\AppAI" -Recurse -Force
```

Then drop only the test database, in SSMS (right-click the database, **Delete**, tick **Close existing connections**) or with:

```sql
DROP DATABASE [Acme_AppAI];
```

Check the name before you run it. Never drop `AppMasterDB` unless you know it is the one this test created.

## Using Windows authentication instead of a SQL login

Possible, but the service runs as `NT SERVICE\AppAI`, which needs its own SQL login before the service can start. Create it on the SQL Server before `install`:

```sql
CREATE LOGIN [NT SERVICE\AppAI] FROM WINDOWS;
ALTER SERVER ROLE dbcreator ADD MEMBER [NT SERVICE\AppAI];
```

Then run `init` without `-SqlUser`. For a first test the SQL login in step 1 is simpler.
