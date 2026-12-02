param(
    [switch]$CheckOnly,
    [switch]$DryRun,
    [switch]$ForceSmokeTest
)

$ErrorActionPreference = "Stop"
$RepoRoot = Split-Path -Parent $PSScriptRoot
$EnginesManifestPath = Join-Path $RepoRoot "manifests\engines.json"
$BundledManifestPath = Join-Path $RepoRoot "manifests\bundled-tools.json"
$FixturesDir = Join-Path $RepoRoot "tests\fixtures"
$Utf8NoBom = [System.Text.UTF8Encoding]::new($false)

$Headers = @{
    "Accept"     = "application/vnd.github+json"
    "User-Agent" = "Foldway-Engine-Updater/1.0"
}
if (-not [string]::IsNullOrWhiteSpace($env:GITHUB_TOKEN)) {
    $Headers["Authorization"] = "Bearer $($env:GITHUB_TOKEN)"
}

$UpstreamSpecs = @{
    "ffmpeg" = @{
        Repo         = "GyanD/codexffmpeg"
        AssetPattern = "^ffmpeg-.*-essentials_build\.zip$"
    }
    "libvips" = @{
        Repo         = "libvips/build-win64-mxe"
        AssetPattern = "^vips-dev-x64-all-.*\.zip$"
    }
    "pandoc" = @{
        Repo         = "jgm/pandoc"
        AssetPattern = "^pandoc-.*-windows-x86_64\.zip$"
    }
    "qpdf" = @{
        Repo         = "qpdf/qpdf"
        AssetPattern = "^qpdf-.*-mingw64\.zip$"
    }
}

function Get-LatestReleaseAsset {
    param(
        [string]$Repo,
        [string]$AssetPattern
    )

    $uri = "https://api.github.com/repos/$Repo/releases/latest"
    $release = Invoke-RestMethod -Uri $uri -Headers $Headers -TimeoutSec 20
    $tag = ($release.tag_name -replace '^v', '').Trim()
    $asset = $release.assets | Where-Object { $_.name -match $AssetPattern } | Select-Object -First 1
    if (-not $asset) {
        throw "No asset matching '$AssetPattern' found in latest release of '$Repo' ($($release.tag_name))."
    }

    return [PSCustomObject]@{
        Version     = $tag
        DownloadUrl = $asset.browser_download_url
        SizeBytes   = [long]$asset.size
        AssetName   = $asset.name
    }
}

function Invoke-EngineSmokeTest {
    param(
        [string]$EngineId,
        [string]$ArchivePath,
        [string]$ExtractDir
    )

    if ($ArchivePath.EndsWith(".zip", [System.StringComparison]::OrdinalIgnoreCase)) {
        Expand-Archive -Path $ArchivePath -DestinationPath $ExtractDir -Force
    }
    elseif ($ArchivePath.EndsWith(".7z", [System.StringComparison]::OrdinalIgnoreCase)) {
        $host7z = Get-Command 7z -ErrorAction SilentlyContinue | Select-Object -ExpandProperty Source -ErrorAction SilentlyContinue
        if (-not $host7z) {
            $prog7z = "C:\Program Files\7-Zip\7z.exe"
            if (Test-Path $prog7z) { $host7z = $prog7z }
        }
        if (-not $host7z) {
            throw "Host 7z.exe required to extract $ArchivePath"
        }
        & $host7z x -y "-o$ExtractDir" $ArchivePath | Out-Null
        if ($LASTEXITCODE -ne 0) { throw "7z extraction failed ($LASTEXITCODE)" }
    }

    $workDir = Join-Path $ExtractDir "_smoke_out"
    New-Item -ItemType Directory -Path $workDir -Force | Out-Null

    switch ($EngineId) {
        "ffmpeg" {
            $ffmpeg = Get-ChildItem $ExtractDir -Recurse -Filter "ffmpeg.exe" | Select-Object -First 1
            $ffprobe = Get-ChildItem $ExtractDir -Recurse -Filter "ffprobe.exe" | Select-Object -First 1
            if (-not $ffmpeg -or -not $ffprobe) { throw "ffmpeg.exe or ffprobe.exe missing after extract" }

            $mp4Out = Join-Path $workDir "out.mp4"
            $mp3Out = Join-Path $workDir "out.mp3"
            & $ffmpeg.FullName -y -f lavfi -i "testsrc=duration=1:size=320x240:rate=24" -f lavfi -i "sine=frequency=440:duration=1" -c:v libx264 -pix_fmt yuv420p -c:a aac -movflags +faststart $mp4Out 2>$null
            if ($LASTEXITCODE -ne 0 -or -not (Test-Path $mp4Out) -or (Get-Item $mp4Out).Length -lt 512) {
                throw "ffmpeg MP4 smoke conversion failed"
            }
            & $ffmpeg.FullName -y -i $mp4Out -vn -c:a libmp3lame -q:a 4 $mp3Out 2>$null
            if ($LASTEXITCODE -ne 0 -or -not (Test-Path $mp3Out) -or (Get-Item $mp3Out).Length -lt 256) {
                throw "ffmpeg MP3 smoke conversion failed"
            }
            $probe = & $ffprobe.FullName -v error -show_entries format=duration -of default=noprint_wrappers=1:nokey=1 $mp4Out
            if ($LASTEXITCODE -ne 0 -or [string]::IsNullOrWhiteSpace($probe)) {
                throw "ffprobe validation failed"
            }
        }
        "libvips" {
            $vips = Get-ChildItem $ExtractDir -Recurse -Filter "vips.exe" | Select-Object -First 1
            if (-not $vips) { throw "vips.exe missing after extract" }

            $srcPng = Join-Path $FixturesDir "sample.png"
            $webpOut = Join-Path $workDir "out.webp"
            $jpgOut = Join-Path $workDir "out.jpg"
            & $vips.FullName copy $srcPng "${webpOut}[Q=80,strip]"
            if ($LASTEXITCODE -ne 0 -or -not (Test-Path $webpOut) -or (Get-Item $webpOut).Length -lt 32) {
                throw "libvips PNG->WebP smoke conversion failed"
            }
            & $vips.FullName resize $srcPng "${jpgOut}[Q=85,strip]" 0.5
            if ($LASTEXITCODE -ne 0 -or -not (Test-Path $jpgOut) -or (Get-Item $jpgOut).Length -lt 32) {
                throw "libvips PNG->JPG resize smoke conversion failed"
            }
        }
        "pandoc" {
            $pandoc = Get-ChildItem $ExtractDir -Recurse -Filter "pandoc.exe" | Select-Object -First 1
            if (-not $pandoc) { throw "pandoc.exe missing after extract" }

            $srcMd = Join-Path $FixturesDir "sample.md"
            $htmlOut = Join-Path $workDir "out.html"
            $docxOut = Join-Path $workDir "out.docx"
            & $pandoc.FullName -f markdown -t html --standalone -o $htmlOut $srcMd
            if ($LASTEXITCODE -ne 0 -or -not (Test-Path $htmlOut)) {
                throw "pandoc MD->HTML smoke conversion failed"
            }
            & $pandoc.FullName -f markdown -t docx --standalone -o $docxOut $srcMd
            if ($LASTEXITCODE -ne 0 -or -not (Test-Path $docxOut) -or (Get-Item $docxOut).Length -lt 512) {
                throw "pandoc MD->DOCX smoke conversion failed"
            }
        }
        "qpdf" {
            $qpdf = Get-ChildItem $ExtractDir -Recurse -Filter "qpdf.exe" | Select-Object -First 1
            if (-not $qpdf) { throw "qpdf.exe missing after extract" }

            $srcPdf = Join-Path $FixturesDir "sample.pdf"
            $pdfOut = Join-Path $workDir "compressed.pdf"
            & $qpdf.FullName --object-streams=generate --compress-streams=y --recompress-flate --compression-level=9 --linearize $srcPdf $pdfOut
            if (($LASTEXITCODE -ne 0 -and $LASTEXITCODE -ne 3) -or -not (Test-Path $pdfOut) -or (Get-Item $pdfOut).Length -lt 100) {
                throw "qpdf compress/linearize smoke test failed (exit $LASTEXITCODE)"
            }
        }
        "7zip" {
            $exe7z = Get-ChildItem $ExtractDir -Recurse -Include "7za.exe", "7z.exe" | Select-Object -First 1
            if (-not $exe7z) { throw "7za.exe/7z.exe missing after extract" }

            $srcTxt = Join-Path $FixturesDir "sample.txt"
            $archOut = Join-Path $workDir "pack.7z"
            $unpackDir = Join-Path $workDir "unpacked"
            & $exe7z.FullName a -t7z -y $archOut $srcTxt | Out-Null
            if ($LASTEXITCODE -ne 0 -or -not (Test-Path $archOut)) {
                throw "7-Zip pack smoke test failed"
            }
            & $exe7z.FullName x -y "-o$unpackDir" $archOut | Out-Null
            if ($LASTEXITCODE -ne 0 -or -not (Test-Path (Join-Path $unpackDir "sample.txt"))) {
                throw "7-Zip extract smoke test failed"
            }
        }
        default {
            throw "No smoke test defined for '$EngineId'"
        }
    }
}

$enginesManifest = Get-Content $EnginesManifestPath -Raw | ConvertFrom-Json
$bundledManifest = Get-Content $BundledManifestPath -Raw | ConvertFrom-Json

$summaryLines = [System.Collections.Generic.List[string]]::new()
$summaryLines.Add("| Engine | Current | Upstream | Status |")
$summaryLines.Add("|---|---|---|---|")

$enginesChanged = $false
$bundledChanged = $false

$tempRoot = Join-Path ([System.IO.Path]::GetTempPath()) ("foldway-upd-" + [Guid]::NewGuid().ToString("N"))
New-Item -ItemType Directory -Path $tempRoot -Force | Out-Null

try {
    foreach ($entry in $enginesManifest.engines) {
        $spec = $UpstreamSpecs[$entry.id]
        if (-not $spec) { continue }

        $latest = Get-LatestReleaseAsset -Repo $spec.Repo -AssetPattern $spec.AssetPattern
        $needsUpdate = ($entry.version -ne $latest.Version) -or ($entry.downloadUrl -ne $latest.DownloadUrl)

        if ($CheckOnly) {
            $status = if ($needsUpdate) { "Update available ($($latest.AssetName))" } else { "Up to date" }
            $summaryLines.Add("| $($entry.id) | $($entry.version) | $($latest.Version) | $status |")
            continue
        }

        if (-not $needsUpdate -and -not $ForceSmokeTest) {
            $summaryLines.Add("| $($entry.id) | $($entry.version) | $($latest.Version) | Up to date |")
            continue
        }

        $zipPath = Join-Path $tempRoot "$($entry.id).zip"
        $extractDir = Join-Path $tempRoot "ext_$($entry.id)"
        New-Item -ItemType Directory -Path $extractDir -Force | Out-Null

        Invoke-WebRequest -Uri $latest.DownloadUrl -OutFile $zipPath -Headers @{ "User-Agent" = $Headers["User-Agent"] } -TimeoutSec 180
        $hash = (Get-FileHash -Path $zipPath -Algorithm SHA256).Hash.ToLowerInvariant()
        $bytes = (Get-Item $zipPath).Length

        Invoke-EngineSmokeTest -EngineId $entry.id -ArchivePath $zipPath -ExtractDir $extractDir

        if ($needsUpdate) {
            $entry.version = $latest.Version
            $entry.downloadUrl = $latest.DownloadUrl
            $entry.sha256 = $hash
            $entry.sizeBytes = $bytes
            $enginesChanged = $true
            $summaryLines.Add("| $($entry.id) | updated | $($latest.Version) | Verified & smoke tested |")
        }
        else {
            $summaryLines.Add("| $($entry.id) | $($entry.version) | $($latest.Version) | Smoke test passed |")
        }
    }

    foreach ($tool in $bundledManifest.tools) {
        $latest = Get-LatestReleaseAsset -Repo $tool.repo -AssetPattern $tool.assetPattern
        $needsUpdate = ($tool.version -ne $latest.Version) -or ($tool.downloadUrl -ne $latest.DownloadUrl) -or [string]::IsNullOrWhiteSpace($tool.sha256)

        if ($CheckOnly) {
            $status = if ($needsUpdate) { "Update/hash sync available ($($latest.AssetName))" } else { "Up to date" }
            $summaryLines.Add("| $($tool.id) | $($tool.version) | $($latest.Version) | $status |")
            continue
        }

        if (-not $needsUpdate -and -not $ForceSmokeTest) {
            $summaryLines.Add("| $($tool.id) | $($tool.version) | $($latest.Version) | Up to date |")
            continue
        }

        $archPath = Join-Path $tempRoot "$($tool.id).7z"
        $extractDir = Join-Path $tempRoot "ext_$($tool.id)"
        New-Item -ItemType Directory -Path $extractDir -Force | Out-Null

        Invoke-WebRequest -Uri $latest.DownloadUrl -OutFile $archPath -Headers @{ "User-Agent" = $Headers["User-Agent"] } -TimeoutSec 120
        $hash = (Get-FileHash -Path $archPath -Algorithm SHA256).Hash.ToLowerInvariant()
        $bytes = (Get-Item $archPath).Length

        Invoke-EngineSmokeTest -EngineId $tool.id -ArchivePath $archPath -ExtractDir $extractDir

        if ($needsUpdate) {
            $tool.version = $latest.Version
            $tool.downloadUrl = $latest.DownloadUrl
            $tool.sha256 = $hash
            $tool.sizeBytes = $bytes
            $bundledChanged = $true
            $summaryLines.Add("| $($tool.id) | updated | $($latest.Version) | Verified & smoke tested |")
        }
        else {
            $summaryLines.Add("| $($tool.id) | $($tool.version) | $($latest.Version) | Smoke test passed |")
        }
    }

    if (-not $CheckOnly -and -not $DryRun) {
        $nowUtc = [DateTime]::UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ")
        if ($enginesChanged) {
            $enginesManifest.updatedAt = $nowUtc
            $json = $enginesManifest | ConvertTo-Json -Depth 6
            [System.IO.File]::WriteAllText($EnginesManifestPath, $json + "`n", $Utf8NoBom)
        }
        if ($bundledChanged) {
            $bundledManifest.updatedAt = $nowUtc
            $json = $bundledManifest | ConvertTo-Json -Depth 6
            [System.IO.File]::WriteAllText($BundledManifestPath, $json + "`n", $Utf8NoBom)
        }
    }

    $summaryText = $summaryLines -join "`n"
    Write-Output $summaryText

    if (-not [string]::IsNullOrWhiteSpace($env:GITHUB_STEP_SUMMARY)) {
        Add-Content -Path $env:GITHUB_STEP_SUMMARY -Value "## Engine Update Report`n`n$summaryText"
    }
}
finally {
    if (Test-Path $tempRoot) {
        Remove-Item $tempRoot -Recurse -Force -ErrorAction SilentlyContinue
    }
}
