param(
    [string]$OutputMsix = (Join-Path $PSScriptRoot "Foldway.Sparse.msix"),
    [switch]$Sign,
    [string]$CertSubject = "CN=Foldway"
)

$ErrorActionPreference = "Stop"

$sdkBinRoot = "${env:ProgramFiles(x86)}\Windows Kits\10\bin"
$sdkVersions = Get-ChildItem $sdkBinRoot -Directory -ErrorAction SilentlyContinue |
    Sort-Object Name -Descending |
    Select-Object -ExpandProperty FullName

$makeappx = $null
$signtool = $null
foreach ($verDir in $sdkVersions) {
    $candMake = Join-Path $verDir "x64\makeappx.exe"
    $candSign = Join-Path $verDir "x64\signtool.exe"
    if (-not $makeappx -and (Test-Path $candMake)) { $makeappx = $candMake }
    if (-not $signtool -and (Test-Path $candSign)) { $signtool = $candSign }
}

if (-not $makeappx) {
    throw "makeappx.exe not found under $sdkBinRoot."
}

$stagingDir = Join-Path ([System.IO.Path]::GetTempPath()) ("foldway-sparse-" + [System.Guid]::NewGuid().ToString("N"))
New-Item -ItemType Directory -Path $stagingDir -Force | Out-Null
try {
    Copy-Item (Join-Path $PSScriptRoot "AppxManifest.xml") (Join-Path $stagingDir "AppxManifest.xml")
    Copy-Item (Join-Path $PSScriptRoot "Assets") (Join-Path $stagingDir "Assets") -Recurse

    $outDir = Split-Path -Parent $OutputMsix
    if ($outDir -and -not (Test-Path $outDir)) {
        New-Item -ItemType Directory -Path $outDir -Force | Out-Null
    }

    & $makeappx pack /nv /d $stagingDir /p $OutputMsix /o
    if ($LASTEXITCODE -ne 0) {
        throw "makeappx failed with exit code $LASTEXITCODE."
    }

    if ($Sign) {
        if (-not $signtool) { throw "signtool.exe not found." }
        $cert = Get-ChildItem Cert:\CurrentUser\My |
            Where-Object { $_.Subject -eq $CertSubject } |
            Select-Object -First 1
        if (-not $cert) {
            $cert = New-SelfSignedCertificate -Type Custom -Subject $CertSubject -KeyUsage DigitalSignature `
                -FriendlyName "Foldway Dev Sparse Package" -CertStoreLocation "Cert:\CurrentUser\My" `
                -TextExtension @("2.5.29.37={text}1.3.6.1.5.5.7.3.3", "2.5.29.19={text}")
        }
        & $signtool sign /fd SHA256 /sha1 $cert.Thumbprint $OutputMsix
        if ($LASTEXITCODE -ne 0) {
            throw "signtool failed with exit code $LASTEXITCODE."
        }

        $cerPath = [System.IO.Path]::ChangeExtension($OutputMsix, ".cer")
        Export-Certificate -Cert $cert -FilePath $cerPath -Force | Out-Null
        Write-Output "Exported cert: $cerPath"
    }

    Write-Output "Created: $OutputMsix"
}
finally {
    if (Test-Path $stagingDir) {
        Remove-Item $stagingDir -Recurse -Force -ErrorAction SilentlyContinue
    }
}
