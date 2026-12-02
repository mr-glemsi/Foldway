param(
    [switch]$Install,
    [switch]$Uninstall,
    [string]$AppDir = ""
)

$ErrorActionPreference = "SilentlyContinue"
$SparsePackageName = "Foldway.ShellContext"
$ShellClsid = "{D84F6B2A-9C31-4E57-A1B4-7F2E8C4D9A10}"

if ($Install) {
    if ([string]::IsNullOrWhiteSpace($AppDir)) {
        $AppDir = Split-Path -Parent $PSScriptRoot
    }

    $msixPath = Join-Path $AppDir "Foldway.Sparse.msix"
    $cerPath = Join-Path $AppDir "sparse\Foldway.Sparse.cer"
    if (-not (Test-Path $cerPath)) {
        $cerPath = Join-Path $AppDir "Foldway.Sparse.cer"
    }

    if (Test-Path $cerPath) {
        $cert = New-Object System.Security.Cryptography.X509Certificates.X509Certificate2($cerPath)
        $existing = Get-ChildItem Cert:\LocalMachine\Root | Where-Object { $_.Thumbprint -eq $cert.Thumbprint }
        if (-not $existing) {
            Import-Certificate -FilePath $cerPath -CertStoreLocation "Cert:\LocalMachine\Root" | Out-Null
        }
    }

    if (Test-Path $msixPath) {
        Add-AppxPackage -Path $msixPath -ExternalLocation $AppDir -ForceApplicationShutdown
    }

    exit 0
}

if ($Uninstall) {
    Get-AppxPackage -Name $SparsePackageName | Remove-AppxPackage

    # Clean up any per-user classic Explorer registrations created from app Settings.
    Remove-Item -Path "HKCU:\Software\Classes\*\shell\Foldway" -Recurse -Force
    Remove-Item -Path "HKCU:\Software\Classes\CLSID\$ShellClsid" -Recurse -Force

    $cacheFile = Join-Path $env:LOCALAPPDATA "Foldway\shell-cache.json"
    if (Test-Path $cacheFile) {
        Remove-Item -Path $cacheFile -Force
    }

    exit 0
}
