<#
.SYNOPSIS
  Builds a release zip of AppAI for Windows: appai-<edition>-<version>.zip (+ .sha256).
.DESCRIPTION
  SelfHost   = Package A: one database, one company.
  MultiTenant = Package B: AppMasterDB + one database per company.
  Builds the React app, publishes AppAI.Web (and the workflow worker) self-contained for win-x64, ships a
  sanitized appsettings.json (no dev secrets), optionally Authenticode-signs, and zips.
.EXAMPLE
  .\deploy\build-release.ps1 -Edition SelfHost -SigningCertThumbprint ABCD...
#>
[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidateSet('SelfHost', 'MultiTenant')][string]$Edition,
    [string]$Version,
    [string]$OutputDir,
    [switch]$SkipFrontend,
    [string]$SigningCertThumbprint,
    [string]$TimestampUrl = 'http://timestamp.digicert.com'
)
$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
if (-not $OutputDir) { $OutputDir = Join-Path $repo 'artifacts' }

function Invoke-Native([string]$What, [scriptblock]$Command) {
    Write-Host "==> $What"
    & $Command
    if ($LASTEXITCODE -ne 0) { throw "$What failed (exit code $LASTEXITCODE)" }
}

if (-not $Version) {
    $sha = (git -C $repo rev-parse --short HEAD 2>$null)
    $dirty = if (git -C $repo status --porcelain 2>$null) { '-dirty' } else { '' }
    $Version = (Get-Date -Format 'yyyy.MM.dd') + $(if ($sha) { "-$sha$dirty" } else { '-dev' })
}
$name = "appai-$($Edition.ToLowerInvariant())-$Version"
$stage = Join-Path $OutputDir "stage\$name"
$zip = Join-Path $OutputDir "$name.zip"
if (Test-Path $stage) { Remove-Item -Recurse -Force $stage }
New-Item -ItemType Directory -Force -Path $stage | Out-Null
$appDir = Join-Path $stage 'app'; $workerDir = Join-Path $stage 'worker'

# 1. Front end
if (-not $SkipFrontend) {
    Push-Location (Join-Path $repo 'AppReact')
    try {
        if (-not (Test-Path 'node_modules')) { Invoke-Native 'npm ci' { npm ci } }
        $env:CI = 'false'   # react-scripts would otherwise treat lint warnings as errors
        Invoke-Native 'npm run build' { npm run build }
    } finally { Pop-Location }
}
$reactBuild = Join-Path $repo 'AppReact\build'
if (-not (Test-Path (Join-Path $reactBuild 'index.html'))) { throw "No React build at $reactBuild (run without -SkipFrontend)." }

# 2. .NET publish (self-contained, so the customer needs no .NET runtime)
Invoke-Native 'publish AppAI.Web' {
    dotnet publish "$repo\AppAI.Web\AppAI.Web.csproj" -c Release -r win-x64 --self-contained true -o $appDir --nologo -v q
}
Invoke-Native 'publish AppWorkflow.Worker' {
    dotnet publish "$repo\AppWorkflow.Worker\AppWorkflow.Worker.csproj" -c Release -r win-x64 --self-contained true -o $workerDir --nologo -v q
}
Copy-Item (Join-Path $reactBuild '*') (Join-Path $appDir 'wwwroot') -Recurse -Force
Set-Content -Path (Join-Path $appDir 'version.txt') -Value $Version -Encoding ascii

# The semantic-search model is git-ignored, so a clean checkout (or CI) silently builds without it.
$embedModel = Join-Path $appDir 'EmbedModels\all-MiniLM-L6-v2.onnx'
if (-not (Test-Path $embedModel)) {
    throw "The embedding model is missing from the build ($embedModel). It is git-ignored: copy all-MiniLM-L6-v2.onnx into APP.McpGateway\EmbedModels and build again."
}

# 3. Release hygiene: no dev config, sanitized settings
foreach ($dir in $appDir, $workerDir) {
    Remove-Item (Join-Path $dir 'appsettings.Development.json') -Force -ErrorAction SilentlyContinue
}
Remove-Item (Join-Path $appDir 'web.config') -Force -ErrorAction SilentlyContinue
Invoke-Native 'sanitize appsettings.json' {
    node "$PSScriptRoot\sanitize-appsettings.js" "$repo\AppAI.Web\appsettings.json" "$appDir\appsettings.json" $Edition
}

# 4. Installer and metadata
New-Item -ItemType Directory -Force -Path (Join-Path $stage 'deploy') | Out-Null
Copy-Item "$PSScriptRoot\appai.ps1", "$PSScriptRoot\appai-ops.ps1", "$PSScriptRoot\appai-upgrade.ps1" (Join-Path $stage 'deploy') -Force
if (Test-Path "$PSScriptRoot\docs") { Copy-Item "$PSScriptRoot\docs" (Join-Path $stage 'docs') -Recurse -Force }
Set-Content -Path (Join-Path $stage 'VERSION') -Value $Version -Encoding ascii
Set-Content -Path (Join-Path $stage 'edition.txt') -Value $Edition -Encoding ascii

# 5. Sign our own binaries and the installer script
$signed = $false
if ($SigningCertThumbprint) {
    $cert = Get-ChildItem Cert:\CurrentUser\My, Cert:\LocalMachine\My -ErrorAction SilentlyContinue |
        Where-Object Thumbprint -eq $SigningCertThumbprint | Select-Object -First 1
    if (-not $cert) { throw "Signing certificate $SigningCertThumbprint not found in CurrentUser\My or LocalMachine\My." }
    $targets = Get-ChildItem $stage -Recurse -File | Where-Object {
        $_.Name -in 'AppAI.Web.exe', 'AppWorkflow.Worker.exe', 'appai.ps1', 'appai-ops.ps1', 'appai-upgrade.ps1' -or
        ($_.Extension -eq '.dll' -and $_.Name -match '^(APP\.|AppAI\.|AppWorkflow\.|App\.BL)')
    }
    Write-Host "==> signing $($targets.Count) file(s)"
    foreach ($file in $targets) {
        $result = Set-AuthenticodeSignature -FilePath $file.FullName -Certificate $cert -TimestampServer $TimestampUrl -HashAlgorithm SHA256
        if ($result.Status -ne 'Valid') { throw "Signing $($file.Name) failed: $($result.Status) $($result.StatusMessage)" }
    }
    $signed = $true
} else {
    Write-Warning 'No -SigningCertThumbprint given: this build is UNSIGNED and must not be delivered to customers.'
}
@{ version = $Version; edition = $Edition; signed = $signed; builtUtc = (Get-Date).ToUniversalTime().ToString('o') } |
    ConvertTo-Json | Set-Content -Path (Join-Path $stage 'release.json') -Encoding ascii

# 6. Zip + hash
if (Test-Path $zip) { Remove-Item $zip -Force }
Add-Type -AssemblyName System.IO.Compression.FileSystem
[System.IO.Compression.ZipFile]::CreateFromDirectory($stage, $zip, [System.IO.Compression.CompressionLevel]::Optimal, $true)
$hash = (Get-FileHash -Algorithm SHA256 -Path $zip).Hash.ToLowerInvariant()
Set-Content -Path "$zip.sha256" -Value "$hash *$(Split-Path -Leaf $zip)" -Encoding ascii

Write-Host ''
Write-Host ("Built   : {0} ({1:N0} MB)" -f $zip, ((Get-Item $zip).Length / 1MB))
Write-Host "SHA-256 : $hash"
Write-Host "Signed  : $signed"
