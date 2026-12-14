# upgrade and diagnose for appai.ps1 (dot-sourced). Uses helpers from appai.ps1 and appai-ops.ps1.

function Set-ServiceProgram([string]$exe) {
    & sc.exe config $ServiceName binPath= "`"$exe`"" | Out-Null
    if ($LASTEXITCODE -ne 0) { throw "Could not point service $ServiceName at $exe (sc.exe exit code $LASTEXITCODE)." }
}
function Stop-AppService {
    $svc = Get-Service $ServiceName -ErrorAction SilentlyContinue
    if ($svc -and $svc.Status -ne 'Stopped') { Stop-Service $ServiceName -Force; $svc.WaitForStatus('Stopped', [TimeSpan]::FromSeconds(60)) }
}
function Test-AppHealthy($state) {
    $scheme = if ($state.https) { 'https' } else { 'http' }
    Wait-Healthy "${scheme}://localhost:$($state.port)/health" 90
}

# Back up, install the new program beside the old one, apply schema updates, switch the service, health-check.
# If anything fails after the database was touched, the database is restored from the backup taken first and the
# previous program is started again (a newer database cannot run under an older program, so both go back together).
function Invoke-Upgrade {
    if (-not $NoService) { Assert-Admin }
    $state = Read-State; $settings = Read-Settings
    $newVersion = Read-ReleaseFile 'VERSION' ''
    if (-not $newVersion) { throw 'This folder has no VERSION file; run upgrade from an extracted release package.' }
    if ($newVersion -eq $state.version -and -not $Force) { throw "Already on version $newVersion (use -Force to reinstall it)." }
    $edition = Read-ReleaseFile 'edition.txt' $state.edition
    if ($edition -ne $state.edition) { throw "This package is the $edition edition but the installed one is $($state.edition)." }
    $appSource = Join-Path $ReleaseRoot 'app'
    if (-not (Test-Path (Join-Path $appSource 'AppAI.Web.exe'))) { throw "Program files not found at $appSource (run from the extracted release)." }
    $target = Join-Path $state.installRoot $newVersion
    if ((Test-Path $target) -and -not $Force) { throw "$target already exists (an earlier attempt?). Remove it or use -Force." }
    $svc = Get-Service $ServiceName -ErrorAction SilentlyContinue
    if (-not $NoService -and -not $svc) { throw "Service $ServiceName is not installed; use install, or -NoService to upgrade the files and schema only." }

    Write-Host "Upgrading $($state.version) -> $newVersion"
    if (-not $PSCmdlet.ShouldProcess($state.installRoot, "upgrade to $newVersion (backup, stop, copy, migrate, switch, start)")) { return }

    $backupDir = Invoke-Backup
    $manifest = Get-Content (Join-Path $backupDir 'manifest.json') -Raw | ConvertFrom-Json
    $conn = Get-PlainConnectionString $settings
    $oldState = $state | ConvertTo-Json | ConvertFrom-Json
    $wasRunning = $svc -and $svc.Status -eq 'Running'
    $databaseTouched = $false

    try {
        if (-not $NoService) { Write-Step 'Stopping service'; Stop-AppService }
        New-Item -ItemType Directory -Force -Path $target | Out-Null
        & robocopy $appSource $target /MIR /NFL /NDL /NJH /NJS /NP | Out-Null
        if ($LASTEXITCODE -ge 8) { throw "Copy failed (robocopy exit code $LASTEXITCODE)." }
        Write-Step "Program files copied to $target"

        $new = $state | ConvertTo-Json | ConvertFrom-Json
        $new | Add-Member -NotePropertyName appDir -NotePropertyValue $target -Force
        $new.version = $newVersion
        $databaseTouched = $true
        if ((Invoke-AppExe $new @('--bootstrap')) -ne 0) { throw 'Schema update failed (see the output above).' }
        Write-Step 'Database schema updated'

        if (-not $NoService) {
            Set-ServiceProgram (Join-Path $target 'AppAI.Web.exe')
            Start-Service $ServiceName
            if (-not (Test-AppHealthy $new)) { throw "The new version did not become healthy; see $($state.dataRoot)\logs." }
            Write-Step 'New version is healthy'
        } elseif ((Invoke-AppExe $new @('--diagnose')) -ne 0) { throw 'The database does not match the new program after the update.' }

        $new | ConvertTo-Json | Set-Content -Path $StateFile -Encoding UTF8
        Write-Host "Upgraded to $newVersion. The previous program is kept at $($oldState.appDir) and the backup at $backupDir."
    } catch {
        $reason = $_.Exception.Message
        Write-Warning "Upgrade failed: $reason"
        Write-Host 'Rolling back'
        try {
            if (-not $NoService) { Stop-AppService }
            if ($databaseTouched) {
                $bak = $manifest.databaseFile
                if ($BackupSqlDir) { $bak = Join-Path $BackupSqlDir ((Get-DatabaseName $conn) + '.bak') }
                Restore-MasterDatabase $conn $bak $false
            }
            if (-not $NoService) {
                Set-ServiceProgram (Join-Path $oldState.appDir 'AppAI.Web.exe')
                if ($wasRunning) { Start-Service $ServiceName; if (-not (Test-AppHealthy $oldState)) { Write-Warning "The previous version did not report healthy after rollback; check $($oldState.dataRoot)\logs." } }
            }
            $oldState | ConvertTo-Json | Set-Content -Path $StateFile -Encoding UTF8
            # Remove the half-installed folder so a retry starts clean (never the one the old version runs from).
            if ((Test-Path $target) -and ($target.TrimEnd('\') -ne $oldState.appDir.TrimEnd('\'))) { Remove-Item $target -Recurse -Force -ErrorAction SilentlyContinue }
            Write-Host "Rolled back to $($oldState.version). Backup kept at $backupDir."
        } catch {
            Write-Warning "ROLLBACK FAILED: $($_.Exception.Message). Restore by hand: '.\appai.ps1 restore -BackupPath $backupDir -Force' from the previous package."
        }
        throw "Upgrade to $newVersion failed and was rolled back: $reason"
    }
}

function Invoke-Diagnose {
    $tally = @{ n = 0 }
    function Show([string]$label, [string]$value, [bool]$ok = $true) {
        Write-Host ("  {0,-19}{1}{2}" -f $label, $value, $(if ($ok) { '' } else { '   <-- check' }))
        if (-not $ok) { $tally.n++ }
    }
    $state = Read-State; $settings = Read-Settings
    Show 'Installed' "version $($state.version), edition $($state.edition)"
    Show 'This package' ("version " + (Read-ReleaseFile 'VERSION' 'n/a')) $true
    $svc = Get-Service $ServiceName -ErrorAction SilentlyContinue
    Show 'Service' $(if ($svc) { [string]$svc.Status } else { 'not installed' }) ([bool]$svc -and $svc.Status -eq 'Running')
    $scheme = if ($state.https) { 'https' } else { 'http' }
    $healthy = Wait-Healthy "${scheme}://localhost:$($state.port)/health" 5
    Show 'Health' $(if ($healthy) { 'OK' } else { "not responding on port $($state.port)" }) $healthy

    $drive = (Get-Item $state.dataRoot).PSDrive
    $freeGb = [math]::Round($drive.Free / 1GB, 1)
    Show 'Free disk' "$freeGb GB on $($drive.Name): (data folder)" ($freeGb -ge 5)

    $url = $settings.Kestrel.Endpoints.Main
    if ($url.Certificate) {
        $cert = Get-ChildItem Cert:\LocalMachine\My | Where-Object { $_.GetNameInfo('SimpleName', $false) -eq $url.Certificate.Subject } | Sort-Object NotAfter -Descending | Select-Object -First 1
        if ($cert) { $days = [int]($cert.NotAfter - (Get-Date)).TotalDays; Show 'HTTPS certificate' "expires $($cert.NotAfter.ToString('yyyy-MM-dd')) ($days days)" ($days -ge 30) }
        else { Show 'HTTPS certificate' "'$($url.Certificate.Subject)' not found in LocalMachine\My" $false }
    } else { Show 'HTTPS certificate' 'none (plain http)' $true }

    Write-Host '  Database check (program output):'
    $code = Invoke-AppExe $state @('--diagnose')
    Show 'Database' $(if ($code -eq 0) { 'OK' } elseif ($code -eq 2) { 'schema does not match the program' } else { 'cannot connect' }) ($code -eq 0)
    if ($tally.n -gt 0) { Write-Host "$($tally.n) item(s) need attention."; $global:LASTEXITCODE = 1 } else { Write-Host 'Everything checked is fine.' }
}
