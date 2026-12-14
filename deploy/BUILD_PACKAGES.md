# How to build the AppAI packages

For the team that builds releases. (The customer-facing guides are in `deploy/docs/` and are shipped inside the package; this file is not.)

One script builds both packages: `deploy/build-release.ps1`.

| Package | Command | What it is | Status |
|---|---|---|---|
| **A: SelfHost** | `-Edition SelfHost` | One database, one company. Also used for Dedicated SaaS. | Built and tested |
| **B: MultiTenant** | `-Edition MultiTenant` | `AppMasterDB` plus one database per company. | Never built or tried. It also lacks the SysAdmin bootstrap and per-tenant backup. Do not give it to anyone yet. |

The two packages come from the same build. The only differences are the `edition.txt` file inside the zip and the database mode the installer writes (`SingleDatabase` or `SplitDatabase`).

## 1. What you need on the build machine

- Windows with PowerShell 5.1 or later.
- .NET 10 SDK (the program is published self-contained, so customers need no .NET).
- Node.js 20 or later with npm (builds the React app).
- Git (used to name the version).
- The semantic-search model `APP.McpGateway\EmbedModels\all-MiniLM-L6-v2.onnx` (87 MB). It is **not in git** (ignored), so a fresh checkout does not have it; copy it from a machine that does. The build stops with a clear message if it is missing.
- Internet access for the first build (NuGet and npm packages). Fonts, icons and Tailwind are already in the repository under `AppReact/public/vendor`.
- About 2 GB of free disk and 5 minutes.

## 2. Build

Open PowerShell in the repository root (`App-netore`) and run one of:

```powershell
.\deploy\build-release.ps1 -Edition SelfHost
.\deploy\build-release.ps1 -Edition MultiTenant
```

Run it from a **clean commit** for anything you give to someone else (see section 4). The first run also runs `npm ci` if `AppReact\node_modules` does not exist.

### Options

| Option | Meaning |
|---|---|
| `-Edition` | Required. `SelfHost` or `MultiTenant`. |
| `-Version 1.0.0` | Set the version yourself. Default: today's date plus the git commit, for example `2026.12.13-9f29afb`. |
| `-OutputDir D:\out` | Write somewhere else. Default: `artifacts\` in the repository (ignored by git). |
| `-SkipFrontend` | Reuse the last React build (`AppReact\build`). Faster, but only for tests. Fails if there is no build yet. |
| `-SigningCertThumbprint ABCD...` | Sign our programs and the installer scripts with a code-signing certificate from the Windows certificate store. |
| `-TimestampUrl` | Timestamp server for signing. Default `http://timestamp.digicert.com`. |

## 3. What you get

In `artifacts\` (or your `-OutputDir`):

| File | Meaning |
|---|---|
| `appai-selfhost-<version>.zip` | The package (about 400 MB). Contains the program, the installer scripts, the docs, the React app, the database scripts and `VERSION`, `edition.txt`, `release.json`. |
| `appai-selfhost-<version>.zip.sha256` | The SHA-256 of the zip. |
| `stage\appai-selfhost-<version>\` | The unzipped copy, kept after the build. You can run the installer from there to test (`stage\...\deploy\appai.ps1`). Safe to delete. |

The script prints `Built`, `SHA-256` and `Signed` when it finishes.

### What the script does

1. Builds the React app (`npm run build`). Many "unused variable" warnings are normal and do not stop the build.
2. Publishes `AppAI.Web` and `AppWorkflow.Worker` for `win-x64`, self-contained.
3. Copies the React build into the program's `wwwroot` folder and writes `version.txt`.
4. Removes development settings and writes a **sanitized** `appsettings.json` (no connection strings, keys or API keys).
5. Adds the installer scripts and the customer docs.
6. Signs our files, only if you gave a certificate thumbprint.
7. Zips everything and writes the SHA-256 file.

## 4. Before you give a package to anyone

1. The working tree is clean (`git status` shows nothing) and the commit is the one you mean to ship. A package built from uncommitted changes gets `-dirty` in its version and should be used only for your own tests.
2. The unit tests pass: `dotnet test APP.BL.Tests`. (Six tests in `WorkflowConfig` and `Documents` currently fail. They are in areas the installer work did not touch; nobody has yet checked whether they also fail on a clean checkout.)
3. The package is **signed** (`Signed : True`). An unsigned package is for your own testing only; the script warns about this.
4. Send the zip and the SHA-256 by separate routes, as agreed.
5. Delete old packages you no longer want to hand out; the version in the file name tells them apart.

## 5. Testing a package

The quickest check: install the staged copy on a throwaway SQL Server and sign in. The full walk-through is `deploy/docs/INSTALL_STEPS.md`. In short:

```powershell
cd artifacts\stage\appai-selfhost-<version>\deploy
.\appai.ps1 init -SqlServer "localhost" -SqlUser appai -DatabaseName Acme_AppAI
.\appai.ps1 install
.\appai.ps1 admin -Company "Acme" -Domain acme -AdminEmail admin@acme.com -AdminLogin admin
```

For a test without a Windows service (no administrator rights needed), use `.\appai.ps1 install -NoService` and then `.\appai.ps1 run`.

## 6. Signing

You need a code-signing certificate from a certificate authority, with its private key on a hardware token or cloud service. Install or connect it so it appears in the Windows certificate store, find its thumbprint, then:

```powershell
.\deploy\build-release.ps1 -Edition SelfHost -SigningCertThumbprint <thumbprint>
```

Not yet done: no certificate has been bought. Cloud signing services (such as Azure Artifact Signing) do not give you a certificate file or store entry, so the script and the CI workflow would need a small change to use one.

## 7. Building in CI

`.github/workflows/release.yml` builds both editions on GitHub Actions and uploads the zip and hash as workflow artifacts. It has never run, because nothing has been pushed. It expects the secrets `SIGNING_PFX_BASE64` and `SIGNING_PFX_PASSWORD` if you want signing; without them it builds unsigned packages.

## 8. Troubleshooting

| Problem | What to do |
|---|---|
| `No React build at ... (run without -SkipFrontend)` | Run the script again without `-SkipFrontend`. |
| `npm run build failed` | Run `npm run build` in `AppReact` to see the error. A TypeScript error stops the build; lint warnings do not. |
| `publish AppAI.Web failed` | Run `dotnet build AppAI.Core.sln` and fix the compiler errors. Make sure the .NET 10 SDK is the one in use (`dotnet --version`). |
| The script stops with a PowerShell error about a native command | Do not add `2>&1` to the command; PowerShell 5.1 treats the tools' normal warnings on stderr as errors. |
| `Signing certificate ... not found` | The thumbprint is not in `CurrentUser\My` or `LocalMachine\My`. Check with `Get-ChildItem Cert:\CurrentUser\My`. |
| `The embedding model is missing from the build` | Copy `all-MiniLM-L6-v2.onnx` into `APP.McpGateway\EmbedModels` (it is git-ignored) and build again. The GitHub workflow has the same gap: it needs a step that fetches the file, otherwise its builds fail at this check. |
| The zip is much larger than 400 MB | An old `stage` folder or extra files were included; delete `artifacts\stage` and build again. |
