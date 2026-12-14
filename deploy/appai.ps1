<#
.SYNOPSIS
  AppAI installer for Windows. Run from an elevated PowerShell on the server.
.DESCRIPTION
  init       Check prerequisites, generate keys, write settings (outside the program folder).
  install    Copy the program, create the Windows Service, build the database schema, start, health-check.
  admin      Create the company and its admin user (Package A / SelfHost edition).
  run        Run the app in this console (diagnostics) with the installed settings.
  status     Show service state and health.
  uninstall  Remove the service and firewall rule. Settings, data and the database are kept.
  backup     Database backup + uploaded files + settings sealed with a passphrase, into <DataRoot>\backups\<time>.
  restore    -BackupPath <folder>: rebuild settings, database and files on this (possibly new) server; then run install.
  rotate-key Take a backup, then re-encrypt every stored secret under a new key (service must be stopped).
  upgrade    Run from the NEW extracted package: backup, install beside the old version, update schema, switch service; rolls back on failure.
  diagnose   Versions, service, health, disk, certificate expiry, database/schema state.
.EXAMPLE
  .\appai.ps1 init -SqlServer "SQL01"
  .\appai.ps1 install
  .\appai.ps1 admin -Company "Acme" -Domain acme -AdminEmail admin@acme.com -AdminLogin admin
#>
[CmdletBinding(SupportsShouldProcess)]
param(
    [Parameter(Mandatory, Position = 0)][ValidateSet('init', 'install', 'admin', 'run', 'status', 'uninstall', 'backup', 'restore', 'rotate-key', 'upgrade', 'diagnose')][string]$Command,
    [string]$SqlServer,
    [string]$SqlUser,                       # omit for Windows authentication
    [string]$PublicHost,                    # init: server name users type in the browser (default: this computer's name, or the certificate name for https)
    [string]$DatabaseName = 'AppMasterDB',  # init: name of the AppAI database (SelfHost: any valid name; MultiTenant: AppMasterDB)
    [int]$Port = 0,                         # default 5000 (http) or 443 (https)
    [string]$HttpsCertThumbprint,           # certificate in LocalMachine\My; omit for plain http
    [string]$DataRoot = (Join-Path $env:ProgramData 'AppAI'),
    [string]$InstallRoot = (Join-Path $env:ProgramFiles 'AppAI'),
    [string]$Company, [string]$Domain, [string]$AdminEmail, [string]$AdminLogin,
    [switch]$NoService,                     # install: copy + schema only (testing)
    [string]$BackupPath,                    # restore: folder made by 'backup'
    [string]$BackupSqlDir,                  # backup/restore: folder as SQL Server sees it (needed when SQL Server is remote)
    [switch]$Force
)
$ErrorActionPreference = 'Stop'
$ServiceName = 'AppAI'
$ReleaseRoot = Split-Path -Parent $PSScriptRoot
$ConfigDir = Join-Path $DataRoot 'config'
$SettingsFile = Join-Path $ConfigDir 'appai.settings.json'
$StateFile = Join-Path $ConfigDir 'install.json'
. (Join-Path $PSScriptRoot 'appai-ops.ps1')
. (Join-Path $PSScriptRoot 'appai-upgrade.ps1')

function Read-ReleaseFile([string]$name, [string]$fallback) {
    $p = Join-Path $ReleaseRoot $name
    if (Test-Path $p) { return (Get-Content $p -Raw).Trim() }
    return $fallback
}
function Assert-Admin {
    if ($WhatIfPreference) { return }
    $isAdmin = ([Security.Principal.WindowsPrincipal][Security.Principal.WindowsIdentity]::GetCurrent()).IsInRole([Security.Principal.WindowsBuiltInRole]::Administrator)
    if (-not $isAdmin) { throw 'Run this command from an elevated (Administrator) PowerShell.' }
}
function New-Secret { $b = New-Object byte[] 32; [Security.Cryptography.RandomNumberGenerator]::Create().GetBytes($b); [Convert]::ToBase64String($b) }
function ConvertTo-PlainText([securestring]$s) { [Runtime.InteropServices.Marshal]::PtrToStringAuto([Runtime.InteropServices.Marshal]::SecureStringToBSTR($s)) }
function Read-State { if (-not (Test-Path $StateFile)) { throw "Not initialised: run '.\appai.ps1 init' first ($StateFile not found)." }; Get-Content $StateFile -Raw | ConvertFrom-Json }
function Write-Step([string]$msg) { Write-Host "  - $msg" }

function Test-SqlServer([string]$connStr, [string]$db) {
    $csb = New-Object System.Data.SqlClient.SqlConnectionStringBuilder($connStr)
    $csb['Initial Catalog'] = 'master'
    $conn = New-Object System.Data.SqlClient.SqlConnection($csb.ConnectionString)
    try {
        $conn.Open()
        $cmd = $conn.CreateCommand()
        $cmd.CommandText = "SELECT ISNULL(HAS_PERMS_BY_NAME(NULL,NULL,'CREATE ANY DATABASE'),0), CASE WHEN DB_ID(@db) IS NULL THEN 0 ELSE ISNULL(HAS_PERMS_BY_NAME(@db,'DATABASE','CONTROL'),0) END, CASE WHEN DB_ID(@db) IS NULL THEN 0 ELSE 1 END"
        [void]$cmd.Parameters.AddWithValue('@db', $db)
        $r = $cmd.ExecuteReader(); [void]$r.Read()
        $canCreate = [int]$r[0] -eq 1; $canUseExisting = [int]$r[1] -eq 1; $exists = [int]$r[2] -eq 1; $r.Close()
        if ($exists -and -not $canUseExisting) { throw "Database $db exists but this login has no control over it." }
        if (-not $exists -and -not $canCreate) { throw "This login cannot create databases (needs CREATE ANY DATABASE, or create an empty $db owned by it first)." }
        return $(if ($exists) { "$db already exists and is usable" } else { "login can create $db" })
    } finally { $conn.Dispose() }
}

function Get-AppEnvironment($state) {
    @{ ASPNETCORE_ENVIRONMENT = 'Production'; APPAI_DATA_ROOT = $state.dataRoot; APPAI_CONFIG_DIR = $state.configDir }
}
function Invoke-AppExe($state, [string[]]$exeArgs, [hashtable]$extraEnv = @{}) {
    $exe = Join-Path $state.appDir 'AppAI.Web.exe'
    $all = (Get-AppEnvironment $state) + $extraEnv
    $saved = @{}
    foreach ($k in $all.Keys) { $saved[$k] = [Environment]::GetEnvironmentVariable($k); [Environment]::SetEnvironmentVariable($k, $all[$k]) }
    try { Push-Location $state.appDir; & $exe @exeArgs | Out-Host; return $LASTEXITCODE }
    finally { Pop-Location; foreach ($k in $saved.Keys) { [Environment]::SetEnvironmentVariable($k, $saved[$k]) } }
}
function Wait-Healthy([string]$url, [int]$seconds = 90) {
    [Net.ServicePointManager]::ServerCertificateValidationCallback = { $true }   # local check only
    $deadline = (Get-Date).AddSeconds($seconds)
    while ((Get-Date) -lt $deadline) {
        try { if ((Invoke-WebRequest $url -UseBasicParsing -TimeoutSec 5).StatusCode -eq 200) { return $true } } catch { Start-Sleep -Seconds 3 }
    }
    return $false
}

function Invoke-Init {
    if ((Test-Path $SettingsFile) -and -not $Force) {
        throw "Already initialised ($SettingsFile). -Force rewrites it and generates NEW keys, which makes stored connection strings unreadable."
    }
    if (-not $SqlServer) { $SqlServer = Read-Host 'SQL Server (host or host\instance)' }
    if ($DatabaseName -notmatch '^[A-Za-z0-9_.\-]{1,100}$') { throw "Database name '$DatabaseName' is not allowed: use 1-100 letters, digits, underscore, hyphen or dot." }
    if (@('master', 'model', 'msdb', 'tempdb') -contains $DatabaseName.ToLowerInvariant()) { throw "'$DatabaseName' is a SQL Server system database." }
    if ((Read-ReleaseFile 'edition.txt' 'SelfHost') -ne 'SelfHost' -and $DatabaseName -ne 'AppMasterDB') { throw 'The MultiTenant edition must use the database name AppMasterDB.' }
    Write-Host 'Checking prerequisites'
    if ([Environment]::OSVersion.Version.Major -lt 10) { Write-Warning 'Windows Server 2016 / Windows 10 or later is required.' }

    $csb = New-Object System.Data.SqlClient.SqlConnectionStringBuilder
    $csb['Data Source'] = $SqlServer; $csb['Initial Catalog'] = $DatabaseName
    # SQL Server LocalDB cannot encrypt; every other server gets an encrypted connection.
    $isLocalDb = $SqlServer -like '(localdb)*'
    $csb['Encrypt'] = -not $isLocalDb; $csb['TrustServerCertificate'] = $true
    if ($SqlUser) {
        $pw = if ($env:APPAI_SQL_PASSWORD) { $env:APPAI_SQL_PASSWORD } else { ConvertTo-PlainText (Read-Host "Password for SQL login '$SqlUser'" -AsSecureString) }
        $csb['User ID'] = $SqlUser; $csb['Password'] = $pw
    } else { $csb['Integrated Security'] = $true }
    Write-Step ('SQL Server: ' + (Test-SqlServer $csb.ConnectionString $DatabaseName))

    $https = [bool]$HttpsCertThumbprint
    if ($Port -eq 0) { $Port = if ($https) { 443 } else { 5000 } }
    $listener = New-Object Net.Sockets.TcpListener([Net.IPAddress]::Any, $Port)
    try { $listener.Start(); $listener.Stop() } catch { throw "Port $Port is already in use." }
    Write-Step "Port $Port is free"

    $kestrel = @{ Url = $(if ($https) { "https://0.0.0.0:$Port" } else { "http://0.0.0.0:$Port" }) }
    if ($https) {
        $cert = Get-Item "Cert:\LocalMachine\My\$HttpsCertThumbprint" -ErrorAction SilentlyContinue
        if (-not $cert) { throw "Certificate $HttpsCertThumbprint not found in LocalMachine\My." }
        $kestrel.Certificate = @{ Subject = $cert.GetNameInfo('SimpleName', $false); Store = 'My'; Location = 'LocalMachine' }
        Write-Step "HTTPS certificate: $($cert.Subject)"
    }
    # Addresses written into the application's URL settings by install (see ServerUrlSettingsBL).
    if (-not $PublicHost) {
        $certName = if ($https -and $cert) { $cert.GetNameInfo('SimpleName', $false) } else { '' }
        $PublicHost = if ($certName -and -not $certName.StartsWith('*')) { $certName } else { $env:COMPUTERNAME.ToLowerInvariant() }
    }
    $scheme = if ($https) { 'https' } else { 'http' }
    $defaultPort = if ($https) { 443 } else { 80 }
    $portPart = if ($Port -ne $defaultPort) { ":$Port" } else { '' }
    $publicUrl = "${scheme}://${PublicHost}${portPart}"
    $internalUrl = if ($https) { $publicUrl } else { "http://localhost:$Port" }
    Write-Step "Address users will use: $publicUrl"
    $edition = Read-ReleaseFile 'edition.txt' 'SelfHost'
    $settings = [ordered]@{
        ConnectionStrings = @{ AppMasterDBConnectionString = $csb.ConnectionString }
        AppConnectionStringEncryptionKey = New-Secret
        Security = @{ EncryptionVersion = '2' }
        Deployment = @{ DatabaseMode = $(if ($edition -eq 'SelfHost') { 'SingleDatabase' } else { 'SplitDatabase' }) }
        WorkflowScheduler = @{ InternalRunnerKey = New-Secret }
        Cursor = @{ WorkspaceRoot = Join-Path $DataRoot 'AiAgentWorkspace' }
        DataAnalysis = @{ CacheDirectory = Join-Path $DataRoot 'cache\data-analysis' }
        LlmEnrichment = @{ CacheDirectory = Join-Path $DataRoot 'cache\enrichment' }
        SemanticSearch = @{ CacheDirectory = Join-Path $DataRoot 'cache\embedding' }
        Agent = @{ ExternalDllRepo = Join-Path $DataRoot 'AgentPlugins' }
        Kestrel = @{ Endpoints = @{ Main = $kestrel } }
    }
    if ($PSCmdlet.ShouldProcess($ConfigDir, 'write settings and generated keys')) {
        foreach ($d in $ConfigDir, (Join-Path $DataRoot 'logs'), (Join-Path $DataRoot 'backups')) { New-Item -ItemType Directory -Force -Path $d | Out-Null }
        $settings | ConvertTo-Json -Depth 8 | Set-Content -Path $SettingsFile -Encoding UTF8
        Write-ProtectedSettings (Read-Settings)   # connection string, encryption key and runner key become dpapi:... values
        @{ version = (Read-ReleaseFile 'VERSION' 'dev'); edition = $edition; dataRoot = $DataRoot; configDir = $ConfigDir
           installRoot = $InstallRoot; port = $Port; https = $https; publicUrl = $publicUrl; internalUrl = $internalUrl } | ConvertTo-Json | Set-Content -Path $StateFile -Encoding UTF8
        # Only Administrators, SYSTEM and the current user may read the settings (they hold secrets).
        & icacls $ConfigDir /inheritance:r /grant:r '*S-1-5-32-544:(OI)(CI)F' '*S-1-5-18:(OI)(CI)F' "$($env:USERNAME):(OI)(CI)F" | Out-Null
        Write-Step "Settings written to $SettingsFile (edition $edition, mode $($settings.Deployment.DatabaseMode))"
    }
    Write-Host "Next: .\appai.ps1 install"
}

function Invoke-Install {
    if (-not $NoService) { Assert-Admin }
    $state = Read-State
    $version = $state.version
    $target = Join-Path $state.installRoot $version
    $appSource = Join-Path $ReleaseRoot 'app'
    if (-not (Test-Path (Join-Path $appSource 'AppAI.Web.exe'))) { throw "Program files not found at $appSource (run from the extracted release)." }
    if (-not $NoService -and (Get-Service $ServiceName -ErrorAction SilentlyContinue)) { throw "Service $ServiceName already exists." }

    Write-Host "Installing version $version"
    if ($PSCmdlet.ShouldProcess($target, 'copy program files')) {
        New-Item -ItemType Directory -Force -Path $target | Out-Null
        & robocopy $appSource $target /MIR /NFL /NDL /NJH /NJS /NP | Out-Null
        if ($LASTEXITCODE -ge 8) { throw "Copy failed (robocopy exit code $LASTEXITCODE)." }
        $state | Add-Member -NotePropertyName appDir -NotePropertyValue $target -Force
        $state | ConvertTo-Json | Set-Content -Path $StateFile -Encoding UTF8
        Write-Step "Program files copied to $target"
    }
    if ($PSCmdlet.ShouldProcess('database', 'build schema (appai --bootstrap)')) {
        $state = Read-State
        $bootstrapArgs = @('--bootstrap')
        if ($state.publicUrl) { $bootstrapArgs += @('--public-url', $state.publicUrl, '--internal-url', $state.internalUrl) }
        $code = Invoke-AppExe $state $bootstrapArgs
        if ($code -ne 0) { throw "Database setup failed (exit code $code). Fix the problem shown above and run install again; it is safe to repeat." }
        Write-Step 'Database schema is ready'
    }
    if ($NoService) { Write-Host 'Service skipped (-NoService).'; return }

    $exe = Join-Path $target 'AppAI.Web.exe'
    if ($PSCmdlet.ShouldProcess($ServiceName, 'create and start Windows Service')) {
        New-Service -Name $ServiceName -BinaryPathName "`"$exe`"" -DisplayName 'AppAI' -StartupType Automatic -Description 'AppAI application server' | Out-Null
        & sc.exe config $ServiceName obj= "NT SERVICE\$ServiceName" | Out-Null
        & sc.exe failure $ServiceName reset= 86400 actions= restart/5000/restart/5000/restart/30000 | Out-Null
        $envList = (Get-AppEnvironment $state).GetEnumerator() | ForEach-Object { "$($_.Key)=$($_.Value)" }
        Set-ItemProperty "HKLM:\SYSTEM\CurrentControlSet\Services\$ServiceName" -Name Environment -Value ([string[]]$envList) -Type MultiString
        & icacls $state.configDir /grant "NT SERVICE\${ServiceName}:(OI)(CI)R" | Out-Null
        foreach ($d in $state.dataRoot) { & icacls $d /grant "NT SERVICE\${ServiceName}:(OI)(CI)M" | Out-Null }
        if (-not (Get-NetFirewallRule -DisplayName 'AppAI' -ErrorAction SilentlyContinue)) {
            New-NetFirewallRule -DisplayName 'AppAI' -Direction Inbound -Protocol TCP -LocalPort $state.port -Action Allow | Out-Null
        }
        Start-Service $ServiceName
        $scheme = if ($state.https) { 'https' } else { 'http' }
        if (Wait-Healthy "${scheme}://localhost:$($state.port)/health") { Write-Host "AppAI is running at ${scheme}://localhost:$($state.port)/" }
        else { throw "Service started but did not become healthy; see $($state.dataRoot)\logs." }
    }
    if ($state.edition -eq 'SelfHost') { Write-Host 'Next: .\appai.ps1 admin -Company ... -Domain ... -AdminEmail ... -AdminLogin ...' }
}

function Invoke-Admin {
    $state = Read-State
    if (-not ($Company -and $Domain -and $AdminEmail -and $AdminLogin)) { throw 'admin needs -Company, -Domain, -AdminEmail and -AdminLogin.' }
    $pw = $env:APPAI_ADMIN_PASSWORD
    if (-not $pw) {
        $p1 = ConvertTo-PlainText (Read-Host "Password for admin '$AdminLogin'" -AsSecureString)
        $p2 = ConvertTo-PlainText (Read-Host 'Repeat password' -AsSecureString)
        if ($p1 -ne $p2) { throw 'Passwords do not match.' }
        $pw = $p1
    }
    if ($PSCmdlet.ShouldProcess($Company, 'create company and admin')) {
        $code = Invoke-AppExe $state @('--bootstrap', '--company', $Company, '--domain', $Domain, '--admin-email', $AdminEmail, '--admin-login', $AdminLogin) @{ APPAI_ADMIN_PASSWORD = $pw }
        if ($code -ne 0) { throw "Creating the company failed (exit code $code)." }
    }
}

function Invoke-Run { $state = Read-State; Write-Host 'Running in this console. Ctrl+C to stop.'; [void](Invoke-AppExe $state @()) }
function Invoke-Status {
    $svc = Get-Service $ServiceName -ErrorAction SilentlyContinue
    Write-Host ("Service : " + $(if ($svc) { $svc.Status } else { 'not installed' }))
    if (Test-Path $StateFile) {
        $s = Read-State; $scheme = if ($s.https) { 'https' } else { 'http' }
        Write-Host "Version : $($s.version)  Edition: $($s.edition)"
        Write-Host ("Health  : " + $(if (Wait-Healthy "${scheme}://localhost:$($s.port)/health" 5) { 'OK' } else { 'not responding' }))
    }
}
function Invoke-Uninstall {
    Assert-Admin
    if ($PSCmdlet.ShouldProcess($ServiceName, 'stop and remove service and firewall rule')) {
        if (Get-Service $ServiceName -ErrorAction SilentlyContinue) { Stop-Service $ServiceName -Force -ErrorAction SilentlyContinue; & sc.exe delete $ServiceName | Out-Null }
        Remove-NetFirewallRule -DisplayName 'AppAI' -ErrorAction SilentlyContinue
        Write-Host "Removed. Settings ($ConfigDir), data and the database were left in place."
    }
}

switch ($Command) {
    'init' { Invoke-Init } 'install' { Invoke-Install } 'admin' { Invoke-Admin }
    'run' { Invoke-Run } 'status' { Invoke-Status } 'uninstall' { Invoke-Uninstall }
    'backup' { [void](Invoke-Backup) } 'restore' { Invoke-Restore } 'rotate-key' { Invoke-RotateKey }
    'upgrade' { Invoke-Upgrade } 'diagnose' { Invoke-Diagnose }
}
