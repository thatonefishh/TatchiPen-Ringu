param(
    [string]$Version = '1.1.0'
)

$ErrorActionPreference = 'Stop'
$repoRoot = Split-Path -Parent $PSScriptRoot
$projPath = Join-Path $repoRoot 'src\TatchiPenRingu\TatchiPenRingu.csproj'
$issPath  = Join-Path $repoRoot 'installer\TatchiPenRingu.iss'
$publishDir = Join-Path $repoRoot 'publish'
$distDir = Join-Path $repoRoot 'dist'

New-Item -ItemType Directory -Path $distDir -Force | Out-Null
Write-Host "Publishing TatchiPen Ringu v$Version (win-x64)..." -ForegroundColor Cyan
dotnet publish $projPath -c Release -r win-x64 --no-self-contained -p:PublishSingleFile=true -p:Version=$Version -o $publishDir
if ($LASTEXITCODE -ne 0) { throw "dotnet publish failed." }

# Verify --healthcheck on published exe
$pubExe = Join-Path $publishDir 'TatchiPenRingu.exe'
$hc = Start-Process -FilePath $pubExe -ArgumentList '--healthcheck' -Wait -PassThru -WindowStyle Hidden
if ($hc.ExitCode -ne 0) { throw "Published executable healthcheck failed (exit code $($hc.ExitCode))." }

# 1. Portable / Auto-Updater ZIP
$zipName = "TatchiPenRingu-v$Version-win-x64.zip"
$zipPath = Join-Path $distDir $zipName
if (Test-Path $zipPath) { Remove-Item $zipPath -Force }
Compress-Archive -Path $pubExe -DestinationPath $zipPath -CompressionLevel Optimal

# 2. Packaged Windows .exe Installer via Inno Setup 6
$isccCandidates = @(
    (Get-Command iscc -ErrorAction SilentlyContinue | Select-Object -ExpandProperty Source),
    "$env:LOCALAPPDATA\Programs\Inno Setup 6\ISCC.exe",
    "C:\Program Files (x86)\Inno Setup 6\ISCC.exe",
    "C:\Program Files\Inno Setup 6\ISCC.exe"
) | Where-Object { $_ -and (Test-Path $_) }

$iscc = $isccCandidates | Select-Object -First 1
if (-not $iscc) { throw "Inno Setup compiler (ISCC.exe) not found." }

Write-Host "Compiling Windows installer with $iscc..." -ForegroundColor Cyan
& $iscc "/DMyAppVersion=$Version" $issPath
if ($LASTEXITCODE -ne 0) { throw "Inno Setup compilation failed." }

$setupName = "TatchiPenRingu-Setup-v$Version.exe"
$setupPath = Join-Path $distDir $setupName
if (-not (Test-Path $setupPath)) { throw "Expected installer not found at $setupPath" }

# 3. SHA-256 Checksum Manifest for BOTH artifacts
$zipHash = (Get-FileHash -Path $zipPath -Algorithm SHA256).Hash.ToLowerInvariant()
$setupHash = (Get-FileHash -Path $setupPath -Algorithm SHA256).Hash.ToLowerInvariant()
$shaFile = Join-Path $distDir 'checksums.sha256'
Set-Content -Path $shaFile -Value @(
    "$zipHash  $zipName"
    "$setupHash  $setupName"
) -Encoding Ascii

Write-Host "Release artifacts ready:" -ForegroundColor Green
Write-Host "  Installer: $setupPath ($setupHash)" -ForegroundColor Cyan
Write-Host "  UpdateZip: $zipPath ($zipHash)" -ForegroundColor Cyan
