# Operations commands for appai.ps1 (dot-sourced): secret protection, backup, restore, rotate-key.
# Uses the helpers and variables defined in appai.ps1 ($StateFile, $SettingsFile, Read-State, Invoke-AppExe ...).

Add-Type -AssemblyName System.Security
Add-Type -AssemblyName System.IO.Compression.FileSystem

# ---- secrets in appai.settings.json are stored as "dpapi:<base64>" (Windows DPAPI, machine scope) ----
function Protect-Value([string]$plain) {
    $b = [Security.Cryptography.ProtectedData]::Protect([Text.Encoding]::UTF8.GetBytes($plain), $null, 'LocalMachine')
    'dpapi:' + [Convert]::ToBase64String($b)
}
function Unprotect-Value([string]$v) {
    if (-not $v -or -not $v.StartsWith('dpapi:')) { return $v }
    [Text.Encoding]::UTF8.GetString([Security.Cryptography.ProtectedData]::Unprotect([Convert]::FromBase64String($v.Substring(6)), $null, 'LocalMachine'))
}
# Settings with every protected value opened (never write this object to disk unprotected).
function Read-Settings { Get-Content $SettingsFile -Raw | ConvertFrom-Json }
# The database name is the Initial Catalog of the connection string (it is chosen once, by init -DatabaseName).
function Get-DatabaseName([string]$conn) { (New-Object System.Data.SqlClient.SqlConnectionStringBuilder($conn)).InitialCatalog }
function Format-SqlName([string]$name) { '[' + $name.Replace(']', ']]') + ']' }
function Get-PlainConnectionString($settings) { Unprotect-Value $settings.ConnectionStrings.AppMasterDBConnectionString }
function Get-PlainEncryptionKey($settings) { Unprotect-Value $settings.AppConnectionStringEncryptionKey }
function Write-ProtectedSettings($settings) {
    $settings.ConnectionStrings.AppMasterDBConnectionString = Protect-Value (Get-PlainConnectionString $settings)
    $settings.AppConnectionStringEncryptionKey = Protect-Value (Get-PlainEncryptionKey $settings)
    $settings.WorkflowScheduler.InternalRunnerKey = Protect-Value (Unprotect-Value $settings.WorkflowScheduler.InternalRunnerKey)
    $settings | ConvertTo-Json -Depth 8 | Set-Content -Path $SettingsFile -Encoding UTF8
}

# ---- passphrase-protected secrets file: salt(16) | iv(16) | AES-256-CBC ciphertext | HMAC-SHA256 (32) ----
function Get-Passphrase([bool]$confirm) {
    if ($env:APPAI_BACKUP_PASSPHRASE) { return $env:APPAI_BACKUP_PASSPHRASE }
    $p = ConvertTo-PlainText (Read-Host 'Backup passphrase (keep it safe: without it the backup cannot be restored)' -AsSecureString)
    if ($p.Length -lt 12) { throw 'Use a passphrase of at least 12 characters.' }
    if ($confirm -and $p -ne (ConvertTo-PlainText (Read-Host 'Repeat passphrase' -AsSecureString))) { throw 'Passphrases do not match.' }
    $p
}
function New-DerivedKeys([string]$pass, [byte[]]$salt) {
    $kdf = New-Object Security.Cryptography.Rfc2898DeriveBytes($pass, $salt, 200000, [Security.Cryptography.HashAlgorithmName]::SHA256)
    $k = $kdf.GetBytes(64); @{ Enc = $k[0..31]; Mac = $k[32..63] }
}
function Protect-WithPassphrase([byte[]]$data, [string]$pass) {
    $salt = New-Object byte[] 16; $iv = New-Object byte[] 16
    $rng = [Security.Cryptography.RandomNumberGenerator]::Create(); $rng.GetBytes($salt); $rng.GetBytes($iv)
    $k = New-DerivedKeys $pass $salt
    $aes = [Security.Cryptography.Aes]::Create(); $aes.Key = [byte[]]$k.Enc; $aes.IV = $iv
    $cipher = $aes.CreateEncryptor().TransformFinalBlock($data, 0, $data.Length)
    $body = [byte[]]($salt + $iv + $cipher)
    $mac = (New-Object Security.Cryptography.HMACSHA256(, [byte[]]$k.Mac)).ComputeHash($body)
    [byte[]]($body + $mac)
}
function Unprotect-WithPassphrase([byte[]]$blob, [string]$pass) {
    if ($blob.Length -lt 16 + 16 + 16 + 32) { throw 'Secrets file is damaged.' }
    $salt = $blob[0..15]; $body = $blob[0..($blob.Length - 33)]; $mac = $blob[($blob.Length - 32)..($blob.Length - 1)]
    $k = New-DerivedKeys $pass ([byte[]]$salt)
    $calc = (New-Object Security.Cryptography.HMACSHA256(, [byte[]]$k.Mac)).ComputeHash([byte[]]$body)
    if ([Convert]::ToBase64String($calc) -ne [Convert]::ToBase64String([byte[]]$mac)) { throw 'Wrong passphrase, or the secrets file was changed.' }
    $aes = [Security.Cryptography.Aes]::Create(); $aes.Key = [byte[]]$k.Enc; $aes.IV = [byte[]]$blob[16..31]
    $cipher = [byte[]]$blob[32..($blob.Length - 33)]
    $aes.CreateDecryptor().TransformFinalBlock($cipher, 0, $cipher.Length)
}

# .NET zip (Compress-Archive in Windows PowerShell 5.1 fails above 2 GB). Entries are stored as <folder name>\...
function Compress-Folders([string[]]$folders, [string]$zipPath) {
    $zip = [IO.Compression.ZipFile]::Open($zipPath, 'Create')
    try {
        foreach ($f in $folders) {
            $root = Split-Path -Parent $f
            Get-ChildItem $f -Recurse -File | ForEach-Object {
                [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($zip, $_.FullName, $_.FullName.Substring($root.Length + 1).Replace('\', '/'), 'Optimal')
            }
        }
    } finally { $zip.Dispose() }
}
function Expand-ZipOver([string]$zipPath, [string]$dest) {
    $zip = [IO.Compression.ZipFile]::OpenRead($zipPath)
    try {
        foreach ($e in $zip.Entries) {
            if (-not $e.Name) { continue }
            $target = [IO.Path]::GetFullPath((Join-Path $dest $e.FullName))
            if (-not $target.StartsWith([IO.Path]::GetFullPath($dest))) { throw "Unsafe path in archive: $($e.FullName)" }
            New-Item -ItemType Directory -Force -Path (Split-Path -Parent $target) | Out-Null
            [IO.Compression.ZipFileExtensions]::ExtractToFile($e, $target, $true)
        }
    } finally { $zip.Dispose() }
}
function Invoke-Sql([string]$connStr, [string]$sql, [hashtable]$params = @{}, [int]$timeout = 3600) {
    $cn = New-Object System.Data.SqlClient.SqlConnection($connStr)
    try {
        $cn.Open(); $cmd = $cn.CreateCommand(); $cmd.CommandText = $sql; $cmd.CommandTimeout = $timeout
        foreach ($k in $params.Keys) { [void]$cmd.Parameters.AddWithValue("@$k", $params[$k]) }
        $dt = New-Object Data.DataTable; $dt.Load($cmd.ExecuteReader()); return , $dt
    } finally { $cn.Dispose() }
}
function Get-MasterOnlyConnection([string]$connStr) {
    $b = New-Object System.Data.SqlClient.SqlConnectionStringBuilder($connStr); $b['Initial Catalog'] = 'master'; $b.ConnectionString
}
function Test-LocalSqlServer([string]$connStr) {
    $ds = (New-Object System.Data.SqlClient.SqlConnectionStringBuilder($connStr)).DataSource -replace '^tcp:', ''
    $h = ($ds -split '[\\,]')[0]
    $h -in @('.', '(local)', 'localhost', '127.0.0.1', $env:COMPUTERNAME) -or $ds -like '(localdb)*'
}

# ---- backup ----
function Invoke-Backup {
    $state = Read-State; $settings = Read-Settings
    if ($settings.Deployment.DatabaseMode -ne 'SingleDatabase') { throw 'backup supports the SingleDatabase (self-host) layout only; the multi-tenant edition needs a per-tenant backup that is not built yet.' }
    $conn = Get-PlainConnectionString $settings
    $pass = Get-Passphrase $true
    $stamp = Get-Date -Format 'yyyyMMdd-HHmmss'
    $dir = Join-Path $state.dataRoot "backups\$stamp"
    $sqlDir = if ($BackupSqlDir) { $BackupSqlDir } elseif (Test-LocalSqlServer $conn) { $dir } else { throw 'SQL Server is on another machine: pass -BackupSqlDir with a folder (as SQL Server sees it) where its service account can write.' }
    if (-not $PSCmdlet.ShouldProcess($dir, 'back up database, files and secrets')) { return }
    New-Item -ItemType Directory -Force -Path $dir | Out-Null

    $db = Get-DatabaseName $conn
    $bak = Join-Path $sqlDir "$db.bak"
    Write-Step "Backing up database $db (this can take a while)"
    [void](Invoke-Sql (Get-MasterOnlyConnection $conn) "BACKUP DATABASE $(Format-SqlName $db) TO DISK = @p WITH INIT, CHECKSUM, FORMAT" @{ p = $bak })
    if ($sqlDir -ne $dir) { Write-Step "Database backup file is on the SQL Server machine: $bak" }

    $folders = foreach ($n in 'FileRepository', 'AgentPlugins') { $p = Join-Path $state.dataRoot $n; if (Test-Path $p) { $p } }
    if ($folders) { Compress-Folders $folders (Join-Path $dir 'files.zip'); Write-Step 'Uploaded files archived (files.zip)' }

    # Plain copy of the settings, sealed with the passphrase so it also restores on a different machine.
    $plain = Read-Settings
    $plain.ConnectionStrings.AppMasterDBConnectionString = Get-PlainConnectionString $settings
    $plain.AppConnectionStringEncryptionKey = Get-PlainEncryptionKey $settings
    $plain.WorkflowScheduler.InternalRunnerKey = Unprotect-Value $settings.WorkflowScheduler.InternalRunnerKey
    $sealed = Protect-WithPassphrase ([Text.Encoding]::UTF8.GetBytes(($plain | ConvertTo-Json -Depth 8))) $pass
    [IO.File]::WriteAllBytes((Join-Path $dir 'secrets.bin'), $sealed)
    @{ product = 'AppAI'; version = $state.version; edition = $state.edition; createdUtc = (Get-Date).ToUniversalTime().ToString('o')
       databaseFile = $bak; hasFiles = [bool]$folders } | ConvertTo-Json | Set-Content (Join-Path $dir 'manifest.json') -Encoding UTF8
    Write-Host "Backup complete: $dir"
    Write-Host 'Copy that folder (and the database .bak if it is elsewhere) off this server. Keep the passphrase separately.'
    return $dir
}

# Restores the AppAI database (named in the connection string) from a .bak. $relocate: put files in this server's default folders (new server);
# otherwise keep the file locations of the existing database (rollback on the same server).
function Restore-MasterDatabase([string]$conn, [string]$bak, [bool]$relocate) {
    $m = Get-MasterOnlyConnection $conn
    $db = Get-DatabaseName $conn; $q = Format-SqlName $db
    $with = 'REPLACE'
    if ($relocate) {
        $files = Invoke-Sql $m 'RESTORE FILELISTONLY FROM DISK = @p' @{ p = $bak }
        $paths = Invoke-Sql $m "SELECT CAST(SERVERPROPERTY('InstanceDefaultDataPath') AS nvarchar(512)) d, CAST(SERVERPROPERTY('InstanceDefaultLogPath') AS nvarchar(512)) l"
        $moves = ($files.Rows | ForEach-Object {
            $dest = if ($_.Type -eq 'L') { $paths.Rows[0].l } else { $paths.Rows[0].d }
            $target = Join-Path $dest (($db + '_' + $_.FileId) + [IO.Path]::GetExtension($_.PhysicalName))
            $logical = $_.LogicalName.Replace("'", "''")
            "MOVE N'$logical' TO N'$($target.Replace("'", "''"))'"
        }) -join ', '
        $with = "REPLACE, $moves"
    } else {
        [void](Invoke-Sql $m "IF DB_ID(N'$($db.Replace("'","''"))') IS NOT NULL ALTER DATABASE $q SET SINGLE_USER WITH ROLLBACK IMMEDIATE")
    }
    Write-Step "Restoring database $db"
    try { [void](Invoke-Sql $m "RESTORE DATABASE $q FROM DISK = @p WITH $with" @{ p = $bak }) }
    finally { if (-not $relocate) { [void](Invoke-Sql $m "IF DB_ID(N'$($db.Replace("'","''"))') IS NOT NULL ALTER DATABASE $q SET MULTI_USER") } }
}

# ---- restore ----
function Invoke-Restore {
    if (-not $BackupPath -or -not (Test-Path (Join-Path $BackupPath 'manifest.json'))) { throw '-BackupPath must be a backup folder made by "appai.ps1 backup".' }
    if ((Test-Path $SettingsFile) -and -not $Force) { throw "This server already has settings ($SettingsFile). Restore replaces them and the AppAI database; pass -Force if that is what you want." }
    $manifest = Get-Content (Join-Path $BackupPath 'manifest.json') -Raw | ConvertFrom-Json
    $pass = Get-Passphrase $false
    $settings = [Text.Encoding]::UTF8.GetString((Unprotect-WithPassphrase ([IO.File]::ReadAllBytes((Join-Path $BackupPath 'secrets.bin'))) $pass)) | ConvertFrom-Json
    $conn = $settings.ConnectionStrings.AppMasterDBConnectionString
    if ($SqlServer) {
        $b = New-Object System.Data.SqlClient.SqlConnectionStringBuilder($conn); $b['Data Source'] = $SqlServer
        $b['Encrypt'] = -not ($SqlServer -like '(localdb)*'); $settings.ConnectionStrings.AppMasterDBConnectionString = $b.ConnectionString; $conn = $b.ConnectionString
    }
    $db = Get-DatabaseName $conn
    $bak = if ($BackupSqlDir) { Join-Path $BackupSqlDir "$db.bak" } elseif (Test-LocalSqlServer $conn) { Join-Path (Resolve-Path $BackupPath) "$db.bak" } else { $manifest.databaseFile }
    if (-not $PSCmdlet.ShouldProcess($db, "restore database from $bak and settings from $BackupPath")) { return }

    Restore-MasterDatabase $conn $bak $true

    foreach ($d in $ConfigDir, (Join-Path $DataRoot 'logs'), (Join-Path $DataRoot 'backups')) { New-Item -ItemType Directory -Force -Path $d | Out-Null }
    $zip = Join-Path $BackupPath 'files.zip'
    if (Test-Path $zip) { Expand-ZipOver $zip $DataRoot; Write-Step 'Uploaded files restored' }
    # Paths in the settings point at the data root of the old server; use this server's.
    foreach ($pair in @(@('Cursor', 'WorkspaceRoot', 'AiAgentWorkspace'), @('DataAnalysis', 'CacheDirectory', 'cache\data-analysis'), @('LlmEnrichment', 'CacheDirectory', 'cache\enrichment'),
                        @('SemanticSearch', 'CacheDirectory', 'cache\embedding'), @('Agent', 'ExternalDllRepo', 'AgentPlugins'))) {
        $settings.($pair[0]).($pair[1]) = Join-Path $DataRoot $pair[2]
    }
    $settings | ConvertTo-Json -Depth 8 | Set-Content -Path $SettingsFile -Encoding UTF8
    Write-ProtectedSettings (Read-Settings)
    & icacls $ConfigDir /inheritance:r /grant:r '*S-1-5-32-544:(OI)(CI)F' '*S-1-5-18:(OI)(CI)F' "$($env:USERNAME):(OI)(CI)F" | Out-Null
    $port = ([Uri]($settings.Kestrel.Endpoints.Main.Url -replace '0\.0\.0\.0', 'localhost')).Port
    @{ version = (Read-ReleaseFile 'VERSION' 'dev'); edition = (Read-ReleaseFile 'edition.txt' $manifest.edition); dataRoot = $DataRoot; configDir = $ConfigDir
       installRoot = $InstallRoot; port = $port; https = ($settings.Kestrel.Endpoints.Main.Url -like 'https*') } | ConvertTo-Json | Set-Content -Path $StateFile -Encoding UTF8
    Write-Host "Restored from backup of version $($manifest.version). Next: .\appai.ps1 install   (it brings the schema up to this package's version)"
}

# ---- rotate-key ----
function Invoke-RotateKey {
    $state = Read-State; $settings = Read-Settings
    $svc = Get-Service $ServiceName -ErrorAction SilentlyContinue
    if ($svc -and $svc.Status -ne 'Stopped') { throw "Stop the service first (Stop-Service $ServiceName); rotation must not run while the app writes data." }
    $oldKey = Get-PlainEncryptionKey $settings; $newKey = New-Secret
    $env:APPAI_BACKUP_PASSPHRASE = Get-Passphrase $true   # one passphrase for the safety backup below
    try {
        Write-Host 'Taking a backup first (it is your way back if anything goes wrong).'
        [void](Invoke-Backup)
        $keys = @{ APPAI_OLD_ENCRYPTION_KEY = $oldKey; APPAI_NEW_ENCRYPTION_KEY = $newKey }
        Write-Host 'Checking that every stored secret can be read (nothing is changed yet)'
        if ((Invoke-AppExe $state @('--rotate-key', '--dry-run') $keys) -ne 0) { throw 'Dry run failed; nothing was changed.' }
        if (-not $PSCmdlet.ShouldProcess('stored secrets', 're-encrypt with a new key')) { return }
        if ((Invoke-AppExe $state @('--rotate-key') $keys) -ne 0) { throw 'Rotation failed. The database is unchanged or can be re-run safely; settings still hold the old key, which is correct until the run succeeds.' }
        $settings.AppConnectionStringEncryptionKey = $newKey
        if (-not $settings.PSObject.Properties['Security']) { $settings | Add-Member -NotePropertyName Security -NotePropertyValue ([pscustomobject]@{ EncryptionVersion = '2' }) }
        Write-ProtectedSettings $settings
        Write-Host 'Key rotated. Start the service again (Start-Service AppAI). Older backups need the key stored in their own secrets.bin, which restore handles.'
    } finally { Remove-Item Env:APPAI_BACKUP_PASSPHRASE -ErrorAction SilentlyContinue }
}

