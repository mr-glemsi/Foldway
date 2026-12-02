param(
    [string]$Version = "1.0.0",
    [string]$PublishDir = (Join-Path (Split-Path -Parent $PSScriptRoot) "publish\win-x64"),
    [string]$SevenZipDir = "C:\Program Files\7-Zip",
    [switch]$SignSparse,
    [switch]$SkipPublish
)

$ErrorActionPreference = "Stop"
$RepoRoot = Split-Path -Parent $PSScriptRoot

if (-not $SkipPublish) {
    dotnet publish (Join-Path $RepoRoot "src\Foldway.App\Foldway.App.csproj") -c Release -r win-x64 -o $PublishDir
    if ($LASTEXITCODE -ne 0) {
        throw "dotnet publish failed with exit code $LASTEXITCODE."
    }
}

# Stage bundled 7-Zip binaries (7z.exe + 7z.dll or 7za.exe).
$staged7zDir = Join-Path $PublishDir "engines\7zip"
New-Item -ItemType Directory -Path $staged7zDir -Force | Out-Null

$staged = $false
if (Test-Path (Join-Path $SevenZipDir "7z.exe")) {
    Copy-Item (Join-Path $SevenZipDir "7z.exe") (Join-Path $staged7zDir "7z.exe") -Force
    if (Test-Path (Join-Path $SevenZipDir "7z.dll")) {
        Copy-Item (Join-Path $SevenZipDir "7z.dll") (Join-Path $staged7zDir "7z.dll") -Force
    }
    if (Test-Path (Join-Path $SevenZipDir "License.txt")) {
        Copy-Item (Join-Path $SevenZipDir "License.txt") (Join-Path $staged7zDir "License.txt") -Force
    }
    $staged = $true
}
elseif (Test-Path (Join-Path $SevenZipDir "7za.exe")) {
    Copy-Item (Join-Path $SevenZipDir "7za.exe") (Join-Path $staged7zDir "7za.exe") -Force
    $staged = $true
}

if (-not $staged) {
    Write-Warning "7-Zip binaries not found at '$SevenZipDir'; installer will build without bundled 7-Zip."
}

# Build Win 11 Sparse Package (optionally self-signed for local install).
$sparseParams = @{
    OutputMsix = (Join-Path $PSScriptRoot "sparse\Foldway.Sparse.msix")
}
if ($SignSparse) {
    $sparseParams.Sign = $true
}
& (Join-Path $PSScriptRoot "sparse\build-sparse-msix.ps1") @sparseParams

# Locate Inno Setup compiler.
$isccCandidates = @(
    (Get-Command iscc -ErrorAction SilentlyContinue | Select-Object -ExpandProperty Source -ErrorAction SilentlyContinue),
    (Join-Path $env:LOCALAPPDATA "Programs\Inno Setup 7\ISCC.exe"),
    (Join-Path $env:LOCALAPPDATA "Programs\Inno Setup 6\ISCC.exe"),
    "${env:ProgramFiles(x86)}\Inno Setup 7\ISCC.exe",
    "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe",
    "$env:ProgramFiles\Inno Setup 7\ISCC.exe",
    "$env:ProgramFiles\Inno Setup 6\ISCC.exe"
) | Where-Object { $_ -and (Test-Path $_) }

$iscc = $isccCandidates | Select-Object -First 1
if (-not $iscc) {
    throw "ISCC.exe (Inno Setup) not found."
}

$distDir = Join-Path $RepoRoot "dist"
New-Item -ItemType Directory -Path $distDir -Force | Out-Null

& $iscc "/DAppVersion=$Version" "/DPublishDir=$PublishDir" "/DOutputDir=$distDir" (Join-Path $PSScriptRoot "Foldway.iss")
if ($LASTEXITCODE -ne 0) {
    throw "ISCC.exe failed with exit code $LASTEXITCODE."
}

$installerExe = Join-Path $distDir "Foldway-Setup-x64.exe"
if (Test-Path $installerExe) {
    $sizeMb = [math]::Round((Get-Item $installerExe).Length / 1MB, 2)
    $hash = (Get-FileHash -Path $installerExe -Algorithm SHA256).Hash.ToLowerInvariant()
    $shaFile = "$installerExe.sha256"
    [System.IO.File]::WriteAllText($shaFile, "$hash  Foldway-Setup-x64.exe`n", (New-Object System.Text.UTF8Encoding($false)))
    Write-Output "Installer built: $installerExe ($sizeMb MB)"
    Write-Output "SHA256: $hash ($shaFile)"
}
